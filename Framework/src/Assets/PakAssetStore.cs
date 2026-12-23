using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using MelonLoader.Utils;

namespace BluePrinceFramework.Assets
{
    /// <summary>
    /// Thread-safe, lazy-reading ZIP-based `.pak` asset store for Blue Prince mods.
    /// <para>
    /// At startup, only the lightweight ZIP central directory and optional `pak.json` prefix
    /// manifest are indexed (zero asset payloads loaded into RAM). Assets are read on demand
    /// from `.pak` archives, with optional loose-file dev overrides taking precedence.
    /// </para>
    /// <para>
    /// 100% pure .NET BCL (no UnityEngine or Il2Cpp calls), safe to invoke from background
    /// <see cref="System.Threading.Tasks.Task.Run"/> worker threads.
    /// </para>
    /// </summary>
    public static class PakAssetStore
    {
        private sealed class PakHandle
        {
            public string FilePath;
            public string FileName;
            public readonly object SyncRoot = new object();
            public ZipArchive Archive;
            public FileStream Stream;

            public byte[] ReadEntryBytes(string exactEntryName)
            {
                lock (SyncRoot)
                {
                    if (Archive == null)
                    {
                        if (!File.Exists(FilePath)) return null;
                        Stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                        Archive = new ZipArchive(Stream, ZipArchiveMode.Read, leaveOpen: false);
                    }

                    var entry = Archive.GetEntry(exactEntryName);
                    if (entry == null) return null;

                    int cap = entry.Length > 0 && entry.Length < int.MaxValue ? (int)entry.Length : 4096;
                    using var entryStream = entry.Open();
                    using var ms = new MemoryStream(cap);
                    entryStream.CopyTo(ms);
                    return ms.ToArray();
                }
            }

            public bool CopyEntryToFile(string exactEntryName, string destinationPath)
            {
                lock (SyncRoot)
                {
                    if (Archive == null)
                    {
                        if (!File.Exists(FilePath)) return false;
                        Stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                        Archive = new ZipArchive(Stream, ZipArchiveMode.Read, leaveOpen: false);
                    }

                    var entry = Archive.GetEntry(exactEntryName);
                    if (entry == null) return false;

                    string dir = Path.GetDirectoryName(destinationPath);
                    if (!string.IsNullOrEmpty(dir))
                        Directory.CreateDirectory(dir);

                    using var entryStream = entry.Open();
                    using var outStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920);
                    entryStream.CopyTo(outStream, 81920);
                    return true;
                }
            }

            public void Close()
            {
                lock (SyncRoot)
                {
                    try { Archive?.Dispose(); } catch { }
                    try { Stream?.Dispose(); } catch { }
                    Archive = null;
                    Stream = null;
                }
            }
        }

        private sealed class IndexedEntry
        {
            public PakHandle Handle;
            public string ExactEntryName;
            public string NormalizedPath;
        }

        private sealed class PakManifest
        {
            public int Format { get; set; } = 1;
            public string Name { get; set; }
            public Dictionary<string, string> PrefixAliases { get; set; }
        }

        private static readonly JsonSerializerOptions ManifestJsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        private static readonly object IndexLock = new object();
        private static bool _defaultsMounted;
        private static readonly HashSet<string> _mountedPakPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly List<PakHandle> _handles = new List<PakHandle>();
        private static readonly List<string> _looseOverrideDirs = new List<string>();

        // Normalized lowercase forward-slash path -> entry
        private static readonly Dictionary<string, IndexedEntry> _entriesByPath =
            new Dictionary<string, IndexedEntry>(StringComparer.OrdinalIgnoreCase);

        // Legacy logical prefix (e.g. "BluePrinceExpansion.Reddington.Models.") -> pak folder prefix ("reddington/models/")
        private static readonly List<(string LogicalPrefix, string PakPrefix)> _prefixAliases =
            new List<(string, string)>();

        // Explicit fallback alias lookup cache (logical key -> normalized pak path)
        private static readonly Dictionary<string, string> _resolvedAliasCache =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static int MountedPakCount
        {
            get { lock (IndexLock) return _handles.Count; }
        }

