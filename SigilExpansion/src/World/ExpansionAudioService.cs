using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using BluePrinceRooms;
using HarmonyLib;
using Il2Cpp;
using Il2CppCosimo.Music;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    public enum MixerBus
    {
        Music = 0,
        RoomAmbience = 1,
        ExteriorAmbience = 2,
        TheGrounds = 3,
        Gameplay = 4,
        BackgroundFx = 5,
        Player = 6
    }

#if DEBUG
    public enum AudioDebugKind
    {
        Music = 0,
        Sfx = 1
    }
#endif

    public struct LayeredSfxLayer
    {
        public string ClipName;
        public float StartTime;
        public float EndTime;
        public float ClipOffset;
        public float PeakVolume;
        public float FadeIn;
        public float FadeOut;
        public float PitchStart;
        public float PitchEnd;
        public float PitchCurveDuration; // <= 0 uses (EndTime - StartTime)
        public bool UseRideSpeedPitch;   // true = minecart accel -> cruise -> brake envelope

        public LayeredSfxLayer(
            string clipName,
            float startTime,
            float endTime,
            float clipOffset,
            float peakVolume,
            float fadeIn,
            float fadeOut,
            float pitchStart,
            float pitchEnd = -1f,
            float pitchCurveDuration = 0f,
            bool useRideSpeedPitch = false)
        {
            ClipName = clipName;
            StartTime = startTime;
            EndTime = endTime;
            ClipOffset = clipOffset;
            PeakVolume = peakVolume;
            FadeIn = fadeIn;
            FadeOut = fadeOut;
            PitchStart = pitchStart;
            PitchEnd = pitchEnd > 0f ? pitchEnd : pitchStart;
            PitchCurveDuration = pitchCurveDuration;
            UseRideSpeedPitch = useRideSpeedPitch;
        }
    }

#if DEBUG
    public sealed class AudioDebugRecord
    {
        public int Id;
        public AudioDebugKind Kind;
        public string Name;
        public string Detail;
        public string SourceContext;
        public float StartedAt;
        public float EndedAt; // < 0 while actively playing; >= 0 when ended (or scheduled end time)
        public bool IsLoop;
        public string Key;
        public AudioSource TrackedSource;
        public string TrackManagerGroupId;
        public float LastVolume;
    }
