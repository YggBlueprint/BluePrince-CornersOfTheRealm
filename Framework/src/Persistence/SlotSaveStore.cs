using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace BluePrinceFramework.Persistence
{
    /// <summary>
    /// Modular per-save-slot persistence store using ONE sectioned JSON file per mod:
    /// <c>UserData/CornersOfTheRealm/saves/slot&lt;N&gt;/&lt;modId&gt;.json</c>.
    /// Never touches Blue Prince's encrypted Easy Save 3 files, and cleanly supports
    /// independent strongly-typed feature sections per mod.
    /// </summary>
    public interface ISlotSaveStore
    {
        bool IsSlotLoaded { get; }
        int CurrentSlot { get; }
        bool DeferDiskWritesUntilCommit { get; set; }
        event Action<int> SlotLoaded;

        bool SyncForCurrentSlot();
        void ResetLoadedSlot();
        void DiscardPendingAndReset();
        void ReloadAllFromDisk();
        T GetSection<T>(string modId, string sectionKey) where T : class, new();
        void SetSection<T>(string modId, string sectionKey, T data, bool saveImmediately = true) where T : class;
        void MarkDirty(string modId);
        void SaveMod(string modId);
        void FlushDirty();
        void CommitAllToDisk();
        string ExportModEnvelopeJson(string modId);
        bool ImportModEnvelopeJson(string modId, string json, bool markDirty = true);
    }

    public sealed class SlotSaveStore : ISlotSaveStore
    {
        public static readonly SlotSaveStore Instance = new SlotSaveStore();

        private sealed class ModSaveEnvelope
        {
            public int Format { get; set; } = 1;
            public string ModId { get; set; } = "";
            public Dictionary<string, JsonElement> Sections { get; set; } = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        }

        private sealed class ModRuntimeState
        {
            public string ModId;
            public Dictionary<string, JsonElement> RawSections = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, object> LiveSections = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            public bool LoadedFromDisk;
            public bool Dirty;
        }

        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        private static readonly JsonSerializerOptions CompactJsonOpts = new JsonSerializerOptions
        {
            WriteIndented = false,
            PropertyNameCaseInsensitive = true
        };

        // Bidirectional envelope codec (matching YggBp-QuickSave):
        //   Debug builds write human-readable indented JSON; Release builds write an obfuscated binary
        //   envelope (Magic "BPSS" + version + 16-byte IV + AES-256-CBC(GZip(JSON)) + HMAC-SHA256).
        //   Both Debug and Release builds transparently read both formats.
        private static readonly byte[] EnvelopeMagic = { (byte)'B', (byte)'P', (byte)'S', (byte)'S' };
        private const byte EnvelopeVersion = 1;
        private const int IvSize = 16;
        private const int MacSize = 32;
        private const int HeaderSize = 4 + 1 + IvSize;
        private const int AesBlockSize = 16;
        private const int MinEnvelopeSize = HeaderSize + AesBlockSize + MacSize;

        private static readonly byte[] EncryptionKey = SHA256.HashData(
            Encoding.UTF8.GetBytes("BluePrince.SlotSave.v1::MountHollyEstate::EncKey"));
        private static readonly byte[] MacKey = SHA256.HashData(
            Encoding.UTF8.GetBytes("BluePrince.SlotSave.v1::MountHollyEstate::MacKey"));

        public static bool UseEncryptedFormatByDefault =>
#if DEBUG
            false;
#else
            true;
#endif

        private readonly Dictionary<string, ModRuntimeState> _mods = new Dictionary<string, ModRuntimeState>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _knownModIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private int _loadedSlot = -1;

        public bool IsSlotLoaded => _loadedSlot > 0;
        public int CurrentSlot => _loadedSlot;
        public bool DeferDiskWritesUntilCommit { get; set; } = true;
        public IReadOnlyCollection<string> RegisteredModIds => _knownModIds;

        public event Action<int> SlotLoaded;

        private SlotSaveStore() { }

        /// <summary>Registers a mod ID so external integrations (e.g., QuickSave) know its per-slot JSON filename.</summary>
        public void RegisterMod(string modId)
        {
            if (string.IsNullOrWhiteSpace(modId)) return;
            _knownModIds.Add(SanitizeModId(modId));
        }

        public static string GetRelativeSideFileTemplate(string modId)
            => $"UserData/CornersOfTheRealm/saves/slot{{slot}}/{SanitizeModId(modId)}.json";

        public bool SyncForCurrentSlot()
        {
            if (_loadedSlot > 0) return true;
            int slot = FrameworkCore.SaveSlot();
            if (slot <= 0) return false;

            _loadedSlot = slot;
            foreach (var kv in _mods)
            {
                kv.Value.RawSections.Clear();
                kv.Value.LiveSections.Clear();
                kv.Value.LoadedFromDisk = false;
                kv.Value.Dirty = false;
            }

            SlotLoaded?.Invoke(slot);
            return true;
        }

        public void ResetLoadedSlot()
        {
            // When transactional day-end commits are enabled, uncommitted mid-day writes are
            // discarded cleanly on Quit-without-saving / Alt+F4 / QuickSave & Quit so disk state
            // stays 100% aligned with vanilla Easy Save 3. Real Call-it-a-Day commits flush via
            // CommitAllToDisk() before scene exit.
            if (!DeferDiskWritesUntilCommit)
                FlushDirty();
            DiscardPendingAndReset();
        }

        public void DiscardPendingAndReset()
        {
            _loadedSlot = -1;
            foreach (var kv in _mods)
            {
                kv.Value.RawSections.Clear();
                kv.Value.LiveSections.Clear();
                kv.Value.LoadedFromDisk = false;
                kv.Value.Dirty = false;
            }
        }

        public void ReloadAllFromDisk()
        {
            int slot = FrameworkCore.SaveSlot();
            if (slot <= 0)
            {
                DiscardPendingAndReset();
                return;
            }

            _loadedSlot = slot;
            foreach (var kv in _mods)
            {
                kv.Value.RawSections.Clear();
                kv.Value.LiveSections.Clear();
                kv.Value.LoadedFromDisk = false;
                kv.Value.Dirty = false;
            }

            SlotLoaded?.Invoke(slot);
        }

        public T GetSection<T>(string modId, string sectionKey) where T : class, new()
        {
            if (string.IsNullOrWhiteSpace(modId) || string.IsNullOrWhiteSpace(sectionKey))
                return new T();

            string cleanModId = SanitizeModId(modId);
            RegisterMod(cleanModId);

            if (_loadedSlot <= 0)
                SyncForCurrentSlot();

            var state = GetOrLoadModState(cleanModId);
            if (state.LiveSections.TryGetValue(sectionKey, out var cached) && cached is T typed)
                return typed;

            T instance = null;
            if (state.RawSections.TryGetValue(sectionKey, out var rawEl))
            {
                try
                {
                    instance = rawEl.Deserialize<T>(JsonOpts);
                }
                catch (Exception ex)
                {
                    FrameworkCore.LogWarning($"[SlotSaveStore] Failed deserializing '{cleanModId}.{sectionKey}': {ex.Message}");
                }
            }

            instance ??= new T();
            state.LiveSections[sectionKey] = instance;
            return instance;
        }

        public void SetSection<T>(string modId, string sectionKey, T data, bool saveImmediately = true) where T : class
        {
            if (string.IsNullOrWhiteSpace(modId) || string.IsNullOrWhiteSpace(sectionKey) || data == null)
                return;

            string cleanModId = SanitizeModId(modId);
            RegisterMod(cleanModId);

            if (_loadedSlot <= 0)
                SyncForCurrentSlot();

            var state = GetOrLoadModState(cleanModId);
            state.LiveSections[sectionKey] = data;
            state.Dirty = true;

            if (saveImmediately && !DeferDiskWritesUntilCommit)
                SaveMod(cleanModId);
        }

        public void SetSectionImmediate<T>(string modId, string sectionKey, T data) where T : class
        {
            if (string.IsNullOrWhiteSpace(modId) || string.IsNullOrWhiteSpace(sectionKey) || data == null)
                return;

            string cleanModId = SanitizeModId(modId);
            RegisterMod(cleanModId);

            if (_loadedSlot <= 0)
                SyncForCurrentSlot();

            var state = GetOrLoadModState(cleanModId);
            state.LiveSections[sectionKey] = data;
            state.Dirty = true;
            SaveMod(cleanModId);
        }

        public void MarkDirty(string modId)
        {
            if (string.IsNullOrWhiteSpace(modId)) return;
            string cleanModId = SanitizeModId(modId);
            if (_mods.TryGetValue(cleanModId, out var state))
                state.Dirty = true;
        }

        public void SaveMod(string modId)
        {
            if (string.IsNullOrWhiteSpace(modId)) return;
            int slot = FrameworkCore.SaveSlot();
            if (slot <= 0) return;
            _loadedSlot = slot;

            string cleanModId = SanitizeModId(modId);
            var state = GetOrLoadModState(cleanModId);
            string path = FrameworkCore.SlotFile(cleanModId + ".json");
            if (string.IsNullOrEmpty(path)) return;

            try
            {
                var outSections = new Dictionary<string, JsonElement>(state.RawSections, StringComparer.OrdinalIgnoreCase);
                foreach (var kv in state.LiveSections)
                {
                    if (kv.Value == null) continue;
                    outSections[kv.Key] = JsonSerializer.SerializeToElement(kv.Value, kv.Value.GetType(), JsonOpts);
                }

                var envelope = new ModSaveEnvelope
                {
                    Format = 1,
                    ModId = cleanModId,
                    Sections = outSections
                };

                byte[] payload = EncodeEnvelope(envelope, UseEncryptedFormatByDefault);
                WriteBytesAtomic(path, payload);
                state.RawSections = outSections;
                state.Dirty = false;
            }
            catch (Exception ex)
            {
                FrameworkCore.LogError($"[SlotSaveStore] Failed saving '{path}': {ex.Message}");
            }
        }

        public void FlushDirty()
        {
            if (_loadedSlot <= 0) return;
            foreach (var kv in _mods)
            {
                if (kv.Value.Dirty)
                    SaveMod(kv.Key);
            }
        }

        public void CommitAllToDisk()
        {
            int slot = FrameworkCore.SaveSlot();
            if (slot <= 0) return;
            _loadedSlot = slot;
            foreach (var kv in _mods)
            {
                if (kv.Value.Dirty)
                    SaveMod(kv.Key);
            }
        }

        public string ExportModEnvelopeJson(string modId)
        {
            if (string.IsNullOrWhiteSpace(modId)) return null;
            if (_loadedSlot <= 0) SyncForCurrentSlot();
            if (_loadedSlot <= 0) return null;

            string cleanModId = SanitizeModId(modId);
            var state = GetOrLoadModState(cleanModId);
            var outSections = new Dictionary<string, JsonElement>(state.RawSections, StringComparer.OrdinalIgnoreCase);
            foreach (var kv in state.LiveSections)
            {
                if (kv.Value == null) continue;
                outSections[kv.Key] = JsonSerializer.SerializeToElement(kv.Value, kv.Value.GetType(), CompactJsonOpts);
            }

            var envelope = new ModSaveEnvelope
            {
                Format = 1,
                ModId = cleanModId,
                Sections = outSections
            };
            return JsonSerializer.Serialize(envelope, CompactJsonOpts);
        }

        public bool ImportModEnvelopeJson(string modId, string json, bool markDirty = true)
        {
            if (string.IsNullOrWhiteSpace(modId) || string.IsNullOrWhiteSpace(json))
                return false;

            int slot = FrameworkCore.SaveSlot();
            if (slot > 0) _loadedSlot = slot;

            string cleanModId = SanitizeModId(modId);
            RegisterMod(cleanModId);

            try
            {
                var envelope = JsonSerializer.Deserialize<ModSaveEnvelope>(json, JsonOpts);
                if (envelope == null || envelope.Sections == null)
                    return false;

                if (!_mods.TryGetValue(cleanModId, out var state))
                {
                    state = new ModRuntimeState { ModId = cleanModId };
                    _mods[cleanModId] = state;
                }

                state.RawSections = new Dictionary<string, JsonElement>(envelope.Sections, StringComparer.OrdinalIgnoreCase);
                state.LiveSections.Clear();
                state.LoadedFromDisk = true;
                state.Dirty = markDirty;
                FrameworkCore.DebugInfo(
                    $"[SlotSaveStore] Imported staged envelope for mod '{cleanModId}' ({state.RawSections.Count} section(s), dirty={markDirty}).");
                return true;
            }
            catch (Exception ex)
            {
                FrameworkCore.LogWarning($"[SlotSaveStore] ImportModEnvelopeJson('{cleanModId}') failed: {ex.Message}");
                return false;
            }
        }

        private ModRuntimeState GetOrLoadModState(string cleanModId)
        {
            if (!_mods.TryGetValue(cleanModId, out var state))
            {
                state = new ModRuntimeState { ModId = cleanModId };
                _mods[cleanModId] = state;
            }

            if (state.LoadedFromDisk || _loadedSlot <= 0)
                return state;

            state.LoadedFromDisk = true;
            string path = FrameworkCore.SlotFile(cleanModId + ".json");
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return state;

            try
            {
                byte[] raw = File.ReadAllBytes(path);
                var envelope = DecodeEnvelope(raw, out bool wasEncrypted);
                if (envelope != null && envelope.Sections != null)
                {
                    state.RawSections = new Dictionary<string, JsonElement>(envelope.Sections, StringComparer.OrdinalIgnoreCase);
                    FrameworkCore.DebugInfo(
                        $"[SlotSaveStore] Loaded slot {_loadedSlot} mod '{cleanModId}' " +
                        $"({state.RawSections.Count} section(s), format={(wasEncrypted ? "encrypted" : "json")}).");
                }
            }
            catch (Exception ex)
            {
                FrameworkCore.LogWarning($"[SlotSaveStore] Failed reading '{path}', starting fresh: {ex.Message}");
            }

            return state;
        }

        private static bool IsEncryptedEnvelope(ReadOnlySpan<byte> data)
        {
            return data.Length >= EnvelopeMagic.Length &&
                   data[0] == EnvelopeMagic[0] &&
                   data[1] == EnvelopeMagic[1] &&
                   data[2] == EnvelopeMagic[2] &&
                   data[3] == EnvelopeMagic[3];
        }

        private static byte[] EncodeEnvelope(ModSaveEnvelope envelope, bool encrypt)
        {
            if (!encrypt)
                return JsonSerializer.SerializeToUtf8Bytes(envelope, JsonOpts);

            byte[] compactJson = JsonSerializer.SerializeToUtf8Bytes(envelope, CompactJsonOpts);
            byte[] compressed;
            using (var ms = new MemoryStream())
            {
                using (var gzip = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
                    gzip.Write(compactJson, 0, compactJson.Length);
                compressed = ms.ToArray();
            }

            byte[] iv = new byte[IvSize];
            RandomNumberGenerator.Fill(iv);

            byte[] ciphertext;
            using (var aes = Aes.Create())
            {
                aes.KeySize = 256;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = EncryptionKey;
                aes.IV = iv;
                using var enc = aes.CreateEncryptor();
                ciphertext = enc.TransformFinalBlock(compressed, 0, compressed.Length);
            }

            int payloadLength = HeaderSize + ciphertext.Length;
            byte[] output = new byte[payloadLength + MacSize];
            Buffer.BlockCopy(EnvelopeMagic, 0, output, 0, EnvelopeMagic.Length);
            output[4] = EnvelopeVersion;
            Buffer.BlockCopy(iv, 0, output, 5, IvSize);
            Buffer.BlockCopy(ciphertext, 0, output, HeaderSize, ciphertext.Length);

            using (var hmac = new HMACSHA256(MacKey))
            {
                byte[] mac = hmac.ComputeHash(output, 0, payloadLength);
                Buffer.BlockCopy(mac, 0, output, payloadLength, MacSize);
            }

            return output;
        }

        private static ModSaveEnvelope DecodeEnvelope(byte[] data, out bool wasEncrypted)
        {
            if (data == null || data.Length == 0)
                throw new InvalidDataException("Save file is empty.");

            if (IsEncryptedEnvelope(data))
            {
                wasEncrypted = true;
                if (data.Length < MinEnvelopeSize)
                    throw new InvalidDataException($"Truncated save envelope ({data.Length} bytes).");
                if (data[4] != EnvelopeVersion)
                    throw new InvalidDataException($"Unsupported save envelope version {data[4]}.");

                int payloadLength = data.Length - MacSize;
                int cipherLength = payloadLength - HeaderSize;
                if (cipherLength <= 0 || (cipherLength % AesBlockSize) != 0)
                    throw new InvalidDataException("Invalid save ciphertext length.");

                using (var hmac = new HMACSHA256(MacKey))
                {
                    byte[] expectedMac = hmac.ComputeHash(data, 0, payloadLength);
                    if (!CryptographicOperations.FixedTimeEquals(expectedMac, data.AsSpan(payloadLength, MacSize)))
                        throw new InvalidDataException("Save integrity check failed.");
                }

                byte[] iv = new byte[IvSize];
                Buffer.BlockCopy(data, 5, iv, 0, IvSize);

                byte[] compressed;
                using (var aes = Aes.Create())
                {
                    aes.KeySize = 256;
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;
                    aes.Key = EncryptionKey;
                    aes.IV = iv;
                    using var dec = aes.CreateDecryptor();
                    compressed = dec.TransformFinalBlock(data, HeaderSize, cipherLength);
                }

                using var compressedStream = new MemoryStream(compressed, writable: false);
                using var gzip = new GZipStream(compressedStream, CompressionMode.Decompress);
                return JsonSerializer.Deserialize<ModSaveEnvelope>(gzip, JsonOpts);
            }

            wasEncrypted = false;
            ReadOnlySpan<byte> jsonSpan = data;
            if (jsonSpan.Length >= 3 && jsonSpan[0] == 0xEF && jsonSpan[1] == 0xBB && jsonSpan[2] == 0xBF)
                jsonSpan = jsonSpan.Slice(3);
            return JsonSerializer.Deserialize<ModSaveEnvelope>(jsonSpan, JsonOpts);
        }

        private static void WriteBytesAtomic(string targetPath, byte[] data)
        {
            string dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            string tmpPath = targetPath + ".tmp";
            try
            {
                File.WriteAllBytes(tmpPath, data);
                File.Move(tmpPath, targetPath, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                throw;
            }
        }

        private static string SanitizeModId(string modId)
        {
            var chars = modId.Trim().ToLowerInvariant().ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                char c = chars[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '-' || c == '_';
                if (!ok) chars[i] = '_';
            }
            return new string(chars);
        }
    }
}