        public static int IndexedEntryCount
        {
            get { lock (IndexLock) return _entriesByPath.Count; }
        }

        /// <summary>
        /// Mounts default Blue Prince mod pak directories once (idempotent, thread-safe):
        ///   - `Mods/CornersOfTheRealm/overrides/` (loose dev override files)
        ///   - `Mods/CornersOfTheRealm/paks/*.pak`
        ///   - `Mods/BluePrinceRooms/paks/*.pak`
        ///   - Legacy fallback `Mods/BluePrinceExpansion/paks/*.pak` (if present)
        /// </summary>
        public static void EnsureDefaultRootsMounted()
        {
            lock (IndexLock)
            {
                if (_defaultsMounted) return;
                _defaultsMounted = true;

                string modsDir = MelonEnvironment.ModsDirectory;
                if (string.IsNullOrEmpty(modsDir)) return;

#if DEBUG
                string overrideDir = Path.Combine(modsDir, "CornersOfTheRealm", "overrides");
                if (Directory.Exists(overrideDir))
                    AddLooseOverrideDirectoryLocked(overrideDir);
                string legacyOverrideDir = Path.Combine(modsDir, "BluePrinceExpansion", "overrides");
                if (Directory.Exists(legacyOverrideDir))
                    AddLooseOverrideDirectoryLocked(legacyOverrideDir);
#endif

                MountDirectoryLocked(Path.Combine(modsDir, "BluePrinceRooms", "paks"));
                MountDirectoryLocked(Path.Combine(modsDir, "CornersOfTheRealm", "paks"));
                MountDirectoryLocked(Path.Combine(modsDir, "BluePrinceExpansion", "paks"));

                if (_handles.Count > 0)
                {
                    FrameworkCore.LogInfo(
                        $"[PakAssetStore] Indexed {_entriesByPath.Count} asset(s) across {_handles.Count} .pak archive(s).");
                }
            }
        }

        public static void AddLooseOverrideDirectory(string dirPath)
        {
            if (string.IsNullOrWhiteSpace(dirPath)) return;
            lock (IndexLock) AddLooseOverrideDirectoryLocked(dirPath);
        }

        private static void AddLooseOverrideDirectoryLocked(string dirPath)
        {
            string full = Path.GetFullPath(dirPath);
            for (int i = 0; i < _looseOverrideDirs.Count; i++)
                if (string.Equals(_looseOverrideDirs[i], full, StringComparison.OrdinalIgnoreCase))
                    return;
            _looseOverrideDirs.Add(full);
        }

        public static int MountDirectory(string directoryPath)
        {
            if (string.IsNullOrWhiteSpace(directoryPath)) return 0;
            lock (IndexLock) return MountDirectoryLocked(directoryPath);
        }

        private static int MountDirectoryLocked(string directoryPath)
        {
            if (!Directory.Exists(directoryPath)) return 0;
            string[] files = Directory.GetFiles(directoryPath, "*.pak", SearchOption.TopDirectoryOnly);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);