#endif

    /// <summary>
    /// Centralized, IL2CPP-safe, zero-alloc audio coordinator for Blue Prince Expansion (Priority 15).
    /// - Resolves vanilla Master Mixer buses and AudioClips once per process (NEVER calls FindObjectsOfTypeAll in OnUpdate).
    /// - Routes all expansion 2D/3D one-shots, spatial loops, and procedural audio cleanly through vanilla Master Mixer groups.
    /// - Coordinates Cosimo.Music.TrackManager (vanilla groups, parallel stems, evolving stages, revived inactive groups like
    ///   `Under the Blackbridge Open`, and active-music ducking/restoration for Solitary Confinement & B2 dead ends).
    /// - Drives declarative `RoomPackage.Audio` hooks on drafted room transitions (`OnDraftedRoomChanged`).
    /// </summary>
    public sealed class ExpansionAudioService : IExpansionModule
    {
        public string Name => "Expansion Audio Service";
        public int Priority => 15;

        private static readonly string[] BusNames =
        {
            "Music",
            "Room Ambience",
            "Exterior Ambience",
            "The Grounds",
            "Pickup/Gameplay/Doors",
            "Background Fx",
            "Player"
        };

        // Process-wide static asset caches (populated once on first level2 load; AudioClips & MixerGroups live in sharedassets2)
        private static bool _cachesBuilt;
        private static readonly Dictionary<string, AudioClip> _clipCache = new Dictionary<string, AudioClip>(StringComparer.OrdinalIgnoreCase);
        private static readonly AudioMixerGroup[] _busGroups = new AudioMixerGroup[7];

        // Per-day scene objects (rebuilt cleanly on OnNewDay)
        private const int Pool2DSize = 16;
        private static GameObject _audioRigRoot;
        private static AudioSource[] _pool2DSources;
        private static float[] _pool2DEndTime;
        private static MixerBus[] _pool2DBus;
        private static AudioSource[] _pool3DSources;
        private static int _pool3DCursor;
        private static AudioSource[] _poolLayeredSources;
        private static bool[] _poolLayeredInUse;
        private static AudioSource _bellReverbSource;
        private static AudioReverbFilter _bellReverbFilter;

        private sealed class ActiveLayeredCue
        {
            public string CueName;
            public MixerBus Bus;
            public bool Is3D;
            public Vector3 WorldPos;
            public float MaxDist;
            public LayeredSfxLayer[] Layers;
            public AudioClip[] ResolvedClips;
            public int[] PoolSlot;
            public bool[] Started;
            public bool[] Finished;
            public float Elapsed;
            public float TotalDuration;
        }

        private static readonly List<ActiveLayeredCue> _activeLayeredCues = new List<ActiveLayeredCue>(4);

        // Per-day music state
        private static readonly HashSet<string> _playedOnceToday = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, float> _duckReasons = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        private static string _duckedGroupId;
        private static bool _isDucked;
        private static string _activeDeclarativeDuckRoom;
        private static bool _revivedBlackbridgeOpenToday;
        private static Transform _cachedTrackManagerTf;
        private static IntPtr _cachedGridPtr = IntPtr.Zero;

        // Cached Pink Drought river-mute refs (resolved O(depth) under /DAY/Ambience)
        private static AudioSource _vanillaRiverSource;
        private static AudioSource _vanillaWaterfallSource;
        private static float _vanillaWaterfallBaseVol = -1f;
        private static bool _riverMutedForDrought;

        // Proximity-gated 3D ambient loops (prevents distant zone loops from starting during dawn loading
        // or leaking FMOD voices while the player is out of range / while AudioListener is disabled)
        private struct Proximity3DLoop
        {
            public AudioSource Source;
            public int InstanceId;
            public float WakeRadiusSq;
            public float SleepRadiusSq;
            public float StartOffsetSec;
            public bool AppliedOffset;
        }

        private static readonly List<Proximity3DLoop> _proximity3DLoops = new List<Proximity3DLoop>(16);
        private static float _nextProximityPollAt;

#if DEBUG
        // Expansion Audio Debug Monitor (tracks expansion-initiated music & SFX; 3s linger + 1s fade)
        public const float DebugRecordLingerSeconds = 3.0f;
        public const float DebugRecordFadeSeconds = 1.0f;

        private struct TrackedContinuousSource
        {
            public AudioSource Source;
            public MixerBus Bus;
            public int InstanceId;
            public AudioClip LastClip;
            public string LastClipName;
            public string SourceContext;
        }

        private static readonly string[] BusShortNames =
        {
            "Music",
            "RoomAmb",
            "ExtAmb",
            "Grounds",
            "Gameplay",
            "BgFx",
            "Player"
        };

        private static readonly List<AudioDebugRecord> _debugRecords = new List<AudioDebugRecord>(32);
        private static readonly List<TrackedContinuousSource> _trackedContinuousSources = new List<TrackedContinuousSource>(32);
        private static int _nextDebugRecordId = 1;
        private static float _nextDebugPollAt;

        public static IReadOnlyList<AudioDebugRecord> DebugRecords => _debugRecords;
#endif

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            ExpansionRegistry.DraftedRoomChanged += HandleDraftedRoomChanged;
            ExpansionCore.DebugInfo("[ExpansionAudioService] Initialized.");
        }

        public void OnNewDay(int dayNumber)
        {
            try
            {
                EnsureCachesLoaded();
                ResetDayState();
                EnsureRuntimeSources();
                RestoreRiverAudioIfNeeded();
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[ExpansionAudioService] OnNewDay error: {ex}");
            }
        }

        public void OnUpdate()
        {
            if (GridManager.Instance == null) return;
            if (_activeLayeredCues.Count > 0)
                TickLayeredCues(Mathf.Min(Time.unscaledDeltaTime, 0.05f));

            float now = Time.unscaledTime;
            if (_proximity3DLoops.Count > 0 && now >= _nextProximityPollAt)
            {
                _nextProximityPollAt = now + 0.25f;
                TickProximity3DLoops();
            }

#if DEBUG
            if (now < _nextDebugPollAt) return;
            _nextDebugPollAt = now + 0.20f;
            TickDebugAudioTracking(now);
#endif
        }


        // =====================================================================
        // Static Asset & Mixer Bus Cache (Zero Global Scans During Gameplay!)
        // =====================================================================

        public static void EnsureCachesLoaded()
        {
            if (_cachesBuilt && _clipCache.Count > 0) return;

            try
            {
                var clips = Resources.FindObjectsOfTypeAll<AudioClip>();
                for (int i = 0; i < clips.Length; i++)
                {
                    var c = clips[i];
                    if (c == null || string.IsNullOrEmpty(c.name)) continue;
                    if (!_clipCache.ContainsKey(c.name))
                        _clipCache[c.name] = c;
                }

                var groups = Resources.FindObjectsOfTypeAll<AudioMixerGroup>();
                for (int i = 0; i < groups.Length; i++)
                {
                    var g = groups[i];
                    if (g == null || string.IsNullOrEmpty(g.name)) continue;
                    for (int b = 0; b < BusNames.Length; b++)
                    {
                        if (_busGroups[b] == null && string.Equals(g.name, BusNames[b], StringComparison.OrdinalIgnoreCase))
                            _busGroups[b] = g;
                    }
                }

                if (_clipCache.Count > 50)
                    _cachesBuilt = true;

                ExpansionCore.DebugInfo($"[ExpansionAudioService] Cached {_clipCache.Count} AudioClips and Master Mixer buses.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[ExpansionAudioService] EnsureCachesLoaded warning: {ex.Message}");
            }
        }

        public static AudioClip GetClip(string clipName)
        {
            if (string.IsNullOrWhiteSpace(clipName)) return null;
            if (!_cachesBuilt) EnsureCachesLoaded();
            return _clipCache.TryGetValue(clipName, out var clip) ? clip : null;
        }

        public static AudioMixerGroup GetMixerGroup(MixerBus bus)
        {
            if (!_cachesBuilt) EnsureCachesLoaded();
            int idx = (int)bus;
            return (idx >= 0 && idx < _busGroups.Length) ? _busGroups[idx] : null;
        }

        public static void BindMixerGroup(
            AudioSource src,
            MixerBus bus,
            [CallerFilePath] string callerFile = "",
            [CallerMemberName] string callerMember = "")
        {
            BindMixerGroupInternal(src, bus, trackContinuous: true, FormatCaller(callerFile, callerMember));
        }

        private static void BindMixerGroupInternal(AudioSource src, MixerBus bus, bool trackContinuous, string sourceContext = null)
        {
            if (src == null) return;
            var mg = GetMixerGroup(bus);
            if (mg != null) src.outputAudioMixerGroup = mg;
            if (trackContinuous)
                RegisterTrackedContinuousSource(src, bus, sourceContext);
        }

        /// <summary>
        /// Configures a 3D AudioSource with a smooth inverse-distance custom rolloff curve normalized to [0..1]
        /// (Unity's internal CustomRolloff domain where 1.0 == maxDistance) that reaches exact 0.0 at maxDistance.
        /// NEVER use raw AudioRolloffMode.Logarithmic on 3D sources in Unity: Unity's Logarithmic mode clamps
        /// permanently at (minDistance / maxDistance) past maxDistance, leaking distant loops globally across the estate!
        /// </summary>
        public static void ApplyZeroTail3DRolloff(AudioSource src, float minDist, float maxDist)
        {
            if (src == null) return;
            float minD = Mathf.Max(0.1f, minDist);
            float maxD = Mathf.Max(minD + 0.5f, maxDist);

            src.minDistance = minD;
            src.maxDistance = maxD;
            src.rolloffMode = AudioRolloffMode.Custom;

            try
            {
                // Unity evaluates CustomRolloff in normalized [0..1] distance space (t = dist / maxDistance),
                // matching vanilla Blue Prince's serialized level2 rolloffCustomCurve (0..1 -> 1.0..0.0).
                float tMin = Mathf.Clamp(minD / maxD, 0.02f, 0.90f);
                float t25 = Mathf.Lerp(tMin, 1.0f, 0.25f);
                float t50 = Mathf.Lerp(tMin, 1.0f, 0.50f);
                float t75 = Mathf.Lerp(tMin, 1.0f, 0.75f);

                float v25 = (tMin / t25) * 0.75f;
                float v50 = (tMin / t50) * 0.50f;
                float v75 = (tMin / t75) * 0.25f;

                var curve = new AnimationCurve();
                curve.AddKey(new Keyframe(0f, 1f));
                curve.AddKey(new Keyframe(tMin, 1f));
                curve.AddKey(new Keyframe(t25, v25));
                curve.AddKey(new Keyframe(t50, v50));
                curve.AddKey(new Keyframe(t75, v75));
                curve.AddKey(new Keyframe(1f, 0f));

                src.SetCustomCurve(AudioSourceCurveType.CustomRolloff, curve);
            }
            catch
            {
                // Guaranteed zero-tail fallback if SetCustomCurve ever throws
                src.rolloffMode = AudioRolloffMode.Linear;
            }
        }

        /// <summary>
        /// Registers a 3D looping ambient <see cref="AudioSource"/> for proximity-gated playback:
        /// keeps the source stopped during scene initialization / dawn loading and whenever the player
        /// is beyond <c>maxDist + sleepMargin</c>, starting it seamlessly only when the player approaches
        /// within <c>maxDist + wakeMargin</c> (where the zero-tail rolloff curve is still 0.0).
        /// Prevents distant water/wind loops from snapping on audibly during dawn AudioListener transitions.
        /// </summary>
        public static void RegisterProximity3DLoop(AudioSource src, float maxDist, float startOffsetSec = 0f, float wakeMargin = 3.0f)
        {
            if (src == null) return;
            src.loop = true;
            src.playOnAwake = false;
            if (src.isPlaying)
                src.Stop();

            float wakeR = Mathf.Max(1.0f, maxDist) + Mathf.Max(0.5f, wakeMargin);
            float sleepR = wakeR + 3.0f;
            int id = src.GetInstanceID();

            var entry = new Proximity3DLoop
            {
                Source = src,
                InstanceId = id,
                WakeRadiusSq = wakeR * wakeR,
                SleepRadiusSq = sleepR * sleepR,
                StartOffsetSec = startOffsetSec,
                AppliedOffset = false
            };

            for (int i = 0; i < _proximity3DLoops.Count; i++)
            {
                if (_proximity3DLoops[i].InstanceId == id)
                {
                    _proximity3DLoops[i] = entry;
                    return;
                }
            }
            _proximity3DLoops.Add(entry);
        }

        private static void TickProximity3DLoops()
        {
            var playerTf = ExpansionSceneCache.GetPlayerTransform();
            bool playerReady = playerTf != null && playerTf.gameObject.activeInHierarchy;
            Vector3 playerPos = playerReady ? playerTf.position : Vector3.zero;

            for (int i = _proximity3DLoops.Count - 1; i >= 0; i--)
            {
                var item = _proximity3DLoops[i];
                var src = item.Source;
                if (src == null)
                {
                    _proximity3DLoops.RemoveAt(i);
                    continue;
                }

                if (!playerReady || !src.enabled || !src.gameObject.activeInHierarchy)
                {
                    if (src.isPlaying) src.Stop();
                    continue;
                }

                float sqrDist = (src.transform.position - playerPos).sqrMagnitude;
                if (!src.isPlaying)
                {
                    if (sqrDist <= item.WakeRadiusSq && src.clip != null)
                    {
                        src.Play();
                        if (!item.AppliedOffset && item.StartOffsetSec > 0.01f && src.clip.length > 0.5f)
                        {
                            src.time = item.StartOffsetSec % src.clip.length;
                            item.AppliedOffset = true;
                            _proximity3DLoops[i] = item;
                        }
                    }
                }
                else if (sqrDist > item.SleepRadiusSq)
                {
                    src.Stop();
                }
            }
        }

#if DEBUG
        /// <summary>
        /// Safe diagnostic readout for AudioSource rolloff state (never calls deprecated AudioSource getters
        /// or GetCustomCurve, which fails IL2CPP BindingsMarshaller in Unity 6).
        /// </summary>
        public static string DebugInspectRolloff(string scenePath)
        {
            if (string.IsNullOrEmpty(scenePath)) return "empty-path";
            var go = GameObject.Find(scenePath);
            if (go == null) return $"not-found:{scenePath}";
            var src = go.GetComponent<AudioSource>();
            if (src == null) return $"no-audiosource:{scenePath}";

            string clipName = src.clip != null ? src.clip.name : "null";
            float dist = Camera.main != null ? Vector3.Distance(Camera.main.transform.position, src.transform.position) : -1f;
            return $"path='{scenePath}' clip='{clipName}' playing={src.isPlaying} vol={src.volume:F3} time={src.time:F2}s " +
                   $"spatial={src.spatialBlend:F2} rolloff={src.rolloffMode} min={src.minDistance:F2} max={src.maxDistance:F2} dist={dist:F1}m";
        }
