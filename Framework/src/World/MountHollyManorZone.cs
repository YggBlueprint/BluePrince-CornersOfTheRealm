using System;
using System.Collections.Generic;
using BluePrinceFramework.Scene;
using Il2Cpp;
using UnityEngine;

namespace BluePrinceFramework.World
{
    /// <summary>
    /// Built-in base-game <see cref="IWorldZone"/> representing Mount Holly Estate (<c>level2</c>).
    /// Snapshots and disables vanilla Manor rooms, exterior terrain sectors, <c>/DAY/Outdoor Lights</c>,
    /// active underground <c>_CULLABLE*</c> roots, camera clear flags, and global fog when transitioning
    /// into an isolated expansion zone, and restores the exact snapshot losslessly upon return.
    /// </summary>
    public sealed class MountHollyManorZone : IWorldZone
    {
        public static readonly MountHollyManorZone Instance = new MountHollyManorZone();

        private static readonly string[] TerrainSectorRelPaths =
        {
            "SOUTH SECTOR",
            "EAST SECTOR",
            "WEST SECTOR",
            "_NORTH EAST SECTOR",
            "DRIVE SECTOR"
        };

        private const string OutdoorLightsPath = "/DAY/Outdoor Lights";
        private const string CliffToCullRelPath = "SOUTH SECTOR/_CLIFF AREA/_CLIFF TO CULL";

        private struct SavedCullerState
        {
            public Culler Component;
            public CullingState PrevState;
        }

        public string Id => WorldZoneIds.MountHollyManor;
        public bool IsBaseZone => true;
        public bool IsTransitionSuppressed => false;

        /// <summary>True while Mount Holly Estate has been snapshotted and isolated for an off-estate zone.</summary>
        public bool IsIsolated { get; private set; }

        private bool _hasSavedGridState;
        private GridState _savedGridState = GridState.NORMAL;

        private Culler _savedTerrainCuller;
        private CullingState _savedTerrainCullerState = CullingState.Auto;

        private readonly List<SavedCullerState> _savedSectorCullers = new List<SavedCullerState>(8);

        private GameObject _savedOutdoorLights;
        private bool _savedOutdoorLightsActive;

        private readonly List<GameObject> _disabledCullables = new List<GameObject>(16);

        private Camera _savedMainCam;
        private CameraClearFlags _savedClearFlags;
        private Color _savedBgColor;
        private bool _hasSavedCamSettings;

        private bool _savedFogEnabled;
        private Color _savedFogColor;
        private FogMode _savedFogMode;
        private float _savedFogDensity;
        private bool _hasSavedFogSettings;

        private MountHollyManorZone() { }

        public bool ContainsPosition(Vector3 worldPos) => true;

        public void OnResetForNewDay()
        {
            IsIsolated = false;
            _hasSavedGridState = false;
            _savedGridState = GridState.NORMAL;
            _savedTerrainCuller = null;
            _savedTerrainCullerState = CullingState.Auto;
            _savedSectorCullers.Clear();
            _savedOutdoorLights = null;
            _savedOutdoorLightsActive = false;
            _disabledCullables.Clear();
            _savedMainCam = null;
            _hasSavedCamSettings = false;
            _hasSavedFogSettings = false;
        }

        /// <summary>Snapshots and isolates Mount Holly Estate when leaving into an isolated zone.</summary>
        public void OnExitZone(WorldZoneTransitionContext ctx)
        {
            EnterIsolation();
        }

        /// <summary>Restores Mount Holly Estate's snapshotted state when returning from an isolated zone.</summary>
        public void OnEnterZone(WorldZoneTransitionContext ctx)
        {
            ExitIsolation(ctx.EnsureChessLevelReady);
        }

