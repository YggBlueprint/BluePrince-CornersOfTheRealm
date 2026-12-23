using System;
using System.Collections.Generic;
using Il2CppCosimo.Music;
using UnityEngine;
using UnityEngine.Audio;
using Object = UnityEngine.Object;

namespace BluePrinceCinematics
{
    /// <summary>
    /// Standalone audio & music bridge for BluePrinceCinematics (no dependency on BluePrinceExpansion).
    /// Handles Cosimo.Music TrackManager ducking/restoration and cached one-shot vanilla SFX routed
    /// through the Master AudioMixer buses.
    /// </summary>
    public static class CinematicsAudioBridge
    {
        private static readonly Dictionary<string, AudioClip> _clipCache =
            new Dictionary<string, AudioClip>(StringComparer.OrdinalIgnoreCase);

        private static readonly Dictionary<string, AudioMixerGroup> _mixerGroupCache =
            new Dictionary<string, AudioMixerGroup>(StringComparer.OrdinalIgnoreCase);

        private static bool _cachesPopulated;
        private static AudioSource _sfxSource;
        private static string _duckedGroupId;

        public static void ResetSceneState()
        {
            _duckedGroupId = null;
            _sfxSource = null;
        }

        public static string DuckCurrentMusic(float fadeOutSeconds = 0.8f)
        {
            try
            {
                var tm = TrackManager.Active;
                if (tm == null) return null;

                string groupId = tm.GetCurrentPlayingGroupID();
                if (!string.IsNullOrEmpty(groupId))
                {
                    _duckedGroupId = groupId;
                    tm.FadeGroupToVolume(groupId, 0f, Mathf.Max(0.05f, fadeOutSeconds));
                    return groupId;
                }
            }
            catch (Exception ex)
            {
                CinematicsMod.LogWarning($"DuckCurrentMusic failed: {ex.Message}");
            }
            return null;
        }

        public static void RestoreDuckedMusic(float fadeInSeconds = 1.2f)
        {
            string groupId = _duckedGroupId;
            _duckedGroupId = null;
            if (string.IsNullOrEmpty(groupId)) return;

            try
            {
                var tm = TrackManager.Active;
                if (tm != null)
                    tm.FadeGroupToVolume(groupId, 1f, Mathf.Max(0.05f, fadeInSeconds));
            }
            catch (Exception ex)
            {
                CinematicsMod.LogWarning($"RestoreDuckedMusic('{groupId}') failed: {ex.Message}");
            }
        }

        public static void PlayMusicGroup(string groupId, float fadeInSeconds = 1.5f)
        {
            if (string.IsNullOrEmpty(groupId)) return;
            try
            {
                var tm = TrackManager.Active;
                if (tm == null) return;
                _duckedGroupId = null;
                if (fadeInSeconds <= 0.01f)
                    tm.PlayGroupImmediate(groupId);
                else
                    tm.PlayGroupFadeTime(groupId, fadeInSeconds);
            }
            catch (Exception ex)
            {
                CinematicsMod.LogWarning($"PlayMusicGroup('{groupId}') failed: {ex.Message}");
            }
        }

        public static void StopAllMusic(float fadeOutSeconds = 1.0f)
        {
            try
            {
                var tm = TrackManager.Active;
                if (tm != null)
                    tm.StopAllGroups(Mathf.Max(0.05f, fadeOutSeconds));
            }
            catch (Exception ex)
            {
                CinematicsMod.LogWarning($"StopAllMusic failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Plays a vanilla AudioClip by exact name (one-shot 2D) routed through the specified Master Mixer bus
        /// (e.g., "Background Fx", "Gameplay", "Player"). Clips & mixer groups are indexed once on first use.
        /// </summary>
        public static bool PlayVanillaSfx(string clipName, float volume = 0.85f, string mixerBusName = "Background Fx")
        {
            if (string.IsNullOrEmpty(clipName)) return false;

            EnsureAudioCaches();
            if (!_clipCache.TryGetValue(clipName, out var clip) || clip == null)
            {
                CinematicsMod.LogWarning($"PlayVanillaSfx: clip '{clipName}' not found in loaded AudioClips.");
                return false;
            }

            EnsureSfxSource();
            if (_sfxSource == null) return false;

            if (!string.IsNullOrEmpty(mixerBusName) &&
                _mixerGroupCache.TryGetValue(mixerBusName, out var grp) && grp != null)
            {
                _sfxSource.outputAudioMixerGroup = grp;
            }

            _sfxSource.PlayOneShot(clip, Mathf.Clamp01(volume));
            return true;
        }

        private static void EnsureSfxSource()
        {
            if (_sfxSource != null) return;
            var go = new GameObject("BPCinematics_SfxHost");
            go.hideFlags = HideFlags.DontUnloadUnusedAsset;
            Object.DontDestroyOnLoad(go);
            _sfxSource = go.AddComponent<AudioSource>();
            _sfxSource.playOnAwake = false;
            _sfxSource.loop = false;
            _sfxSource.spatialBlend = 0f;
        }

        private static void EnsureAudioCaches()
        {
            if (_cachesPopulated) return;
            _cachesPopulated = true;

            try
            {
                var clips = Resources.FindObjectsOfTypeAll<AudioClip>();
                if (clips != null)
                {
                    for (int i = 0; i < clips.Length; i++)
                    {
                        var c = clips[i];
                        if (c == null || string.IsNullOrEmpty(c.name)) continue;
                        if (!_clipCache.ContainsKey(c.name))
                            _clipCache[c.name] = c;
                    }
                }
            }
            catch (Exception ex)
            {
                CinematicsMod.LogWarning($"AudioClip cache scan failed: {ex.Message}");
            }

            try
            {
                var groups = Resources.FindObjectsOfTypeAll<AudioMixerGroup>();
                if (groups != null)
                {
                    for (int i = 0; i < groups.Length; i++)
                    {
                        var g = groups[i];
                        if (g == null || string.IsNullOrEmpty(g.name)) continue;
                        if (!_mixerGroupCache.ContainsKey(g.name))
                            _mixerGroupCache[g.name] = g;
                    }
                }
            }
            catch (Exception ex)
            {
                CinematicsMod.LogWarning($"AudioMixerGroup cache scan failed: {ex.Message}");
            }
        }
    }
}