#endif

        // =====================================================================
        // Pooled 2D / 3D / Reverb One-Shot Playback (Zero GC Allocations)
        // =====================================================================

        public static void PlayOneShot2D(
            string clipName,
            float volume = 0.7f,
            float pitch = 1.0f,
            MixerBus bus = MixerBus.Gameplay,
            [CallerFilePath] string callerFile = "",
            [CallerMemberName] string callerMember = "")
        {
            var clip = GetClip(clipName);
            if (clip == null) return;
            PlayClip2D(clip, volume, pitch, bus, callerFile, callerMember);
        }

        public static void PlayClip2D(
            AudioClip clip,
            float volume = 0.7f,
            float pitch = 1.0f,
            MixerBus bus = MixerBus.Gameplay,
            [CallerFilePath] string callerFile = "",
            [CallerMemberName] string callerMember = "")
        {
            if (clip == null) return;
            EnsureRuntimeSources();
            if (_pool2DSources == null || _pool2DSources.Length == 0) return;

            float clampedPitch = Mathf.Clamp(pitch, 0.2f, 2.5f);
            float now = Time.unscaledTime;

            // Pick an idle 2D voice so mutating pitch or mixer bus NEVER bends an already-playing clip!
            int slot = -1;
            int samePitchFallback = -1;
            int earliestSlot = 0;
            float earliestEnd = float.MaxValue;

            for (int i = 0; i < _pool2DSources.Length; i++)
            {
                var candidate = _pool2DSources[i];
                if (candidate == null) continue;
                float endAt = _pool2DEndTime[i];
                if (endAt <= now)
                {
                    slot = i;
                    break;
                }
                if (samePitchFallback < 0 && _pool2DBus[i] == bus && Mathf.Abs(candidate.pitch - clampedPitch) < 0.005f)
                    samePitchFallback = i;
                if (endAt < earliestEnd)
                {
                    earliestEnd = endAt;
                    earliestSlot = i;
                }
            }

            if (slot < 0)
                slot = samePitchFallback >= 0 ? samePitchFallback : earliestSlot;

            var src = _pool2DSources[slot];
            if (src == null) return;

            BindMixerGroupInternal(src, bus, trackContinuous: false);
            src.pitch = clampedPitch;
            src.PlayOneShot(clip, Mathf.Clamp01(volume));

            float dur = clip.length / clampedPitch;
            float newEnd = now + dur + 0.05f;
            _pool2DEndTime[slot] = (slot == samePitchFallback && _pool2DEndTime[slot] > newEnd)
                ? _pool2DEndTime[slot]
                : newEnd;
            _pool2DBus[slot] = bus;

            RecordOneShot(clip, clampedPitch, bus, "2D", callerFile, callerMember);
        }

        public static void PlayOneShot3D(
            string clipName,
            Vector3 worldPos,
            float volume = 0.7f,
            float pitch = 1.0f,
            float maxDist = 18f,
            MixerBus bus = MixerBus.Gameplay,
            [CallerFilePath] string callerFile = "",
            [CallerMemberName] string callerMember = "")
        {
            var clip = GetClip(clipName);
            if (clip == null) return;
            PlayClip3D(clip, worldPos, volume, pitch, maxDist, bus, callerFile, callerMember);
        }

        public static void PlayClip3D(
            AudioClip clip,
            Vector3 worldPos,
            float volume = 0.7f,
            float pitch = 1.0f,
            float maxDist = 18f,
            MixerBus bus = MixerBus.Gameplay,
            [CallerFilePath] string callerFile = "",
            [CallerMemberName] string callerMember = "")
        {
            if (clip == null) return;
            EnsureRuntimeSources();
            if (_pool3DSources == null || _pool3DSources.Length == 0) return;

            var src = _pool3DSources[_pool3DCursor];
            _pool3DCursor = (_pool3DCursor + 1) % _pool3DSources.Length;
            if (src == null) return;

            src.transform.position = worldPos;
            BindMixerGroupInternal(src, bus, trackContinuous: false);
            float resolvedMax = Mathf.Max(4f, maxDist);
            float resolvedMin = Mathf.Min(2.0f, resolvedMax * 0.25f);
            ApplyZeroTail3DRolloff(src, resolvedMin, resolvedMax);
            float clampedPitch = Mathf.Clamp(pitch, 0.2f, 2.5f);
            src.pitch = clampedPitch;
            src.PlayOneShot(clip, Mathf.Clamp01(volume));
            RecordOneShot(clip, clampedPitch, bus, "3D", callerFile, callerMember);
        }

        /// <summary>
        /// Plays a pitched clip through a dedicated AudioReverbFilter (used for Reddington Bell Tower tolls
        /// and Effigy Chamber's bell-across-still-water purification chime).
        /// </summary>
        public static void PlayReverbOneShot(
            string clipName,
            Vector3 worldPos,
            float volume,
            float pitch,
            AudioReverbPreset preset,
            float spatialBlend = 0.65f,
            float maxDist = 45f,
            MixerBus bus = MixerBus.BackgroundFx,
            [CallerFilePath] string callerFile = "",
            [CallerMemberName] string callerMember = "")
        {
            var clip = GetClip(clipName);
            if (clip == null) return;
            EnsureRuntimeSources();
            if (_bellReverbSource == null) return;

            _bellReverbSource.transform.position = worldPos;
            _bellReverbSource.spatialBlend = Mathf.Clamp01(spatialBlend);
            ApplyZeroTail3DRolloff(_bellReverbSource, 4f, Mathf.Max(8f, maxDist));
            float clampedPitch = Mathf.Clamp(pitch, 0.25f, 2.0f);
            _bellReverbSource.pitch = clampedPitch;
            BindMixerGroupInternal(_bellReverbSource, bus, trackContinuous: false);
            if (_bellReverbFilter != null)
                _bellReverbFilter.reverbPreset = preset;

            _bellReverbSource.PlayOneShot(clip, Mathf.Clamp01(volume));
            RecordOneShot(clip, clampedPitch, bus, "Reverb", callerFile, callerMember);
        }

        // =====================================================================
        // Multi-Layer Base-Game Sample Sequencer (Zero-Alloc Per-Frame Envelopes)
        // =====================================================================

        /// <summary>
        /// Plays a timed, envelope-shaped composite SFX built strictly from genuine base-game AudioClips
        /// (with per-layer start/end times, clip seek offsets, smoothstep fades, and real-time pitch curves).
        /// Automatically fades out and stops long base-game clips so nothing bleeds past the cue window.
        /// </summary>
        public static void PlayLayeredCue(
            string cueName,
            LayeredSfxLayer[] layers,
            MixerBus bus = MixerBus.BackgroundFx,
            [CallerFilePath] string callerFile = "",
            [CallerMemberName] string callerMember = "")
        {
            PlayLayeredCueInternal(cueName, layers, is3D: false, Vector3.zero, 18f, bus, callerFile, callerMember);
        }

        public static void PlayLayeredCue3D(
            string cueName,
            LayeredSfxLayer[] layers,
            Vector3 worldPos,
            float maxDist = 18f,
            MixerBus bus = MixerBus.BackgroundFx,
            [CallerFilePath] string callerFile = "",
            [CallerMemberName] string callerMember = "")
        {
            PlayLayeredCueInternal(cueName, layers, is3D: true, worldPos, maxDist, bus, callerFile, callerMember);
        }

        private static void PlayLayeredCueInternal(
            string cueName,
            LayeredSfxLayer[] layers,
            bool is3D,
            Vector3 worldPos,
            float maxDist,
            MixerBus bus,
            string callerFile,
            string callerMember)
        {
            if (string.IsNullOrEmpty(cueName) || layers == null || layers.Length == 0) return;
            EnsureRuntimeSources();
            if (_poolLayeredSources == null || _poolLayeredSources.Length == 0) return;

            StopLayeredCue(cueName);

            int count = layers.Length;
            var clips = new AudioClip[count];
            var slots = new int[count];
            var started = new bool[count];
            var finished = new bool[count];
            float totalDur = 0f;
            int resolvedCount = 0;

            for (int i = 0; i < count; i++)
            {
                slots[i] = -1;
                clips[i] = GetClip(layers[i].ClipName);
                if (clips[i] != null)
                {
                    resolvedCount++;
                    if (layers[i].EndTime > totalDur) totalDur = layers[i].EndTime;
                }
                else
                {
                    finished[i] = true;
                }
            }

            if (resolvedCount == 0 || totalDur <= 0.01f) return;

            var cue = new ActiveLayeredCue
            {
                CueName = cueName,
                Bus = bus,
                Is3D = is3D,
                WorldPos = worldPos,
                MaxDist = Mathf.Max(4f, maxDist),
                Layers = layers,
                ResolvedClips = clips,
                PoolSlot = slots,
                Started = started,
                Finished = finished,
                Elapsed = 0f,
                TotalDuration = totalDur
            };
            _activeLayeredCues.Add(cue);

            // Start any t=0 layers immediately so attack transients fire on the exact trigger frame
            UpdateLayeredCue(cue, 0f);

#if DEBUG
            float now = Time.unscaledTime;
            _debugRecords.Add(new AudioDebugRecord
            {
                Id = _nextDebugRecordId++,
                Kind = bus == MixerBus.Music ? AudioDebugKind.Music : AudioDebugKind.Sfx,
                Name = cueName,
                Detail = $"Layered{(is3D ? "3D" : "")}({resolvedCount}) · {GetBusShortName(bus)}",
                SourceContext = FormatCaller(callerFile, callerMember),
                StartedAt = now,
                EndedAt = now + totalDur,
                IsLoop = false,
                Key = "LAYERED:" + cueName,
                LastVolume = 1f
            });
            TrimDebugRecordCap();
#endif
        }

        public static void StopLayeredCue(string cueName)
        {
            if (string.IsNullOrEmpty(cueName) || _activeLayeredCues.Count == 0) return;
            for (int i = _activeLayeredCues.Count - 1; i >= 0; i--)
            {
                var cue = _activeLayeredCues[i];
                if (!string.Equals(cue.CueName, cueName, StringComparison.OrdinalIgnoreCase)) continue;
                ReleaseCueSlots(cue);
                _activeLayeredCues.RemoveAt(i);
                EndRecordByKey("LAYERED:" + cue.CueName, Time.unscaledTime);
            }
        }

        private static void ReleaseCueSlots(ActiveLayeredCue cue)
        {
            if (cue == null || cue.PoolSlot == null || _poolLayeredSources == null) return;
            for (int j = 0; j < cue.PoolSlot.Length; j++)
            {
                int slot = cue.PoolSlot[j];
                if (slot >= 0 && slot < _poolLayeredSources.Length)
                {
                    var src = _poolLayeredSources[slot];
                    if (src != null)
                    {
                        src.volume = 0f;
                        src.Stop();
                        src.clip = null;
                    }
                    if (_poolLayeredInUse != null && slot < _poolLayeredInUse.Length)
                        _poolLayeredInUse[slot] = false;
                }
                cue.PoolSlot[j] = -1;
            }
        }

        private static int AcquireLayeredPoolSlot()
        {
            if (_poolLayeredSources == null || _poolLayeredInUse == null) return -1;
            for (int i = 0; i < _poolLayeredSources.Length; i++)
            {
                if (!_poolLayeredInUse[i] && _poolLayeredSources[i] != null)
                {
                    _poolLayeredInUse[i] = true;
                    return i;
                }
            }
            return -1;
        }

        private static float SmoothStep01(float x)
        {
            float c = Mathf.Clamp01(x);
            return c * c * (3f - 2f * c);
        }

        private static float EvalRideSpeedCurve(float t)
        {
            if (t < 0.55f) return SmoothStep01(t / 0.55f);
            if (t > 2.25f) return 1f - SmoothStep01((t - 2.25f) / 0.85f);
            return 1f;
        }

        private static void TickLayeredCues(float dt)
        {
            for (int i = _activeLayeredCues.Count - 1; i >= 0; i--)
            {
                var cue = _activeLayeredCues[i];
                cue.Elapsed += dt;
                bool anyRemaining = UpdateLayeredCue(cue, cue.Elapsed);
                if (!anyRemaining || cue.Elapsed >= cue.TotalDuration + 0.05f)
                {
                    ReleaseCueSlots(cue);
                    _activeLayeredCues.RemoveAt(i);
                }
            }
        }

        private static bool UpdateLayeredCue(ActiveLayeredCue cue, float t)
        {
            if (_poolLayeredSources == null) return false;
            bool anyRemaining = false;

            for (int j = 0; j < cue.Layers.Length; j++)
            {
                if (cue.Finished[j]) continue;
                var layer = cue.Layers[j];

                if (t < layer.StartTime)
                {
                    anyRemaining = true;
                    continue;
                }

                if (t >= layer.EndTime)
                {
                    int oldSlot = cue.PoolSlot[j];
                    if (oldSlot >= 0 && oldSlot < _poolLayeredSources.Length)
                    {
                        var oldSrc = _poolLayeredSources[oldSlot];
                        if (oldSrc != null)
                        {
                            oldSrc.volume = 0f;
                            oldSrc.Stop();
                            oldSrc.clip = null;
                        }
                        if (_poolLayeredInUse != null && oldSlot < _poolLayeredInUse.Length)
                            _poolLayeredInUse[oldSlot] = false;
                        cue.PoolSlot[j] = -1;
                    }
                    cue.Finished[j] = true;
                    continue;
                }

                anyRemaining = true;
                float lt = t - layer.StartTime;
                float envIn = layer.FadeIn > 0.001f ? SmoothStep01(lt / layer.FadeIn) : 1f;
                float timeLeft = layer.EndTime - t;
                float envOut = layer.FadeOut > 0.001f ? SmoothStep01(timeLeft / layer.FadeOut) : 1f;
                float vol = Mathf.Clamp01(layer.PeakVolume * envIn * envOut);

                float pitchU;
                if (layer.UseRideSpeedPitch)
                {
                    pitchU = EvalRideSpeedCurve(t);
                }
                else
                {
                    float pDur = layer.PitchCurveDuration > 0.001f
                        ? layer.PitchCurveDuration
                        : Mathf.Max(0.01f, layer.EndTime - layer.StartTime);
                    pitchU = Mathf.Clamp01(t / pDur);
                }
                float pitch = Mathf.Clamp(Mathf.Lerp(layer.PitchStart, layer.PitchEnd, pitchU), 0.25f, 2.2f);

                if (!cue.Started[j])
                {
                    cue.Started[j] = true;
                    int slot = AcquireLayeredPoolSlot();
                    if (slot < 0)
                    {
                        cue.Finished[j] = true;
                        continue;
                    }
                    cue.PoolSlot[j] = slot;
                    var src = _poolLayeredSources[slot];
                    var clip = cue.ResolvedClips[j];
                    BindMixerGroupInternal(src, cue.Bus, trackContinuous: false);
                    if (cue.Is3D)
                    {
                        src.transform.position = cue.WorldPos;
                        src.spatialBlend = 1.0f;
                        float resolvedMin = Mathf.Min(2.0f, cue.MaxDist * 0.25f);
                        ApplyZeroTail3DRolloff(src, resolvedMin, cue.MaxDist);
                    }
                    else
                    {
                        src.spatialBlend = 0.0f;
                    }
                    src.clip = clip;
                    src.loop = false;
                    src.volume = vol;
                    src.pitch = pitch;
                    float maxSeek = Mathf.Max(0f, clip.length - 0.05f);
                    src.time = Mathf.Clamp(layer.ClipOffset, 0f, maxSeek);
                    src.Play();
                }
                else
                {
                    int slot = cue.PoolSlot[j];
                    if (slot >= 0 && slot < _poolLayeredSources.Length)
                    {
                        var src = _poolLayeredSources[slot];
                        if (src != null)
                        {
                            src.volume = vol;
                            src.pitch = pitch;
                        }
                    }
                }
            }

            return anyRemaining;
        }

        // =====================================================================
        // Cosimo.Music.TrackManager Coordination
        // =====================================================================

        public static TrackManager GetTrackManager()
        {
            try { return TrackManager.Active; }
            catch { return null; }
        }

        public static bool PlayVanillaGroup(
            string groupId,
            float fadeIn = -1f,
            bool oncePerDay = false,
            float targetVolume = -1f,
            [CallerFilePath] string callerFile = "",
            [CallerMemberName] string callerMember = "")
        {
            if (string.IsNullOrWhiteSpace(groupId)) return false;
            if (oncePerDay && _playedOnceToday.Contains(groupId)) return false;

            var tm = GetTrackManager();
            if (tm == null) return false;

            try
            {
                if (oncePerDay) _playedOnceToday.Add(groupId);

                if (targetVolume >= 0f)
                {
                    float ft = fadeIn >= 0f ? fadeIn : 6f;
                    tm.FadeGroupToVolume(groupId, Mathf.Clamp01(targetVolume), ft, true);
                }
                else if (fadeIn >= 0f)
                {
                    tm.PlayGroupFadeTime(groupId, fadeIn);
                }
                else
                {
                    tm.PlayGroup(groupId);
                }
                RecordTrackManagerStart(groupId, detail: "TrackGroup", sourceContext: FormatCaller(callerFile, callerMember));
                return true;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[ExpansionAudioService] PlayVanillaGroup('{groupId}') failed: {ex.Message}");
                return false;
            }
        }

        public static void FadeGroup(
            string groupId,
            float targetVolume,
            float fadeTime,
            bool play = false,
            [CallerFilePath] string callerFile = "",
            [CallerMemberName] string callerMember = "")
        {
            if (string.IsNullOrWhiteSpace(groupId)) return;
            var tm = GetTrackManager();
            if (tm == null) return;
            try
            {
                float clampedVol = Mathf.Clamp01(targetVolume);
                float clampedFade = Mathf.Max(0.05f, fadeTime);
                tm.FadeGroupToVolume(groupId, clampedVol, clampedFade, play);
                if (play && clampedVol > 0.001f)
                    RecordTrackManagerStart(groupId, detail: "TrackGroup", sourceContext: FormatCaller(callerFile, callerMember));
                else if (!play && clampedVol <= 0.001f)
                    RecordTrackManagerEnd(groupId, clampedFade);
            }
            catch { }
        }

        public static void StopGroup(string groupId)
        {
            if (string.IsNullOrWhiteSpace(groupId)) return;
            var tm = GetTrackManager();
            if (tm == null) return;
            try
            {
                tm.StopGroup(groupId);
                RecordTrackManagerEnd(groupId, 0f);
            }
            catch { }
        }

        public static void StopAllMusic(float fadeTime = 2.0f)
        {
            var tm = GetTrackManager();
            if (tm == null) return;
            try
            {
                float clampedFade = Mathf.Max(0.1f, fadeTime);
                tm.StopAllGroups(clampedFade);
                RecordTrackManagerStopAll(clampedFade);
            }
            catch { }
        }

        public static void StartParallelStem(
            string groupId,
            string subTrackId,
            bool autoPlay = true,
            [CallerFilePath] string callerFile = "",
            [CallerMemberName] string callerMember = "")
        {
            if (string.IsNullOrWhiteSpace(groupId) || string.IsNullOrWhiteSpace(subTrackId)) return;
            var tm = GetTrackManager();
            if (tm == null) return;
            try
            {
                tm.StartParallelTrack(groupId, subTrackId, autoPlay);
                RecordTrackManagerStem(groupId, subTrackId, autoPlay, FormatCaller(callerFile, callerMember));
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[ExpansionAudioService] StartParallelStem('{groupId}','{subTrackId}'): {ex.Message}");
            }
        }

        public static void SetEvolvingLevel(
            string groupId,
            int level,
            [CallerFilePath] string callerFile = "",
            [CallerMemberName] string callerMember = "")
        {
            if (string.IsNullOrWhiteSpace(groupId)) return;
            var tm = GetTrackManager();
            if (tm == null) return;
            try
            {
                tm.SetEvolvingLevel(groupId, level);
                RecordTrackManagerLevel(groupId, level, FormatCaller(callerFile, callerMember));
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[ExpansionAudioService] SetEvolvingLevel('{groupId}',{level}): {ex.Message}");
            }
        }

        /// <summary>
        /// Safely reactivates the unused vanilla 3-stage evolving group `/DAY/Music/Track Manager/Under the Blackbridge Open`
        /// (`blackbridgeopenA` -> `blackbridgeopenB` -> `blackbridgeopenC`) for the Interrogation Room.
        /// Uses O(depth) Transform.Find (zero global scans).
        /// </summary>
        public static bool EnsureBlackbridgeOpenRevived()
        {
            if (_revivedBlackbridgeOpenToday) return true;
            var tm = GetTrackManager();
            if (tm == null) return false;

            try
            {
                Transform tmTf = GetTrackManagerTransform(tm);
                if (tmTf == null) return false;

                Transform tgTf = tmTf.Find("Under the Blackbridge Open");
                if (tgTf == null)
                {
                    // Ground-truth level2 path is inactive scene root `/Under the Blackbridge Open`!
                    var roots = SceneManager.GetActiveScene().GetRootGameObjects();
                    for (int i = 0; i < roots.Length; i++)
                    {
                        var r = roots[i];
                        if (r != null && string.Equals(r.name, "Under the Blackbridge Open", StringComparison.OrdinalIgnoreCase))
                        {
                            tgTf = r.transform;
                            tgTf.SetParent(tmTf, false);
                            break;
                        }
                    }
                }
                if (tgTf == null) return false;

                if (!tgTf.gameObject.activeSelf)
                    tgTf.gameObject.SetActive(true);

                var tg = tgTf.GetComponent<TrackGroup_Evolving>();
                if (tg != null)
                {
                    tg.enabled = true;
                    tg.Priority = 115;
                    tg.OverrideType = TrackOverrideType.Over_priority;
                    tg.OverrideRefValue = 110;
                    tg.MaxFadeInTime = 4.0f;
                    tg.IdealFadeOutTime = 12.0f;
                    tg.OncePerDay = true;
                    tg.CurrentLevel = 0;

                    var tracks = tg.Tracks;
                    if (tracks != null)
                    {
                        float[] vols = { 0.24f, 0.24f, 0.28f };
                        for (int i = 0; i < tracks.Count; i++)
                        {
                            var tr = tracks[i];
                            if (tr == null) continue;
                            tr.Volume = i < vols.Length ? vols[i] : 0.24f;
                            tr.CrossFadeTime = 3.5f;
                        }
                    }
                    tg.InstantiateSources();
                }

                tm.RetrieveGroups();
                _revivedBlackbridgeOpenToday = true;
                ExpansionCore.DebugInfo("[ExpansionAudioService] Revived unused vanilla TrackGroup 'Under the Blackbridge Open' (pri=115, 3 stages).");
                return true;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[ExpansionAudioService] EnsureBlackbridgeOpenRevived error: {ex.Message}");
                return false;
            }
        }

        public static void DuckActiveMusic(string reason, float targetVol, float fadeTime = 3.5f)
        {
            if (string.IsNullOrWhiteSpace(reason)) return;
            _duckReasons[reason] = Mathf.Clamp01(targetVol);
            ApplyDuckState(fadeTime);
        }

        public static void RestoreDuckedMusic(string reason, float fadeTime = 3.5f)
        {
            if (string.IsNullOrWhiteSpace(reason)) return;
            if (!_duckReasons.Remove(reason)) return;
            ApplyDuckState(fadeTime);
        }

        private static void ApplyDuckState(float fadeTime)
        {
            var tm = GetTrackManager();
            if (tm == null) return;

            try
            {
                if (_duckReasons.Count == 0)
                {
                    if (_isDucked && !string.IsNullOrEmpty(_duckedGroupId))
                    {
                        tm.FadeGroupToVolume(_duckedGroupId, 1.0f, Mathf.Max(0.2f, fadeTime));
                    }
                    _isDucked = false;
                    _duckedGroupId = null;
                    return;
                }

                float minTarget = 1.0f;
                foreach (var kv in _duckReasons)
                    if (kv.Value < minTarget) minTarget = kv.Value;

                string playing = tm.GetCurrentPlayingGroupID();
                if (string.IsNullOrEmpty(playing)) return;

                _duckedGroupId = playing;
                _isDucked = true;
                tm.FadeGroupToVolume(playing, minTarget, Mathf.Max(0.2f, fadeTime));
            }
            catch { }
        }

        // =====================================================================
        // Pink Mora-Jai Drought: Mute Vanilla Volumetric River Sound!
        // =====================================================================

        public static void SetPinkDroughtRiverMuted(bool muted)
        {
            try
            {
                if (_vanillaRiverSource == null || _vanillaWaterfallSource == null)
                {
                    var dayGo = GameObject.Find("/DAY/Ambience/3D Sounds");
                    if (dayGo != null)
                    {
                        var rTf = dayGo.transform.Find("Sound Mesh - River/Volumetric River Sound");
                        if (rTf != null) _vanillaRiverSource = rTf.GetComponent<AudioSource>();
                        var wTf = dayGo.transform.Find("Sound Mesh - Waterfall (2)/Volumetric Waterfall");
                        if (wTf != null)
                        {
                            _vanillaWaterfallSource = wTf.GetComponent<AudioSource>();
                            if (_vanillaWaterfallSource != null && _vanillaWaterfallBaseVol < 0f)
                                _vanillaWaterfallBaseVol = _vanillaWaterfallSource.volume;
                        }
                    }
                }

                if (_vanillaRiverSource != null)
                    _vanillaRiverSource.mute = muted;

                if (_vanillaWaterfallSource != null)
                {
                    if (muted)
                        _vanillaWaterfallSource.volume = Mathf.Max(0f, (_vanillaWaterfallBaseVol > 0f ? _vanillaWaterfallBaseVol : 0.25f) * 0.25f);
                    else if (_vanillaWaterfallBaseVol >= 0f)
                        _vanillaWaterfallSource.volume = _vanillaWaterfallBaseVol;
                }

                _riverMutedForDrought = muted;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[ExpansionAudioService] SetPinkDroughtRiverMuted({muted}) error: {ex.Message}");
            }
        }

        private static void RestoreRiverAudioIfNeeded()
        {
            if (_riverMutedForDrought)
                SetPinkDroughtRiverMuted(false);
        }

        // =====================================================================
        // Declarative RoomPackage.Audio Handler (Event-Driven, Zero Polling!)
        // =====================================================================

        private static void HandleDraftedRoomChanged(string rawRoomName)
        {
            try
            {
                EndActiveRoomAmbienceRecords();

                // Restore any prior room-level music ducking when leaving that room
                if (!string.IsNullOrEmpty(_activeDeclarativeDuckRoom) &&
                    !string.Equals(_activeDeclarativeDuckRoom, rawRoomName, StringComparison.OrdinalIgnoreCase))
                {
                    RestoreDuckedMusic("RoomSpec:" + _activeDeclarativeDuckRoom, 3.5f);
                    _activeDeclarativeDuckRoom = null;
                }

                if (string.IsNullOrWhiteSpace(rawRoomName)) return;

                string key = rawRoomName.Trim().ToUpperInvariant();
                var customRoom = RoomLogicApi.GetRoomByEngine(key);
                if (customRoom?.Package?.Audio == null)
                    return;

                var spec = customRoom.Package.Audio;

                // Track declarative custom-room ambience & spatial loops in the debug audio monitor
                string roomJsonSource = rawRoomName + "/room.json · AudioSpec";
                if (!string.IsNullOrWhiteSpace(spec.AmbienceClip))
                    RecordRoomAmbienceStart(key, spec.AmbienceClip, "RoomAmb", roomJsonSource);
                if (spec.SpatialLoops != null)
                {
                    for (int i = 0; i < spec.SpatialLoops.Count; i++)
                    {
                        var sl = spec.SpatialLoops[i];
                        if (sl != null && !string.IsNullOrWhiteSpace(sl.Clip))
                            RecordRoomAmbienceStart(key + ":L" + i, sl.Clip, "RoomLoop", roomJsonSource);
                    }
                }

                // 1. Active music ducking (e.g. Solitary Confinement)
                if (spec.DuckActiveMusicTo >= 0f)
                {
                    _activeDeclarativeDuckRoom = rawRoomName;
                    DuckActiveMusic("RoomSpec:" + rawRoomName, spec.DuckActiveMusicTo, 3.5f);
                }

                // 2. Dedicated MusicTrackGroup trigger
                if (!string.IsNullOrWhiteSpace(spec.MusicTrackGroup))
                {
                    PlayVanillaGroup(spec.MusicTrackGroup, spec.MusicFadeIn, spec.MusicOncePerDay, spec.MusicVolume, rawRoomName + "/room.json", "AudioSpec");
                    return;
                }

                // 3. Dynamic ambient drafting pools (matching vanilla PLAN MANAGEMENT States 130/133/135!)
                if (!string.IsNullOrWhiteSpace(spec.DynamicMusicPool))
                {
                    var tm = GetTrackManager();
                    if (tm != null && !tm.IsAnyGroupPlaying())
                    {
                        float silentSecs = tm.TimeSinceLastTrack;
                        string pool = spec.DynamicMusicPool.Trim().ToLowerInvariant();
                        if (pool == "blueprints" && silentSecs >= 150f)
                        {
                            PlayVanillaGroup("Stories of All Manor Ambience", 6f, oncePerDay: false, targetVolume: -1f, rawRoomName + "/room.json", "DynamicMusicPool");
                        }
                        else if (pool == "exposure" && silentSecs >= 40f)
                        {
                            PlayVanillaGroup("ExposureAS", 10f, oncePerDay: true, targetVolume: -1f, rawRoomName + "/room.json", "DynamicMusicPool");
                        }
                        else if (pool == "doorways" && silentSecs >= 40f)
                        {
                            PlayVanillaGroup("Green Ambience", 8f, oncePerDay: true, targetVolume: -1f, rawRoomName + "/room.json", "DynamicMusicPool");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[ExpansionAudioService] HandleDraftedRoomChanged('{rawRoomName}'): {ex.Message}");
            }
        }

        // =====================================================================
        // Internals & Per-Day Reset
        // =====================================================================

        private static Transform GetTrackManagerTransform(TrackManager tm)
        {
            var gm = GridManager.Instance;
            IntPtr ptr = gm != null ? gm.Pointer : IntPtr.Zero;
            if (ptr != _cachedGridPtr)
            {
                _cachedGridPtr = ptr;
                _cachedTrackManagerTf = null;
            }
            if (_cachedTrackManagerTf != null) return _cachedTrackManagerTf;
            _cachedTrackManagerTf = tm != null ? tm.transform : null;
            return _cachedTrackManagerTf;
        }

        private static void ResetDayState()
        {
            _playedOnceToday.Clear();
            _duckReasons.Clear();
            _duckedGroupId = null;
            _isDucked = false;
            _activeDeclarativeDuckRoom = null;
            _revivedBlackbridgeOpenToday = false;
            _cachedTrackManagerTf = null;
            _vanillaRiverSource = null;
            _vanillaWaterfallSource = null;
            _vanillaWaterfallBaseVol = -1f;
            _riverMutedForDrought = false;
            _proximity3DLoops.Clear();
            _nextProximityPollAt = Time.unscaledTime + 0.35f;
#if DEBUG
            _debugRecords.Clear();
            _trackedContinuousSources.Clear();
            _nextDebugPollAt = Time.unscaledTime + 0.23f;
#endif

            if (_audioRigRoot != null)
            {
                Object.Destroy(_audioRigRoot);
                _audioRigRoot = null;
            }
            _pool2DSources = null;
            _pool2DEndTime = null;
            _pool2DBus = null;
            _pool3DSources = null;
            _poolLayeredSources = null;
            _poolLayeredInUse = null;
            _activeLayeredCues.Clear();
            _bellReverbSource = null;
            _bellReverbFilter = null;
        }

        private static void EnsureRuntimeSources()
        {
            if (_audioRigRoot != null) return;
            EnsureCachesLoaded();

            _audioRigRoot = new GameObject("CotR_ExpansionAudioRig");

            _pool2DSources = new AudioSource[Pool2DSize];
            _pool2DEndTime = new float[Pool2DSize];
            _pool2DBus = new MixerBus[Pool2DSize];
            for (int i = 0; i < Pool2DSize; i++)
            {
                var go = new GameObject($"CotR_2DPool_{i}");
                go.transform.SetParent(_audioRigRoot.transform, false);
                var src = go.AddComponent<AudioSource>();
                src.playOnAwake = false;
                src.loop = false;
                src.spatialBlend = 0f;
                BindMixerGroupInternal(src, MixerBus.Gameplay, trackContinuous: false);
                _pool2DSources[i] = src;
                _pool2DEndTime[i] = 0f;
                _pool2DBus[i] = MixerBus.Gameplay;
            }

            _pool3DSources = new AudioSource[6];
            for (int i = 0; i < _pool3DSources.Length; i++)
            {
                var go = new GameObject($"CotR_3DPool_{i}");
                go.transform.SetParent(_audioRigRoot.transform, false);
                var src = go.AddComponent<AudioSource>();
                src.playOnAwake = false;
                src.loop = false;
                src.spatialBlend = 1.0f;
                ApplyZeroTail3DRolloff(src, 1.5f, 18f);
                BindMixerGroupInternal(src, MixerBus.Gameplay, trackContinuous: false);
                _pool3DSources[i] = src;
            }

            _poolLayeredSources = new AudioSource[12];
            _poolLayeredInUse = new bool[12];
            for (int i = 0; i < _poolLayeredSources.Length; i++)
            {
                var go = new GameObject($"CotR_LayeredPool_{i}");
                go.transform.SetParent(_audioRigRoot.transform, false);
                var src = go.AddComponent<AudioSource>();
                src.playOnAwake = false;
                src.loop = false;
                src.spatialBlend = 0f;
                BindMixerGroupInternal(src, MixerBus.BackgroundFx, trackContinuous: false);
                _poolLayeredSources[i] = src;
            }

            var bellGo = new GameObject("CotR_ReverbBell");
            bellGo.transform.SetParent(_audioRigRoot.transform, false);
            _bellReverbSource = bellGo.AddComponent<AudioSource>();
            _bellReverbSource.playOnAwake = false;
            _bellReverbSource.loop = false;
            _bellReverbSource.spatialBlend = 0.65f;
            ApplyZeroTail3DRolloff(_bellReverbSource, 4f, 45f);
            BindMixerGroupInternal(_bellReverbSource, MixerBus.BackgroundFx, trackContinuous: false);
            _bellReverbFilter = bellGo.AddComponent<AudioReverbFilter>();
            _bellReverbFilter.reverbPreset = AudioReverbPreset.Concerthall;
        }

        // =====================================================================
        // Expansion Audio Debug Monitor Tracking
        // =====================================================================

        [Conditional("DEBUG")]
        public static void RecordOneShot(
            AudioClip clip,
            float pitch = 1.0f,
            MixerBus bus = MixerBus.Gameplay,
            string tag = "2D",
            [CallerFilePath] string callerFile = "",
            [CallerMemberName] string callerMember = "")
        {
#if DEBUG
            if (clip == null) return;
            float now = Time.unscaledTime;
            float safePitch = Mathf.Max(0.1f, Mathf.Abs(pitch));
            float duration = Mathf.Max(0.05f, clip.length / safePitch);
            string clipName = string.IsNullOrEmpty(clip.name) ? "<unnamed clip>" : clip.name;
            string detail = string.IsNullOrEmpty(tag)
                ? GetBusShortName(bus)
                : tag + " · " + GetBusShortName(bus);

            _debugRecords.Add(new AudioDebugRecord
            {
                Id = _nextDebugRecordId++,
                Kind = bus == MixerBus.Music ? AudioDebugKind.Music : AudioDebugKind.Sfx,
                Name = clipName,
                Detail = detail,
                SourceContext = FormatCaller(callerFile, callerMember),
                StartedAt = now,
                EndedAt = now + duration,
                IsLoop = false,
                LastVolume = 1f
            });
            TrimDebugRecordCap();
#endif
        }

        private static string FormatCaller(string callerFile, string callerMember)
        {
#if DEBUG
            string file = string.IsNullOrWhiteSpace(callerFile) ? "" : Path.GetFileName(callerFile);
            string member = string.IsNullOrWhiteSpace(callerMember) ? "" : callerMember;
            if (file.Length > 0 && member.Length > 0) return file + " · " + member;
            if (file.Length > 0) return file;
            if (member.Length > 0) return member;
#endif
            return "";
        }

#if DEBUG
        public static float ComputeDebugRecordAlpha(AudioDebugRecord rec, float now)
        {
            if (rec == null) return 0f;
            if (rec.EndedAt < 0f || now < rec.EndedAt) return 1f;
            float sinceEnd = now - rec.EndedAt;
            if (sinceEnd < DebugRecordLingerSeconds) return 1f;
            float fadeElapsed = sinceEnd - DebugRecordLingerSeconds;
            if (fadeElapsed >= DebugRecordFadeSeconds) return 0f;
            return Mathf.Clamp01(1f - (fadeElapsed / DebugRecordFadeSeconds));
        }

        private static string GetBusShortName(MixerBus bus)
        {
            int idx = (int)bus;
            return (idx >= 0 && idx < BusShortNames.Length) ? BusShortNames[idx] : "Audio";
        }
#endif

        [Conditional("DEBUG")]
        private static void RegisterTrackedContinuousSource(AudioSource src, MixerBus bus, string sourceContext)
        {
#if DEBUG
            if (src == null) return;
            int id = src.GetInstanceID();
            for (int i = 0; i < _trackedContinuousSources.Count; i++)
            {
                if (_trackedContinuousSources[i].InstanceId == id)
                {
                    var item = _trackedContinuousSources[i];
                    item.Source = src;
                    item.Bus = bus;
                    if (!string.IsNullOrEmpty(sourceContext))
                        item.SourceContext = sourceContext;
                    _trackedContinuousSources[i] = item;
                    return;
                }
            }
            _trackedContinuousSources.Add(new TrackedContinuousSource
            {
                Source = src,
                Bus = bus,
                InstanceId = id,
                LastClipName = null,
                SourceContext = sourceContext
            });
#endif
        }

#if DEBUG
        private static AudioDebugRecord FindRecordByKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            for (int i = _debugRecords.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_debugRecords[i].Key, key, StringComparison.OrdinalIgnoreCase))
                    return _debugRecords[i];
            }
            return null;
        }
