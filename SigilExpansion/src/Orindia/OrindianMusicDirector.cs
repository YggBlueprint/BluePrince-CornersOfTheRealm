using System;
using BluePrinceExpansion.World;
using HarmonyLib;
using Il2Cpp;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.Orindia
{
    /// <summary>
    /// Unified acoustic & musical director for B2 — the 78m Orindian Cavern Approach Trail
    /// and the 3x3 Underground Orindian Castle (Priority 94).
    ///
    /// - 78m Cavern Walk (Z = 77 -> 155): Runs synced `In the Dim_LOOP` (base) + `In the Dim_Percussion-LOOP`
    ///   (through a live AudioLowPassFilter) routed to `Master Mixer -> Music`. Percussion mounts naturally in
    ///   both volume (0.00 -> 0.34) and clarity (450 Hz -> 22,000 Hz) as the player walks toward the towering
    ///   obsidian Castle Gate, then strips away over 5s upon crossing into `Orindian Vestibule`.
    /// - Cavern Acoustics: `Cave Wind` ambient bed + 3D `Water Creek` along the subterranean stream
    ///   (automatically muted during Pink Mora-Jai Drought!) + `Cave` AudioReverbZone.
    /// - Interior 3x3 Castle Morphing:
    ///     * Orindian Vestibule / Torch Gallery: `In the Dim` baseline (vol 0.24 / 0.28)
    ///     * Sunken Aqueduct: dips to 0.16 + drought-aware `Water Creek`
    ///     * The Cells: dips to 0.14
    ///     * The Oubliette: dips to 0.10
    ///     * Solitary Confinement: active silence ducking to 0.03!
    ///     * Royal Crypt: crossfades to `Mortua - Catacombs` (pri 145)
    ///     * King's Chamber: crossfades to `Stories of All Manor Sigils` (pri 148)
    ///     * Effigy Chamber: `Stories of All Manor Sanctum` (pri 160) -> `Simon's Theme (Box)` on purification!
    /// </summary>
    public sealed class OrindianMusicDirector : IExpansionModule
    {
        public string Name => "Orindian Castle Music Director";
        public int Priority => 94;

        private const float TrailStartZ = 77.0f;
        private const float TrailGateZ = 154.5f;
        private const float TrailLen = TrailGateZ - TrailStartZ;

        private static OrindianMusicDirector _instance;

        private GameObject _audioRoot;
        private AudioSource _dimBaseSource;
        private AudioSource _dimPercSource;
        private AudioSource _cavernWindSource;
        private AudioSource _cavernStreamSource;
        private AudioReverbZone _cavernReverb;

        private bool _wasInB2;
        private bool _wasInsideCastle;
        private string _lastCastleRoom = "";
        private string _activeOverrideGroup = "";
        private bool _purificationSequenceActive;
        private float _purificationMusicAt;

        // Smooth fade state for base & percussion stems
        private float _curBaseVol;
        private float _curPercVol;
        private float _curWindVol;
        private float _nextSlowCheck;

#if DEBUG
        public static string DebugB2AudioState()
        {
            if (_instance == null) return "no_instance";
            return $"inB2={_instance._wasInB2} insideCastle={_instance._wasInsideCastle} room='{_instance._lastCastleRoom}' baseVol={_instance._curBaseVol:0.00} percVol={_instance._curPercVol:0.00} windVol={_instance._curWindVol:0.00} basePlaying={(_instance._dimBaseSource != null && _instance._dimBaseSource.isPlaying)} percPlaying={(_instance._dimPercSource != null && _instance._dimPercSource.isPlaying)} override='{_instance._activeOverrideGroup}'";
        }
#endif

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
            ExpansionCore.DebugInfo("[OrindianMusicDirector] Initialized.");
        }

        public void OnNewDay(int dayNumber)
        {
            _wasInB2 = false;
            _wasInsideCastle = false;
            _lastCastleRoom = "";
            _activeOverrideGroup = "";
            _purificationSequenceActive = false;
            _purificationMusicAt = 0f;
            _curBaseVol = 0f;
            _curPercVol = 0f;
            _curWindVol = 0f;
            _nextSlowCheck = Time.unscaledTime + 0.37f;

            if (_audioRoot != null)
            {
                Object.Destroy(_audioRoot);
                _audioRoot = null;
            }
            _dimBaseSource = null;
            _dimPercSource = null;
            _cavernWindSource = null;
            _cavernStreamSource = null;
            _cavernReverb = null;
        }

        /// <summary>
        /// Triggered by EffigyRitual when the player strikes the Cursed Effigy with the Moon-Silver Dagger:
        /// cuts all B2 underscore, plays the reverberant bell-across-still-water shatter, and blooms
        /// `Simon's Theme (Box)` (`simons theme_the-end`) after a 1.6s breath as Mary's Epilogue opens.
        /// </summary>
        public static void TriggerEffigyPurificationClimax(Vector3 altarPos)
        {
            _instance?.TriggerEffigyPurificationClimaxInternal(altarPos);
        }

        private void TriggerEffigyPurificationClimaxInternal(Vector3 altarPos)
        {
            _purificationSequenceActive = true;
            _purificationMusicAt = Time.unscaledTime + 1.60f;
            _activeOverrideGroup = "Simon's Theme (Box)";

            // Immediately silence B2 local stems and any active TrackManager group
            if (_dimBaseSource != null) _dimBaseSource.volume = 0f;
            if (_dimPercSource != null) _dimPercSource.volume = 0f;
            _curBaseVol = 0f;
            _curPercVol = 0f;
            ExpansionAudioService.StopAllMusic(1.0f);

            // Mary's Epilogue: "rings once, like a bell heard across still water, and parts along a seam..."
            ExpansionAudioService.PlayReverbOneShot(
                "Dinner Bell",
                altarPos,
                volume: 0.72f,
                pitch: 0.56f,
                preset: AudioReverbPreset.Concerthall,
                spatialBlend: 0.35f,
                maxDist: 35f,
                bus: MixerBus.BackgroundFx);
            ExpansionAudioService.PlayOneShot3D("ice hammer destruction", altarPos, 0.62f, 0.88f, 22f, MixerBus.Gameplay);
            ExpansionAudioService.PlayOneShot2D("Realm_Dais_Solve_2", 0.48f, 0.95f, MixerBus.Gameplay);
        }

        public void OnUpdate()
        {
            if (GridManager.Instance == null) return;

            // Delayed post-shatter bloom into Simon's Theme (Box)
            if (_purificationSequenceActive && _purificationMusicAt > 0f && Time.unscaledTime >= _purificationMusicAt)
            {
                _purificationMusicAt = 0f;
                ExpansionAudioService.PlayVanillaGroup("Simon's Theme (Box)", fadeIn: 4.0f, oncePerDay: false, targetVolume: 0.26f);
            }

            bool inB2 = OrindianCastleGrid.IsPlayerInOrindianCastle;
            if (!inB2)
            {
                if (_wasInB2) HandleExitedB2();
                return;
            }

            if (!_wasInB2)
                HandleEnteredB2();

            var playerTf = ExpansionSceneCache.GetPlayerTransform();
            if (playerTf == null) return;

            float dt = Time.deltaTime;
            float pz = playerTf.position.z;
            bool insideCastle = pz >= TrailGateZ;

            // Detect crossing the Main Castle Gate (Z = 154.5)
            if (insideCastle && !_wasInsideCastle)
            {
                _wasInsideCastle = true;
                Vector3 gatePos = new Vector3(OrindianCastleGrid.Origin.x + OrindianCastleGrid.TileSize, OrindianCastleGrid.Origin.y + 1.8f, TrailGateZ);
                ExpansionAudioService.PlayOneShot3D("Antechamber Door 1", gatePos, 0.65f, 0.90f, 22f, MixerBus.Gameplay);
                ExpansionAudioService.PlayOneShot3D("stone grind II", gatePos, 0.50f, 0.88f, 20f, MixerBus.Gameplay);
            }
            else if (!insideCastle && _wasInsideCastle)
            {
                _wasInsideCastle = false;
                ClearCastleOverrideGroup();
                _lastCastleRoom = "";
            }

            // Compute desired base & percussion stem targets
            float targetBaseVol = 0f;
            float targetPercVol = 0f;
            float targetWindVol = 0f;

            if (!insideCastle)
            {
                // 78-meter Cavern Approach Trail: mounting percussion as player approaches the Castle Gate!
                float t = Mathf.Clamp01((pz - TrailStartZ) / TrailLen);
                targetWindVol = 0.22f * (1f - 0.35f * t);

                if (!_purificationSequenceActive)
                {
                    if (t <= 0.15f)
                    {
                        targetBaseVol = 0.24f;
                        targetPercVol = 0.00f;
                    }
                    else if (t <= 0.55f)
                    {
                        float u = (t - 0.15f) / 0.40f;
                        targetBaseVol = 0.24f;
                        targetPercVol = Mathf.Lerp(0.00f, 0.16f, u);
                    }
                    else
                    {
                        float u = (t - 0.55f) / 0.45f;
                        targetBaseVol = Mathf.Lerp(0.24f, 0.06f, u);
                        targetPercVol = Mathf.Lerp(0.16f, 0.34f, u);
                    }
                }
            }
            else
            {
                // Inside the 3x3 Castle: strip approach percussion cleanly, morph per room!
                targetPercVol = 0.00f;
                targetWindVol = 0.00f;

                string room = OrindianCastleGrid.CurrentOrindianRoomName ?? "";
                if (!string.Equals(room, _lastCastleRoom, StringComparison.OrdinalIgnoreCase))
                {
                    _lastCastleRoom = room;
                    HandleCastleRoomTransition(room);
                }

                if (!_purificationSequenceActive && string.IsNullOrEmpty(_activeOverrideGroup))
                {
                    targetBaseVol = GetCastleBaseVolumeForRoom(room);
                }
                else
                {
                    targetBaseVol = 0.0f;
                }
            }

            // Smoothly interpolate volumes (gentle 3.5-5s ramp feels authentic to Trigg & Gusset)
            float volSpeed = insideCastle ? 0.12f : 0.32f;
            _curBaseVol = Mathf.MoveTowards(_curBaseVol, targetBaseVol, dt * volSpeed);
            _curPercVol = Mathf.MoveTowards(_curPercVol, targetPercVol, dt * (insideCastle ? 0.08f : 0.28f));
            _curWindVol = Mathf.MoveTowards(_curWindVol, targetWindVol, dt * 0.25f);

            if (_dimBaseSource != null) _dimBaseSource.volume = _curBaseVol;
            if (_dimPercSource != null) _dimPercSource.volume = _curPercVol;
            if (_cavernWindSource != null) _cavernWindSource.volume = _curWindVol;

            // Periodic low-cost stream drought check (every 1.0s)
            if (Time.unscaledTime >= _nextSlowCheck)
            {
                _nextSlowCheck = Time.unscaledTime + 1.0f;
                if (_cavernStreamSource != null)
                {
                    bool dry = WeatherAndGroundsController.IsWestRiverEvaporated ||
                               WeatherAndGroundsController.ActiveWeatherColor == MoraJaiColor.Pink;
                    _cavernStreamSource.mute = dry;
                }
            }
        }


        private void HandleEnteredB2()
        {
            _wasInB2 = true;
            _wasInsideCastle = false;
            _lastCastleRoom = "";
            _activeOverrideGroup = "";
            _purificationSequenceActive = false;
            _purificationMusicAt = 0f;

            EnsureB2AudioRig();
            ExpansionAudioService.StopAllMusic(2.0f);

            if (_dimBaseSource != null && !_dimBaseSource.isPlaying)
                _dimBaseSource.Play();
            if (_dimPercSource != null && !_dimPercSource.isPlaying)
                _dimPercSource.Play();
            if (_cavernWindSource != null && !_cavernWindSource.isPlaying)
                _cavernWindSource.Play();
            if (_cavernStreamSource != null && !_cavernStreamSource.isPlaying)
                _cavernStreamSource.Play();
        }

        private void HandleExitedB2()
        {
            _wasInB2 = false;
            _wasInsideCastle = false;
            _lastCastleRoom = "";
            _purificationSequenceActive = false;
            _purificationMusicAt = 0f;
            ClearCastleOverrideGroup();

            if (_dimBaseSource != null) { _dimBaseSource.Stop(); _dimBaseSource.volume = 0f; }
            if (_dimPercSource != null) { _dimPercSource.Stop(); _dimPercSource.volume = 0f; }
            if (_cavernWindSource != null) { _cavernWindSource.Stop(); _cavernWindSource.volume = 0f; }
            if (_cavernStreamSource != null) _cavernStreamSource.Stop();

            _curBaseVol = 0f;
            _curPercVol = 0f;
            _curWindVol = 0f;
        }

        private void HandleCastleRoomTransition(string room)
        {
            if (_purificationSequenceActive) return;

            string desiredOverride = "";
            float overrideVol = 0.24f;
            float fadeIn = 6.0f;

            if (string.Equals(room, "Royal Crypt", StringComparison.OrdinalIgnoreCase))
            {
                desiredOverride = "Mortua - Catacombs";
                overrideVol = 0.34f;
            }
            else if (string.Equals(room, "King's Chamber", StringComparison.OrdinalIgnoreCase))
            {
                desiredOverride = "Stories of All Manor Sigils";
                overrideVol = 0.26f;
            }
            else if (string.Equals(room, "Effigy Chamber", StringComparison.OrdinalIgnoreCase))
            {
                if (ExpansionSaveState.Current.EffigyPurified)
                {
                    desiredOverride = "Bequest Ambience";
                    overrideVol = 0.20f;
                }
                else
                {
                    desiredOverride = "Stories of All Manor Sanctum";
                    overrideVol = 0.18f;
                }
                fadeIn = 5.0f;
            }

            if (string.Equals(desiredOverride, _activeOverrideGroup, StringComparison.OrdinalIgnoreCase))
                return;

            ClearCastleOverrideGroup();
            if (!string.IsNullOrEmpty(desiredOverride))
            {
                _activeOverrideGroup = desiredOverride;
                ExpansionAudioService.PlayVanillaGroup(desiredOverride, fadeIn: fadeIn, oncePerDay: false, targetVolume: overrideVol);
            }
        }

        private void ClearCastleOverrideGroup()
        {
            if (string.IsNullOrEmpty(_activeOverrideGroup)) return;
            ExpansionAudioService.FadeGroup(_activeOverrideGroup, 0f, 4.0f);
            ExpansionAudioService.StopGroup(_activeOverrideGroup);
            _activeOverrideGroup = "";
        }

        private static float GetCastleBaseVolumeForRoom(string room)
        {
            if (string.Equals(room, "Solitary Confinement", StringComparison.OrdinalIgnoreCase)) return 0.03f;
            if (string.Equals(room, "The Oubliette", StringComparison.OrdinalIgnoreCase)) return 0.10f;
            if (string.Equals(room, "The Cells", StringComparison.OrdinalIgnoreCase)) return 0.14f;
            if (string.Equals(room, "Sunken Aqueduct", StringComparison.OrdinalIgnoreCase)) return 0.16f;
            if (string.Equals(room, "Torch Gallery", StringComparison.OrdinalIgnoreCase)) return 0.28f;
            return 0.24f; // Orindian Vestibule & default Castle halls
        }

        private void EnsureB2AudioRig()
        {
            if (_audioRoot != null) return;

            _audioRoot = new GameObject("CotR_OrindianMusicRig");
            Vector3 trailMid = new Vector3(OrindianCastleGrid.Origin.x + OrindianCastleGrid.TileSize, OrindianCastleGrid.Origin.y + 1.5f, (TrailStartZ + TrailGateZ) * 0.5f);
            _audioRoot.transform.position = trailMid;

            // 1. Base Stem: In the Dim_LOOP (2D, routed to Master Mixer -> Music)
            var baseGo = new GameObject("CotR_DimBase");
            baseGo.transform.SetParent(_audioRoot.transform, false);
            _dimBaseSource = baseGo.AddComponent<AudioSource>();
            _dimBaseSource.clip = ExpansionAudioService.GetClip("In the Dim_LOOP");
            _dimBaseSource.loop = true;
            _dimBaseSource.playOnAwake = false;
            _dimBaseSource.spatialBlend = 0f;
            _dimBaseSource.volume = 0f;
            ExpansionAudioService.BindMixerGroup(_dimBaseSource, MixerBus.Music);

            // 2. Mounting Percussion Stem: In the Dim_Percussion-LOOP (IL2CPP-safe: volume ramp + subtle Cave reverb)
            var percGo = new GameObject("CotR_DimPercussion");
            percGo.transform.SetParent(_audioRoot.transform, false);
            _dimPercSource = percGo.AddComponent<AudioSource>();
            _dimPercSource.clip = ExpansionAudioService.GetClip("In the Dim_Percussion-LOOP");
            _dimPercSource.loop = true;
            _dimPercSource.playOnAwake = false;
            _dimPercSource.spatialBlend = 0f;
            _dimPercSource.volume = 0f;
            ExpansionAudioService.BindMixerGroup(_dimPercSource, MixerBus.Music);

            // 3. Cavern Canyon Wind (2D soft bed along trail, routed to Background Fx)
            var windGo = new GameObject("CotR_CavernWind");
            windGo.transform.SetParent(_audioRoot.transform, false);
            _cavernWindSource = windGo.AddComponent<AudioSource>();
            _cavernWindSource.clip = ExpansionAudioService.GetClip("Cave Wind");
            _cavernWindSource.loop = true;
            _cavernWindSource.playOnAwake = false;
            _cavernWindSource.spatialBlend = 0f;
            _cavernWindSource.volume = 0f;
            ExpansionAudioService.BindMixerGroup(_cavernWindSource, MixerBus.BackgroundFx);

            // 4. 3D Subterranean Stream along the trail (auto-muted in Pink Drought!)
            var streamGo = new GameObject("CotR_CavernStream");
            streamGo.transform.SetParent(_audioRoot.transform, false);
            streamGo.transform.position = new Vector3(trailMid.x + 3.5f, OrindianCastleGrid.Origin.y - 0.5f, trailMid.z + 8f);
            _cavernStreamSource = streamGo.AddComponent<AudioSource>();
            _cavernStreamSource.clip = ExpansionAudioService.GetClip("Water Creek");
            _cavernStreamSource.loop = true;
            _cavernStreamSource.playOnAwake = false;
            _cavernStreamSource.spatialBlend = 1.0f;
            ExpansionAudioService.ApplyZeroTail3DRolloff(_cavernStreamSource, 4f, 26f);
            _cavernStreamSource.volume = 0.22f;
            ExpansionAudioService.BindMixerGroup(_cavernStreamSource, MixerBus.BackgroundFx);

            // 5. Cavern Reverb Zone spanning the 78m trail
            var revGo = new GameObject("CotR_CavernReverb");
            revGo.transform.SetParent(_audioRoot.transform, false);
            revGo.transform.localPosition = Vector3.zero;
            _cavernReverb = revGo.AddComponent<AudioReverbZone>();
            _cavernReverb.reverbPreset = AudioReverbPreset.Cave;
            _cavernReverb.minDistance = 26f;
            _cavernReverb.maxDistance = 44f;
        }
    }
}