            int mounted = 0;
            for (int i = 0; i < files.Length; i++)
            {
                if (MountPakLocked(files[i])) mounted++;
            }
            return mounted;
        }

        public static bool MountPak(string pakFilePath)
        {
            if (string.IsNullOrWhiteSpace(pakFilePath)) return false;
            lock (IndexLock) return MountPakLocked(pakFilePath);
        }

        private static bool MountPakLocked(string pakFilePath)
        {
            string fullPath = Path.GetFullPath(pakFilePath);
            if (!File.Exists(fullPath)) return false;
            if (_mountedPakPaths.Contains(fullPath)) return false;

            try
            {
                var handle = new PakHandle
                {
                    FilePath = fullPath,
                    FileName = Path.GetFileName(fullPath)
                };

                int entryCount = 0;
                using (var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false))
                {
                    var entries = zip.Entries;
                    for (int i = 0; i < entries.Count; i++)
                    {
                        var e = entries[i];
                        if (e == null || string.IsNullOrEmpty(e.FullName)) continue;
                        if (e.FullName.EndsWith("/", StringComparison.Ordinal) || e.FullName.EndsWith("\\", StringComparison.Ordinal))
                            continue;

                        string norm = NormalizeKey(e.FullName);
                        if (string.Equals(norm, "pak.json", StringComparison.OrdinalIgnoreCase))
                        {
                            TryReadManifestLocked(e);
                            continue;
                        }

                        _entriesByPath[norm] = new IndexedEntry
                        {
                            Handle = handle,
                            ExactEntryName = e.FullName,
                            NormalizedPath = norm
                        };
                        entryCount++;
                    }
                }

                _mountedPakPaths.Add(fullPath);
                _handles.Add(handle);
                _resolvedAliasCache.Clear();

                FrameworkCore.DebugInfo($"[PakAssetStore] Mounted '{handle.FileName}' ({entryCount} entries).");
                return true;
            }
            catch (Exception ex)
            {
                FrameworkCore.LogWarning($"[PakAssetStore] Failed mounting '{fullPath}': {ex.Message}");
                return false;
            }
        }

        private static void TryReadManifestLocked(ZipArchiveEntry manifestEntry)
        {
            try
            {
                using var s = manifestEntry.Open();
                using var sr = new StreamReader(s, Encoding.UTF8);
                string json = sr.ReadToEnd();
                var manifest = JsonSerializer.Deserialize<PakManifest>(json, ManifestJsonOptions);
                if (manifest?.PrefixAliases == null) return;

                foreach (var kv in manifest.PrefixAliases)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                    string pakPrefix = NormalizeKey(kv.Value ?? "");
                    if (pakPrefix.Length > 0 && !pakPrefix.EndsWith("/", StringComparison.Ordinal))
                        pakPrefix += "/";

                    bool exists = false;
                    for (int i = 0; i < _prefixAliases.Count; i++)
                    {
                        if (string.Equals(_prefixAliases[i].LogicalPrefix, kv.Key, StringComparison.OrdinalIgnoreCase))
                        {
                            _prefixAliases[i] = (kv.Key, pakPrefix);
                            exists = true;
                            break;
                        }
                    }
                    if (!exists)
                        _prefixAliases.Add((kv.Key, pakPrefix));
                }

                // Longest logical prefix first so specific prefixes win over broad ones.
                _prefixAliases.Sort((a, b) => b.LogicalPrefix.Length.CompareTo(a.LogicalPrefix.Length));
            }
            catch (Exception ex)
            {
                FrameworkCore.LogWarning($"[PakAssetStore] Failed parsing pak.json: {ex.Message}");
            }
        }

        /// <summary>
        /// Checks whether an asset exists in any loose override directory or mounted `.pak`.
        /// Accepts either a clean pak path (`reddington/textures/foo.png`) or a legacy logical
        /// resource name (`BluePrinceExpansion.Reddington.Textures.foo.png`).
        /// </summary>
        public static bool Exists(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return false;
            EnsureDefaultRootsMounted();

            string resolvedPath = ResolvePath(key);
            if (TryFindLooseOverrideFile(resolvedPath) != null)
                return true;

            lock (IndexLock)
            {
                return _entriesByPath.ContainsKey(resolvedPath);
            }
        }

        /// <summary>
        /// Reads raw bytes for an asset from loose overrides or a mounted `.pak` archive.
        /// Returns null if not found. Safe to call from background threads.
        /// </summary>
        public static byte[] ReadBytes(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return null;
            EnsureDefaultRootsMounted();

            string resolvedPath = ResolvePath(key);

            string loose = TryFindLooseOverrideFile(resolvedPath);
            if (loose != null)
            {
                try { return File.ReadAllBytes(loose); }
                catch (Exception ex)
                {
                    FrameworkCore.LogWarning($"[PakAssetStore] Failed reading loose override '{loose}': {ex.Message}");
                }
            }

            IndexedEntry entry;
            lock (IndexLock)
            {
                if (!_entriesByPath.TryGetValue(resolvedPath, out entry))
                    return null;
            }

            try
            {
                return entry.Handle.ReadEntryBytes(entry.ExactEntryName);
            }
            catch (Exception ex)
            {
                FrameworkCore.LogWarning($"[PakAssetStore] Failed reading '{entry.ExactEntryName}' from '{entry.Handle.FileName}': {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Reads a UTF-8 text asset from loose overrides or a mounted `.pak` archive.
        /// Returns null if not found.
        /// </summary>
        public static string ReadAllText(string key)
        {
            byte[] bytes = ReadBytes(key);
            if (bytes == null) return null;
            return Encoding.UTF8.GetString(bytes);
        }

        /// <summary>
        /// Opens a standalone seekable <see cref="MemoryStream"/> for the requested asset.
        /// Safe for concurrent background threads. Returns null if not found.
        /// </summary>
        public static MemoryStream OpenStream(string key)
        {
            byte[] bytes = ReadBytes(key);
            return bytes != null ? new MemoryStream(bytes, writable: false) : null;
        }

        /// <summary>
        /// Streams an asset from loose overrides or a mounted `.pak` archive directly to a
        /// filesystem path using a small fixed buffer (zero Large Object Heap allocation).
        /// Useful for large media such as `.mp4` files that require a real file path for
        /// Unity's VideoPlayer (`VideoSource.Url`).
        /// </summary>
        public static bool ExtractToFile(string key, string destinationPath)
        {
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(destinationPath))
                return false;
            EnsureDefaultRootsMounted();

            string resolvedPath = ResolvePath(key);

            string loose = TryFindLooseOverrideFile(resolvedPath);
            if (loose != null)
            {
                try
                {
                    string dir = Path.GetDirectoryName(destinationPath);
                    if (!string.IsNullOrEmpty(dir))
                        Directory.CreateDirectory(dir);
                    File.Copy(loose, destinationPath, overwrite: true);
                    return true;
                }
                catch (Exception ex)
                {
                    FrameworkCore.LogWarning($"[PakAssetStore] Failed copying loose override '{loose}' -> '{destinationPath}': {ex.Message}");
                }
            }

            IndexedEntry entry;
            lock (IndexLock)
            {
                if (!_entriesByPath.TryGetValue(resolvedPath, out entry))
                    return false;
            }

            try
            {
                return entry.Handle.CopyEntryToFile(entry.ExactEntryName, destinationPath);
            }
            catch (Exception ex)
            {
                FrameworkCore.LogWarning($"[PakAssetStore] Failed extracting '{entry.ExactEntryName}' from '{entry.Handle.FileName}': {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Lists normalized entry paths across all mounted `.pak` files matching an optional prefix and suffix.
        /// </summary>
        public static List<string> ListEntries(string prefix = null, string suffix = null)
        {
            EnsureDefaultRootsMounted();
            string normPrefix = string.IsNullOrEmpty(prefix) ? null : NormalizeKey(prefix);
            string normSuffix = string.IsNullOrEmpty(suffix) ? null : NormalizeKey(suffix);

            var results = new List<string>();
            lock (IndexLock)
            {
                foreach (var kv in _entriesByPath)
                {
                    string p = kv.Key;
                    if (normPrefix != null && !p.StartsWith(normPrefix, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (normSuffix != null && !p.EndsWith(normSuffix, StringComparison.OrdinalIgnoreCase))
                        continue;
                    results.Add(kv.Value.NormalizedPath);
                }
            }
            results.Sort(StringComparer.OrdinalIgnoreCase);
            return results;
        }

        /// <summary>
        /// Closes open file handles for a specific `.pak` file (e.g. after finishing zone load).
        /// The lightweight entry index stays intact so the pak reopens transparently if needed again.
        /// </summary>
        public static void ClosePakHandle(string pakFileName)
        {
            if (string.IsNullOrWhiteSpace(pakFileName)) return;
            PakHandle target = null;
            lock (IndexLock)
            {
                for (int i = 0; i < _handles.Count; i++)
                {
                    if (string.Equals(_handles[i].FileName, pakFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        target = _handles[i];
                        break;
                    }
                }
            }
            target?.Close();
        }

        /// <summary>Closes all currently open `.pak` file handles while preserving the asset index.</summary>
        public static void CloseAllOpenHandles()
        {
            List<PakHandle> snapshot;
            lock (IndexLock) snapshot = new List<PakHandle>(_handles);
            for (int i = 0; i < snapshot.Count; i++)
                snapshot[i].Close();
        }

        private static string ResolvePath(string key)
        {
            string trimmed = key.Trim();
            string normDirect = NormalizeKey(trimmed);

            lock (IndexLock)
            {
                if (_entriesByPath.ContainsKey(normDirect))
                    return normDirect;

                if (_resolvedAliasCache.TryGetValue(trimmed, out string cached))
                    return cached;

                for (int i = 0; i < _prefixAliases.Count; i++)
                {
                    var (logicalPrefix, pakPrefix) = _prefixAliases[i];
                    if (trimmed.StartsWith(logicalPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        string tail = NormalizeKey(trimmed.Substring(logicalPrefix.Length));
                        string candidate = pakPrefix + tail;
                        if (_entriesByPath.ContainsKey(candidate))
                        {
                            _resolvedAliasCache[trimmed] = candidate;
                            return candidate;
                        }
                        if (TryFindLooseOverrideFileLocked(candidate) != null)
                            return candidate;
                    }
                }
            }

            return normDirect;
        }

        private static string TryFindLooseOverrideFileLocked(string normalizedPath)
        {
            if (string.IsNullOrEmpty(normalizedPath) || _looseOverrideDirs.Count == 0 || HasParentTraversal(normalizedPath))
                return null;
            string relOs = normalizedPath.Replace('/', Path.DirectorySeparatorChar);
            for (int i = 0; i < _looseOverrideDirs.Count; i++)
            {
                string candidate = TryResolveContainedFile(_looseOverrideDirs[i], relOs);
                if (candidate != null) return candidate;
            }
            return null;
        }

        private static string TryFindLooseOverrideFile(string normalizedPath)
        {
            if (string.IsNullOrEmpty(normalizedPath) || HasParentTraversal(normalizedPath))
                return null;
            List<string> dirs;
            lock (IndexLock)
            {
                if (_looseOverrideDirs.Count == 0) return null;
                dirs = new List<string>(_looseOverrideDirs);
            }

            string relOs = normalizedPath.Replace('/', Path.DirectorySeparatorChar);
            for (int i = 0; i < dirs.Count; i++)
            {
                string candidate = TryResolveContainedFile(dirs[i], relOs);
                if (candidate != null) return candidate;
            }
            return null;
        }

        private static bool HasParentTraversal(string normalizedPath)
        {
            int start = 0;
            int len = normalizedPath.Length;
            while (start < len)
            {
                int slash = normalizedPath.IndexOf('/', start);
                int end = slash < 0 ? len : slash;
                if (end - start == 2 && normalizedPath[start] == '.' && normalizedPath[start + 1] == '.')
                    return true;
                start = end + 1;
            }
            return false;
        }

        private static string TryResolveContainedFile(string rootDir, string relOs)
        {
            if (string.IsNullOrEmpty(rootDir) || string.IsNullOrEmpty(relOs) || Path.IsPathRooted(relOs))
                return null;
            try
            {
                string rootFull = Path.GetFullPath(rootDir);
                string rootWithSep = rootFull.EndsWith(Path.DirectorySeparatorChar)
                    ? rootFull
                    : rootFull + Path.DirectorySeparatorChar;
                string candidate = Path.GetFullPath(Path.Combine(rootFull, relOs));
                if (!candidate.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
                    return null;
                return File.Exists(candidate) ? candidate : null;
            }
            catch
            {
                return null;
            }
        }

        public static string NormalizeKey(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            string s = path.Replace('\\', '/').Trim();
            while (s.StartsWith("./", StringComparison.Ordinal)) s = s.Substring(2);
            while (s.StartsWith("/", StringComparison.Ordinal)) s = s.Substring(1);
            return s;
        }
    }
}
