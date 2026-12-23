using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using BluePrinceFramework.Scene;
using Il2Cpp;
using MelonLoader;
using MelonLoader.Utils;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace BluePrinceFramework
{
    /// <summary>
    /// Standalone core runtime &amp; low-level Unity/IL2CPP bridge for <c>BluePrinceFramework</c>.
    /// Holds ZERO references to <c>BluePrinceRooms</c> or <c>BluePrinceExpansion</c> so the entire
    /// <c>BluePrinceFramework.*</c> layer can compile into its own standalone SDK DLL cleanly.
    /// </summary>
    public static class FrameworkCore
    {
        private static MelonLogger.Instance _log;
        private static Func<bool> _verbosePredicate;
        private static string _dataFolder;

        private static IntPtr _cacheGridPtr = IntPtr.Zero;
        private static int _cacheSceneHandle = int.MinValue;
        private static readonly Dictionary<string, GameObject> _sceneObjCache = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private static readonly Dictionary<string, float> _sceneObjMissingUntil = new Dictionary<string, float>(StringComparer.Ordinal);

        public static MelonLogger.Instance Log => _log;

        public static string DataFolder =>
            !string.IsNullOrEmpty(_dataFolder)
                ? _dataFolder
                : Path.Combine(MelonEnvironment.UserDataDirectory, "CornersOfTheRealm");

        public static bool IsVerboseEnabled
        {
            get
            {
                if (_verbosePredicate != null) return _verbosePredicate();
#if DEBUG
                return true;
#else
                return false;
#endif
            }
        }

        public static void AddVerbosePredicate(Func<bool> predicate)
        {
            if (predicate == null) return;
            var prev = _verbosePredicate;
            _verbosePredicate = prev == null ? predicate : () => prev() || predicate();
        }

        public static void Initialize(MelonLogger.Instance logger, string dataFolder = null, Func<bool> verbosePredicate = null)
        {
            if (logger != null) _log = logger;
            if (!string.IsNullOrEmpty(dataFolder)) _dataFolder = dataFolder;
            if (verbosePredicate != null) AddVerbosePredicate(verbosePredicate);
        }

        public static void LogInfo(string msg) => _log?.Msg(msg);
        public static void LogWarning(string msg) => _log?.Warning(msg);
        public static void LogError(string msg) => _log?.Error(msg);

        [InterpolatedStringHandler]
        public ref struct DebugLogHandler
        {
            private DefaultInterpolatedStringHandler _inner;
            public bool IsEnabled { get; }

            public DebugLogHandler(int literalLength, int formattedCount, out bool shouldAppend)
            {
                IsEnabled = IsVerboseEnabled;
                shouldAppend = IsEnabled;
                _inner = IsEnabled ? new DefaultInterpolatedStringHandler(literalLength, formattedCount) : default;
            }

            public void AppendLiteral(string s) => _inner.AppendLiteral(s);
            public void AppendFormatted<T>(T value) => _inner.AppendFormatted(value);
            public void AppendFormatted<T>(T value, string format) => _inner.AppendFormatted(value, format);
            public void AppendFormatted<T>(T value, int alignment) => _inner.AppendFormatted(value, alignment);
            public void AppendFormatted<T>(T value, int alignment, string format) => _inner.AppendFormatted(value, alignment, format);
            public void AppendFormatted(string value) => _inner.AppendFormatted(value);
            public void AppendFormatted(string value, int alignment = 0, string format = null) => _inner.AppendFormatted(value, alignment, format);
            public void AppendFormatted(object value, int alignment = 0, string format = null) => _inner.AppendFormatted(value, alignment, format);
            public void AppendFormatted(ReadOnlySpan<char> value) => _inner.AppendFormatted(value);

            internal string ToStringAndClear() => _inner.ToStringAndClear();
        }

        public static void DebugInfo(string msg)
        {
            if (IsVerboseEnabled)
                _log?.Msg(msg);
        }

        public static void DebugInfo(ref DebugLogHandler handler)
        {
            if (handler.IsEnabled)
                _log?.Msg(handler.ToStringAndClear());
        }

        public static int Day()
        {
            var f = GameSceneCache.GetPersistentFsm();
            return f != null ? f.FsmVariables.GetFsmInt("DAY").Value : -1;
        }

        public static int SaveSlot()
        {
            var f = GameSceneCache.GetPersistentFsm();
            return f != null ? f.FsmVariables.GetFsmInt("SaveSlot").Value : -1;
        }

        public static string SlotFile(string fileName)
        {
            int slot = SaveSlot();
            if (slot <= 0) return null;
            string dir = Path.Combine(DataFolder, "saves", $"slot{slot}");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, fileName);
        }

        public static T Find<T>(Func<T, bool> match) where T : Component
        {
            var all = Resources.FindObjectsOfTypeAll<T>();
            for (int i = 0; i < all.Length; i++)
                if (all[i] != null && all[i].gameObject.scene.IsValid() && match(all[i]))
                    return all[i];
            return null;
        }

        public static GameObject FindSceneObject(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            EnsureCacheCurrent();

            if (_sceneObjCache.TryGetValue(name, out var cached))
            {
                if (cached != null && cached.scene.IsValid())
                    return cached;
                _sceneObjCache.Remove(name);
            }

            float now = Time.unscaledTime;
            if (_sceneObjMissingUntil.TryGetValue(name, out float retryAt) && now < retryAt)
                return null;

            var go = GameObject.Find(name);
            if (go == null)
            {
                var t = Find<Transform>(x => x.name == name);
                go = t?.gameObject;
            }

            if (go != null)
            {
                _sceneObjCache[name] = go;
                _sceneObjMissingUntil.Remove(name);
                return go;
            }

            _sceneObjMissingUntil[name] = now + 2.0f;
            return null;
        }

        private static void EnsureCacheCurrent()
        {
            var gm = GridManager.Instance;
            IntPtr gridPtr = gm != null ? gm.Pointer : IntPtr.Zero;
            int sceneHandle = SceneManager.GetActiveScene().handle;
            if (gridPtr == _cacheGridPtr && sceneHandle == _cacheSceneHandle) return;

            _cacheGridPtr = gridPtr;
            _cacheSceneHandle = sceneHandle;
            _sceneObjCache.Clear();
            _sceneObjMissingUntil.Clear();
        }
    }
}