#endif

        [Conditional("DEBUG")]
        private static void RecordTrackManagerStart(string groupId, string detail, string sourceContext)
        {
#if DEBUG
            if (string.IsNullOrWhiteSpace(groupId)) return;
            float now = Time.unscaledTime;
            string key = "TM:" + groupId;
            var existing = FindRecordByKey(key);
            if (existing != null)
            {
                existing.StartedAt = now;
                existing.EndedAt = -1f;
                if (!string.IsNullOrEmpty(detail)) existing.Detail = detail;
                if (!string.IsNullOrEmpty(sourceContext)) existing.SourceContext = sourceContext;
                return;
            }
            _debugRecords.Add(new AudioDebugRecord
            {
                Id = _nextDebugRecordId++,
                Kind = AudioDebugKind.Music,
                Name = groupId,
                Detail = string.IsNullOrEmpty(detail) ? "TrackGroup" : detail,
                SourceContext = sourceContext,
                StartedAt = now,
                EndedAt = -1f,
                IsLoop = true,
                Key = key,
                TrackManagerGroupId = groupId,
                LastVolume = 1f
            });
            TrimDebugRecordCap();
#endif
        }

        [Conditional("DEBUG")]
        private static void RecordTrackManagerStem(string groupId, string subTrackId, bool autoPlay, string sourceContext)
        {
#if DEBUG
            if (string.IsNullOrWhiteSpace(groupId) || string.IsNullOrWhiteSpace(subTrackId)) return;
            string key = "TM:" + groupId;
            var existing = FindRecordByKey(key);
            if (existing != null)
            {
                if (autoPlay) existing.EndedAt = -1f;
                if (string.IsNullOrEmpty(existing.Detail) || existing.Detail == "TrackGroup")
                    existing.Detail = "Stem: " + subTrackId;
                else if (existing.Detail.IndexOf(subTrackId, StringComparison.OrdinalIgnoreCase) < 0)
                    existing.Detail = existing.Detail + " + " + subTrackId;
                if (!string.IsNullOrEmpty(sourceContext)) existing.SourceContext = sourceContext;
                return;
            }
            RecordTrackManagerStart(groupId, "Stem: " + subTrackId, sourceContext);
#endif
        }

        [Conditional("DEBUG")]
        private static void RecordTrackManagerLevel(string groupId, int level, string sourceContext)
        {
#if DEBUG
            if (string.IsNullOrWhiteSpace(groupId)) return;
            string key = "TM:" + groupId;
            var existing = FindRecordByKey(key);
            if (existing != null)
            {
                existing.Detail = "Evolving Lvl " + level;
                if (!string.IsNullOrEmpty(sourceContext)) existing.SourceContext = sourceContext;
                return;
            }
            RecordTrackManagerStart(groupId, "Evolving Lvl " + level, sourceContext);
#endif
        }

        [Conditional("DEBUG")]
        private static void RecordTrackManagerEnd(string groupId, float delaySeconds)
        {
#if DEBUG
            if (string.IsNullOrWhiteSpace(groupId)) return;
            float endAt = Time.unscaledTime + Mathf.Max(0f, delaySeconds);
            string key = "TM:" + groupId;
            var existing = FindRecordByKey(key);
            if (existing != null && (existing.EndedAt < 0f || endAt < existing.EndedAt))
                existing.EndedAt = endAt;
#endif
        }

        [Conditional("DEBUG")]
        private static void RecordTrackManagerStopAll(float fadeSeconds)
        {
#if DEBUG
            float endAt = Time.unscaledTime + Mathf.Max(0f, fadeSeconds);
            for (int i = 0; i < _debugRecords.Count; i++)
            {
                var r = _debugRecords[i];
                if (!string.IsNullOrEmpty(r.TrackManagerGroupId) && (r.EndedAt < 0f || endAt < r.EndedAt))
                    r.EndedAt = endAt;
            }
#endif
        }

        [Conditional("DEBUG")]
        private static void RecordRoomAmbienceStart(string roomKey, string clipName, string detail, string sourceContext)
        {
#if DEBUG
            float now = Time.unscaledTime;
            string key = "ROOMAMB:" + roomKey + ":" + clipName;
            var existing = FindRecordByKey(key);
            if (existing != null)
            {
                existing.StartedAt = now;
                existing.EndedAt = -1f;
                existing.Detail = detail;
                existing.SourceContext = sourceContext;
                return;
            }
            _debugRecords.Add(new AudioDebugRecord
            {
                Id = _nextDebugRecordId++,
                Kind = AudioDebugKind.Sfx,
                Name = clipName,
                Detail = detail,
                SourceContext = sourceContext,
                StartedAt = now,
                EndedAt = -1f,
                IsLoop = true,
                Key = key,
                LastVolume = 1f
            });
            TrimDebugRecordCap();
#endif
        }

        [Conditional("DEBUG")]
        private static void EndActiveRoomAmbienceRecords()
        {
#if DEBUG
            float now = Time.unscaledTime;
            for (int i = 0; i < _debugRecords.Count; i++)
            {
                var r = _debugRecords[i];
                if (r.EndedAt < 0f && r.Key != null && r.Key.StartsWith("ROOMAMB:", StringComparison.Ordinal))
                    r.EndedAt = now;
            }
#endif
        }

        [Conditional("DEBUG")]
        private static void EndRecordByKey(string key, float now)
        {
#if DEBUG
            var rec = FindRecordByKey(key);
            if (rec != null && rec.EndedAt < 0f)
                rec.EndedAt = now;
#endif
        }