        /// <summary>
        /// Snapshots and disables vanilla Manor rooms, exterior terrain sectors, Outdoor Lights,
        /// active underground _CULLABLE roots, camera clearFlags, and RenderSettings fog.
        /// </summary>
        public void EnterIsolation()
        {
            if (IsIsolated) return;

            try
            {
                _savedSectorCullers.Clear();
                _disabledCullables.Clear();
                _hasSavedGridState = false;
                _savedTerrainCuller = null;
                _savedOutdoorLights = null;

                // 1. Manor rooms & colliders
                var gm = GridManager.Instance;
                if (gm != null)
                {
                    _savedGridState = gm.CurrentState;
                    _hasSavedGridState = true;
                    gm.CurrentState = GridState.ALL_OFF;
                    try { gm.DisableRoomColliders(); }
                    catch (Exception ex) { FrameworkCore.DebugInfo($"[MountHollyManorZone] DisableRoomColliders note: {ex.Message}"); }
                }

                // 2. /TERRAIN master Culler + _CLIFF TO CULL
                var terrainGo = GameSceneCache.GetTerrainRoot() ?? GameObject.Find("/TERRAIN");
                if (terrainGo != null)
                {
                    var terrainCuller = terrainGo.GetComponent<Culler>();
                    if (terrainCuller != null)
                    {
                        _savedTerrainCuller = terrainCuller;
                        _savedTerrainCullerState = terrainCuller.CullingType;
                        terrainCuller.CullingType = CullingState.Forced_off;
                        try { terrainCuller.TurnOff(); } catch { }
                    }

                    var cliffCull = terrainGo.transform.Find(CliffToCullRelPath);
                    if (cliffCull != null && cliffCull.gameObject.activeSelf)
                    {
                        _disabledCullables.Add(cliffCull.gameObject);
                        cliffCull.gameObject.SetActive(false);
                    }
                }

                // 3. All 5 exterior terrain sector ExternalObjects (use Transform.Find under /TERRAIN so
                //    temporarily-inactive sectors like WEST SECTOR at the Overlook are still snapshotted!)
                if (terrainGo != null)
                {
                    Transform terrainTf = terrainGo.transform;
                    for (int i = 0; i < TerrainSectorRelPaths.Length; i++)
                    {
                        var secTf = terrainTf.Find(TerrainSectorRelPaths[i]);
                        if (secTf == null) continue;
                        var secGo = secTf.gameObject;
                        Culler culler = secGo.GetComponent<ExternalObjects>() ?? secGo.GetComponent<Culler>();
                        if (culler == null) continue;
                        _savedSectorCullers.Add(new SavedCullerState
                        {
                            Component = culler,
                            PrevState = culler.CullingType
                        });
                        culler.CullingType = CullingState.Forced_off;
                        try { culler.TurnOff(); } catch { }
                    }
                }

                // 4. Outdoor Sun / Sky Directional Lights
                var lightsGo = GameObject.Find(OutdoorLightsPath);
                if (lightsGo != null)
                {
                    _savedOutdoorLights = lightsGo;
                    _savedOutdoorLightsActive = lightsGo.activeSelf;
                    if (_savedOutdoorLightsActive)
                        lightsGo.SetActive(false);
                }

                // 5. Any currently-active /UNDERGROUND/*/_CULLABLE* roots
                var undergroundGo = GameSceneCache.GetUndergroundRoot() ?? GameObject.Find("/UNDERGROUND");
                if (undergroundGo != null)
                {
                    Transform uRoot = undergroundGo.transform;
                    for (int i = 0; i < uRoot.childCount; i++)
                    {
                        Transform zone = uRoot.GetChild(i);
                        if (zone == null) continue;
                        string zn = zone.name ?? "";
                        if (zn.IndexOf("cull", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            if (zone.gameObject.activeSelf)
                            {
                                _disabledCullables.Add(zone.gameObject);
                                zone.gameObject.SetActive(false);
                            }
                            continue;
                        }

                        for (int j = 0; j < zone.childCount; j++)
                        {
                            Transform sub = zone.GetChild(j);
                            if (sub == null) continue;
                            string sn = sub.name ?? "";
                            if (sn.IndexOf("cull", StringComparison.OrdinalIgnoreCase) >= 0 && sub.gameObject.activeSelf)
                            {
                                _disabledCullables.Add(sub.gameObject);
                                sub.gameObject.SetActive(false);
                            }
                        }
                    }
                }

                // 6. Snapshot player camera clearFlags/backgroundColor & RenderSettings fog
                //    (never touch Camera.main directly — FirstPersonCamera keeps Tab's UI OVERLAY CAM intact!)
                var mainCam = GameSceneCache.GetPlayerCamera();
                if (mainCam != null)
                {
                    _savedMainCam = mainCam;
                    _savedClearFlags = mainCam.clearFlags;
                    _savedBgColor = mainCam.backgroundColor;
                    _hasSavedCamSettings = true;
                }

                _savedFogEnabled = RenderSettings.fog;
                _savedFogColor = RenderSettings.fogColor;
                _savedFogMode = RenderSettings.fogMode;
                _savedFogDensity = RenderSettings.fogDensity;
                _hasSavedFogSettings = true;

                IsIsolated = true;
                FrameworkCore.DebugInfo(
                    $"[MountHollyManorZone] Isolated base world (GridState {_savedGridState}->ALL_OFF, " +
                    $"disabled {_savedSectorCullers.Count} terrain sectors, outdoorLights={_savedOutdoorLightsActive}, " +
                    $"{_disabledCullables.Count} cullables).");
            }
            catch (Exception ex)
            {
                FrameworkCore.LogError($"[MountHollyManorZone] EnterIsolation failed: {ex}");
            }
        }

        /// <summary>Restores the exact vanilla Mount Holly Estate snapshot captured on <see cref="EnterIsolation"/>.</summary>
        public void ExitIsolation(bool skipPrecipiceConflictingZones = false)
        {
            try
            {
                // 0. Restore FirstPersonCharacter clearFlags/backgroundColor & RenderSettings fog
                if (_hasSavedCamSettings)
                {
                    var camToRestore = _savedMainCam != null ? _savedMainCam : GameSceneCache.GetPlayerCamera();
                    if (camToRestore != null)
                    {
                        camToRestore.clearFlags = _savedClearFlags;
                        camToRestore.backgroundColor = _savedBgColor;
                    }
                    _savedMainCam = null;
                    _hasSavedCamSettings = false;
                }
                if (_hasSavedFogSettings)
                {
                    RenderSettings.fog = _savedFogEnabled;
                    RenderSettings.fogColor = _savedFogColor;
                    RenderSettings.fogMode = _savedFogMode;
                    RenderSettings.fogDensity = _savedFogDensity;
                    _hasSavedFogSettings = false;
                }

                // 1. Restore disabled _CULLABLE roots
                for (int i = 0; i < _disabledCullables.Count; i++)
                {
                    var go = _disabledCullables[i];
                    if (go == null || go.activeSelf) continue;
                    if (skipPrecipiceConflictingZones && IsPrecipiceConflictingZoneName(go.name))
                        continue;
                    go.SetActive(true);
                }
                _disabledCullables.Clear();

                // 2. Restore Outdoor Lights
                if (_savedOutdoorLights != null)
                {
                    if (_savedOutdoorLights.activeSelf != _savedOutdoorLightsActive)
                        _savedOutdoorLights.SetActive(_savedOutdoorLightsActive);
                    _savedOutdoorLights = null;
                }

                // 3. Restore all 5 exterior terrain sector ExternalObjects
                for (int i = 0; i < _savedSectorCullers.Count; i++)
                {
                    var saved = _savedSectorCullers[i];
                    if (saved.Component == null) continue;
                    saved.Component.CullingType = saved.PrevState;
                    if (saved.PrevState == CullingState.Forced_on)
                    {
                        try { saved.Component.TurnOn(); } catch { }
                    }
                    else if (saved.PrevState == CullingState.Auto)
                    {
                        try { saved.Component.TurnOn(); saved.Component.AutoBehaviour(); } catch { }
                    }
                }
                _savedSectorCullers.Clear();

                // 4. Restore /TERRAIN master Culler
                if (_savedTerrainCuller != null)
                {
                    _savedTerrainCuller.CullingType = _savedTerrainCullerState;
                    if (_savedTerrainCullerState == CullingState.Forced_on)
                    {
                        try { _savedTerrainCuller.TurnOn(); } catch { }
                    }
                    else if (_savedTerrainCullerState == CullingState.Auto)
                    {
                        try { _savedTerrainCuller.TurnOn(); _savedTerrainCuller.AutoBehaviour(); } catch { }
                    }
                    _savedTerrainCuller = null;
                }

                // 5. Restore GridManager state & room colliders
                var gm = GridManager.Instance;
                if (gm != null && _hasSavedGridState)
                {
                    gm.CurrentState = _savedGridState;
                    if (_savedGridState != GridState.ALL_OFF)
                    {
                        try { gm.EnableRoomColliders(); }
                        catch (Exception ex) { FrameworkCore.DebugInfo($"[MountHollyManorZone] EnableRoomColliders note: {ex.Message}"); }
                    }
                }
                _hasSavedGridState = false;

                if (IsIsolated)
                {
                    FrameworkCore.DebugInfo(
                        $"[MountHollyManorZone] Restored base world (skipPrecipiceConflicts={skipPrecipiceConflictingZones}).");
                }
                IsIsolated = false;
            }
            catch (Exception ex)
            {
                FrameworkCore.LogError($"[MountHollyManorZone] ExitIsolation failed: {ex}");
                IsIsolated = false;
            }
        }

        private static bool IsPrecipiceConflictingZoneName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.IndexOf("mine joint", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("reservoir", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