#if DEBUG
        private static void TickDebugAudioTracking(float now)
        {
            var playerTf = ExpansionSceneCache.GetPlayerTransform();
            bool hasListener = playerTf != null;
            Vector3 listenerPos = hasListener ? playerTf.position : Vector3.zero;

            // 1. Poll registered continuous/looping expansion AudioSources
            for (int i = _trackedContinuousSources.Count - 1; i >= 0; i--)
            {
                var item = _trackedContinuousSources[i];
                var src = item.Source;
                if (src == null)
                {
                    EndRecordsForSourceId(item.InstanceId, now);
                    _trackedContinuousSources.RemoveAt(i);
                    continue;
                }

                AudioClip curClip = src.clip;
                bool playing = src.enabled &&
                               src.gameObject.activeInHierarchy &&
                               src.isPlaying &&
                               curClip != null &&
                               !src.mute &&
                               src.volume > 0.005f;

                if (playing && hasListener && src.spatialBlend > 0.5f)
                {
                    float maxD = Mathf.Max(1f, src.maxDistance);
                    if ((src.transform.position - listenerPos).sqrMagnitude > maxD * maxD)
                        playing = false;
                }

                if (playing)
                {
                    string clipName;
                    if (curClip == item.LastClip && !string.IsNullOrEmpty(item.LastClipName))
                    {
                        clipName = item.LastClipName;
                    }
                    else
                    {
                        clipName = curClip.name;
                        if (string.IsNullOrEmpty(clipName)) clipName = src.gameObject.name;
                        if (!string.IsNullOrEmpty(item.LastClipName) &&
                            !string.Equals(item.LastClipName, clipName, StringComparison.OrdinalIgnoreCase))
                        {
                            EndRecordByKey("SRC:" + item.InstanceId + ":" + item.LastClipName, now);
                        }
                        item.LastClip = curClip;
                        item.LastClipName = clipName;
                        _trackedContinuousSources[i] = item;
                    }

                    string key = "SRC:" + item.InstanceId + ":" + clipName;
                    var rec = FindRecordByKey(key);
                    if (rec != null)
                    {
                        rec.EndedAt = -1f;
                        rec.LastVolume = src.volume;
                    }
                    else
                    {
                        string modeTag = src.loop
                            ? (src.spatialBlend > 0.5f ? "3D Loop" : "2D Loop")
                            : (src.spatialBlend > 0.5f ? "3D" : "2D");
                        _debugRecords.Add(new AudioDebugRecord
                        {
                            Id = _nextDebugRecordId++,
                            Kind = item.Bus == MixerBus.Music ? AudioDebugKind.Music : AudioDebugKind.Sfx,
                            Name = clipName,
                            Detail = modeTag + " · " + GetBusShortName(item.Bus),
                            SourceContext = item.SourceContext,
                            StartedAt = now,
                            EndedAt = -1f,
                            IsLoop = src.loop,
                            Key = key,
                            TrackedSource = src,
                            LastVolume = src.volume
                        });
                        TrimDebugRecordCap();
                    }
                }
                else if (!string.IsNullOrEmpty(item.LastClipName))
                {
                    EndRecordByKey("SRC:" + item.InstanceId + ":" + item.LastClipName, now);
                }
            }

            // 2. Poll active Cosimo.Music TrackManager groups (only if any are tracked active)
            bool hasActiveTm = false;
            for (int i = 0; i < _debugRecords.Count; i++)
            {
                var r = _debugRecords[i];
                if (!string.IsNullOrEmpty(r.TrackManagerGroupId) && r.EndedAt < 0f)
                {
                    hasActiveTm = true;
                    break;
                }
            }
            if (hasActiveTm)
            {
                var tm = GetTrackManager();
                bool anyPlaying = false;
                string curGroup = "";
                try
                {
                    if (tm != null)
                    {
                        anyPlaying = tm.IsAnyGroupPlaying();
                        if (anyPlaying) curGroup = tm.GetCurrentPlayingGroupID() ?? "";
                    }
                }
                catch { }

                for (int i = 0; i < _debugRecords.Count; i++)
                {
                    var r = _debugRecords[i];
                    if (string.IsNullOrEmpty(r.TrackManagerGroupId) || r.EndedAt >= 0f) continue;
                    // Allow a 1.5s grace window after PlayGroupFadeTime/FadeGroupToVolume before polling end
                    if (now - r.StartedAt < 1.5f) continue;
                    if (!anyPlaying || !string.Equals(curGroup, r.TrackManagerGroupId, StringComparison.OrdinalIgnoreCase))
                        r.EndedAt = now;
                }
            }

            // 3. Prune fully faded records (EndedAt + 3.0s linger + 1.0s fade)
            float totalPostEnd = DebugRecordLingerSeconds + DebugRecordFadeSeconds;
            for (int i = _debugRecords.Count - 1; i >= 0; i--)
            {
                var r = _debugRecords[i];
                if (r.EndedAt >= 0f && now >= r.EndedAt + totalPostEnd)
                    _debugRecords.RemoveAt(i);
            }
        }

        private static void EndRecordsForSourceId(int instanceId, float now)
        {
            string prefix = "SRC:" + instanceId + ":";
            for (int i = 0; i < _debugRecords.Count; i++)
            {
                var r = _debugRecords[i];
                if (r.EndedAt < 0f && r.Key != null && r.Key.StartsWith(prefix, StringComparison.Ordinal))
                    r.EndedAt = now;
            }
        }

        private static void TrimDebugRecordCap()
        {
            const int maxRecords = 48;
            while (_debugRecords.Count > maxRecords)
                _debugRecords.RemoveAt(0);
        }

        // =====================================================================
        // Live Verification Diagnostic (callable via debug tooling execute_csharp)
        // =====================================================================

        public static string DebugAudioDiagnostic()
        {
            EnsureCachesLoaded();
            int busOk = 0;
            for (int i = 0; i < _busGroups.Length; i++)
                if (_busGroups[i] != null) busOk++;

            string[] probeClips =
            {
                "blackbridgeopenA", "blackbridgeopenB", "blackbridgeopenC",
                "In the Dim_LOOP", "In the Dim_Percussion-LOOP", "Cave Wind", "Water Creek",
                "Antechamber Door 1", "Antechamber Door 2", "stone grind II", "stone slide I",
                "Foundation Elevator UpDown", "UnderGear 1", "UnderGear 2", "Dinner Bell",
                "ice hammer destruction", "Realm_Dais_Solve_2", "Piggy Crash III",
                "Rock Footstep Reverb 1", "put_down_stone_I", "Altar Rising",
                "Tickling Clock B", "Winding_Dial_3", "Pickup&Clicks41 - GoodNight",
                "Organic Paper Book Open 01 C", "Menu Open - Organic Paper Book Open 01 A",
                "Pickup&Clicks08 - Big Click", "Paper (MAP) Unroll 1", "Pickup&Clicks51 - ButtonPress",
                "cash_register_cha_ching", "Wing Flutter", "Basement Puller A",
                "self_torch_ignite", "Welder and Crank Ending", "drip loop I", "drip loop II",
                "Glassy 1", "Front_Drive_Medium_Wind_Loop", "Freezer_melt_loop_II",
                "draftyV", "Wall Clock B MONO", "Fireplace MONO", "Car Door", "Big Space Birds",
                "west_path_ext_light_wind", "west_path_ozark_take_3_loop_A", "Wind EXT 1",
                "ext_blustery_precipice_loop", "Wall Brick Longer II", "Dig_Dogger_I",
                "Orchard_Gate_Open", "torch loop", "Gas Hiss", "Water 1", "Water 2",
                "Pool Complete", "Watering Can", "Boiler_Belt_Panels_1_Loop", "Pump Valve 1",
                "Sigil_Rotary_Handle_1", "Metal Door Close", "Wheel_Turn_Wood_2",
                "Hydraulic Press Puller", "Sigil_Winding_Dial_5", "Locker Open A",
                "Paper (MAP) UP 1", "Cabinet Open", "Page Up 2", "Gem Up", "Special Event A",
                "Stone 1", "Gravel 1", "chain pulley loop", "Windy Shaft", "West Gate Closed",
                "Puller Handle A", "broken_lever_I", "Stone_Open_Room_8_I",
                "Trading_Post_Dynamite_2", "sprinkler ambience"
            };
            var missing = new List<string>();
            for (int i = 0; i < probeClips.Length; i++)
                if (GetClip(probeClips[i]) == null) missing.Add(probeClips[i]);

            bool revived = EnsureBlackbridgeOpenRevived();
            string bbPlaying = "none";
            if (revived)
            {
                PlayVanillaGroup("Under the Blackbridge Open", 0.5f, false, -1f);
                SetEvolvingLevel("Under the Blackbridge Open", 1);
                var tm = GetTrackManager();
                bbPlaying = tm != null ? (tm.GetCurrentPlayingGroupID() ?? "null") : "no_tm";
                StopGroup("Under the Blackbridge Open");
            }

            SetPinkDroughtRiverMuted(true);
            bool muteOn = _vanillaRiverSource != null && _vanillaRiverSource.mute;
            SetPinkDroughtRiverMuted(false);
            bool muteOff = _vanillaRiverSource != null && !_vanillaRiverSource.mute;

            string[] roomEngines =
            {
                "INTERROGATION ROOM", "OASIS",
                "ORINDIAN VESTIBULE", "TORCH GALLERY", "THE CELLS", "THE OUBLIETTE",
                "SOLITARY CONFINEMENT", "ROYAL CRYPT", "KING'S CHAMBER", "EFFIGY CHAMBER"
            };
            int roomsChecked = 0, roomsWithAmb = 0, roomsWithRev = 0, totalSpatialLoops = 0;
            for (int i = 0; i < roomEngines.Length; i++)
            {
                var cr = RoomLogicApi.GetRoomByEngine(roomEngines[i]);
                if (cr == null || cr.Template == null) continue;
                roomsChecked++;
                var aTf = cr.Template.transform.Find("_AUDIO");
                var aSrc = aTf != null ? aTf.GetComponent<AudioSource>() : null;
                if (aSrc != null && aSrc.clip != null) roomsWithAmb++;
                if (cr.Template.GetComponentInChildren<AudioReverbZone>(true) != null) roomsWithRev++;
                var allSrcs = cr.Template.GetComponentsInChildren<AudioSource>(true);
                for (int s = 0; s < allSrcs.Length; s++)
                    if (allSrcs[s] != aSrc) totalSpatialLoops++;
            }

            return $"Clips={_clipCache.Count} Buses={busOk}/7 Probe={probeClips.Length - missing.Count}/{probeClips.Length} Missing=[{string.Join(",", missing)}] " +
                   $"BlackbridgeRevived={revived}(playing='{bbPlaying}') RiverMute=(on:{muteOn},off:{muteOff}) " +
                   $"CustomRooms={roomsChecked}(amb:{roomsWithAmb},rev:{roomsWithRev},loops:{totalSpatialLoops})";
        }
#endif
    }
}
