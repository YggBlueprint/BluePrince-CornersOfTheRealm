using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using BluePrinceExpansion.Quests;
using BluePrinceRooms;
using Il2Cpp;
using UnityEngine;
using UnityEngine.Rendering;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    public sealed partial class BelvedereController : IExpansionModule
    {
        // --------------------------------------------------------------------
        // Room 46 Hinged North Rear Double Oak Doors, Cloned Vanilla Wall Lever & Rotating Fireplace
        // --------------------------------------------------------------------
        private void TryAttachVanillaHearthLever()
        {
            if (_root == null || _vanillaLeverAttached) return;

            var ug = ExpansionSceneCache.GetUndergroundRoot();
            if (ug == null) return;

            Transform srcTf = ug.transform.Find("Inner Sanctum/_CULLABLE - inner sanctum/_GAMEPLAY/Wall Lever North");
            if (srcTf == null) return;

            try
            {
                var leverGo = Object.Instantiate(srcTf.gameObject, _root.transform, false);
                leverGo.name = "CotR_Belvedere_VanillaHearthLever";

                // Strip ALL vanilla PlayMakerFSMs, Colliders, and AudioSources immediately so this lever NEVER fires Inner Sanctum's Antechamber FSM!
                var fsms = leverGo.GetComponentsInChildren<PlayMakerFSM>(true);
                if (fsms != null)
                {
                    for (int i = 0; i < fsms.Length; i++)
                        if (fsms[i] != null) Object.DestroyImmediate(fsms[i]);
                }
                var cols = leverGo.GetComponentsInChildren<Collider>(true);
                if (cols != null)
                {
                    for (int i = 0; i < cols.Length; i++)
                        if (cols[i] != null) Object.DestroyImmediate(cols[i]);
                }
                var auds = leverGo.GetComponentsInChildren<AudioSource>(true);
                if (auds != null)
                {
                    for (int i = 0; i < auds.Length; i++)
                        if (auds[i] != null) Object.DestroyImmediate(auds[i]);
                }
                leverGo.SetActive(true);

                // Hide the Antechamber single-door indicator plaque above the lever
                var mapTf = leverGo.transform.Find("levermap");
                if (mapTf != null)
                    mapTf.gameObject.SetActive(false);

                // Match Belvedere lighting & outline layers (Light Layer 1 + NO LIGHT for OUT_* hulls)
                int lightLayer = LayerMask.NameToLayer("Light Layer 1");
                int noLightLayer = LayerMask.NameToLayer("NO LIGHT");
                var renderers = leverGo.GetComponentsInChildren<Renderer>(true);
                if (renderers != null)
                {
                    for (int i = 0; i < renderers.Length; i++)
                    {
                        var r = renderers[i];
                        if (r == null) continue;
                        bool isOutline = r.gameObject.name.StartsWith("OUT_", StringComparison.OrdinalIgnoreCase);
                        int targetLayer = isOutline ? noLightLayer : lightLayer;
                        if (targetLayer >= 0) r.gameObject.layer = targetLayer;
                    }
                }

                // Mount cleanly inside Room 46's recessed arched stone niche (local X=1.72, Y=1.04..2.12, back Z=9.69, facing +Z)
                leverGo.transform.localPosition = new Vector3(1.72f, 1.45f, 9.69f);
                leverGo.transform.localRotation = Quaternion.identity;
                leverGo.transform.localScale = Vector3.one;

                _vanillaHearthLeverGo = leverGo;
                _vanillaLeverAnimator = leverGo.GetComponent<Animator>();
                if (_vanillaLeverAnimator != null)
                {
                    _vanillaLeverAnimator.enabled = true;
                    _vanillaLeverAnimator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                }

                _vanillaLeverAttached = true;
                SyncVanillaLeverPose(down: IsBelvedereUnlocked || _fireplaceTargetOpen, animate: false);
                ExpansionCore.DebugInfo("[Belvedere] Cloned vanilla Antechamber Wall Lever into Room 46's Belvedere stone niche.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[Belvedere] Failed to clone vanilla Wall Lever: {ex.Message}");
            }
        }

        private void SyncVanillaLeverPose(bool down, bool animate)
        {
            if (_vanillaLeverAnimator == null || _vanillaHearthLeverGo == null || !_vanillaHearthLeverGo.activeInHierarchy)
                return;

            try
            {
                _vanillaLeverAnimator.enabled = true;
                if (down)
                {
                    if (animate)
                    {
                        _vanillaLeverAnimator.Play("Lever_Down", 0, 0f);
                    }
                    else
                    {
                        _vanillaLeverAnimator.Play("Lever_Down", 0, 1f);
                        _vanillaLeverAnimator.Update(0f);
                    }
                }
                else
                {
                    _vanillaLeverAnimator.Play("Lever_Up", 0, 1f);
                    _vanillaLeverAnimator.Update(0f);
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[Belvedere] SyncVanillaLeverPose error: {ex.Message}");
            }
        }

        private void SyncUnlockedPassageStateIfNeeded()
        {
            if (!IsBelvedereUnlocked || PermanentUnlockManager.IsSequenceRunning)
                return;

            if (_r46LeverInteractGo != null && _r46LeverInteractGo.activeSelf)
                _r46LeverInteractGo.SetActive(false);
            if (_r46NorthDoorInteractGo != null && _r46NorthDoorInteractGo.activeSelf)
                _r46NorthDoorInteractGo.SetActive(false);

            if (!_fireplaceAnimActive && (!_fireplaceTargetOpen || _fireplaceProgress < 0.999f))
            {
                _fireplaceTargetOpen = true;
                _fireplaceProgress = 1.0f;
                ApplyFireplacePassagePose(1.0f);
                SyncVanillaLeverPose(down: true, animate: false);
            }
        }

        // --------------------------------------------------------------------
        // Red Chess Challenge Archway Sentinel (Blocks Belvedere Back-Door to Room 46)
        // --------------------------------------------------------------------
        public static void NotifyRedTrialChanged()
        {
            _instance?.SyncRedChallengeArchwaySentinel();
        }

        private static float GetRedSentinelTargetHeight(string pieceKind) => pieceKind switch
        {
            "pawn"   => 2.05f,
            "rook"   => 2.15f,
            "knight" => 2.22f,
            "bishop" => 2.32f,
            "queen"  => 2.44f,
            "king"   => 2.56f,
            _        => 2.20f
        };

        private void SyncRedChallengeArchwaySentinel()
        {
            string wantedKind = Chess.ExpandedChessManager.ActiveRedBackdoorPieceKind ?? "";
            if (string.Equals(_redTrialSentinelPieceKind, wantedKind, StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrEmpty(wantedKind) || _redTrialSentinelRoot != null)
                    return;
            }

            if (_redTrialSentinelRoot != null)
            {
                Object.Destroy(_redTrialSentinelRoot);
                _redTrialSentinelRoot = null;
            }

            if (string.IsNullOrEmpty(wantedKind))
            {
                _redTrialSentinelPieceKind = "";
                return;
            }

            if (_root == null)
                return;

            var master = FindNativeMaterial("Bequest__MasterMaterial");
            var outline = FindNativeMaterial("Outline");
            if (master == null)
                return;

            // Stand monumentally in front of Room 46's North Rear Archway (local X=0, Z=10.68m on main flagstones,
            // cleanly clear of the Z=9.61..10.17 threshold step, inward-swinging oak doors, and Z=12.00 Gazebo steps)
            // facing North (+Z) toward approaching players in the Belvedere.
            var holder = new GameObject("CotR_Belvedere_RedTrialSentinel");
            holder.transform.SetParent(_root.transform, false);
            holder.transform.localPosition = Vector3.zero;
            holder.transform.localRotation = Quaternion.identity;

            // 1. Airtight archway seal collider spanning the entire 1.60m x 2.26m Room 46 opening jamb-to-jamb
            var sealGo = new GameObject("RedTrialArchwaySealBlocker");
            sealGo.transform.SetParent(holder.transform, false);
            sealGo.transform.localPosition = new Vector3(0.0f, 1.20f, 9.76f);
            var sealBox = sealGo.AddComponent<BoxCollider>();
            sealBox.size = new Vector3(1.84f, 2.40f, 0.52f);

            // 2. Monumental crimson vanilla chess piece statue matching the active Red Trial
            float targetH = GetRedSentinelTargetHeight(wantedKind);
            var statueGo = Chess.ExpandedChessManager.TrySpawnScaledRedChessPiece(
                holder.transform,
                wantedKind,
                "RedTrialSentinelStatue_" + wantedKind,
                new Vector3(0.0f, 0.00f, 10.68f),
                Quaternion.Euler(0f, 90f, 0f),
                targetHeightMeters: targetH,
                maxWidthMeters: 1.44f,
                masterMat: master,
                outlineMat: outline,
                out Vector3 footprint);

            if (statueGo == null)
            {
                // Keep the archway collider active even if mesh templates haven't cached yet, and retry on next slow tick!
                _redTrialSentinelRoot = holder;
                _redTrialSentinelPieceKind = "";
                return;
            }

            // 3. Solid body collider around the statue itself so the player cannot walk through the figure
            var bodyColGo = new GameObject("RedTrialStatueBodyCol");
            bodyColGo.transform.SetParent(holder.transform, false);
            bodyColGo.transform.localPosition = new Vector3(0.0f, footprint.y * 0.5f, 10.68f);
            var bodyBox = bodyColGo.AddComponent<BoxCollider>();
            bodyBox.size = new Vector3(
                Mathf.Max(0.72f, footprint.x * 0.88f),
                Mathf.Max(1.80f, footprint.y),
                Mathf.Max(0.72f, footprint.z * 0.88f));

            _redTrialSentinelRoot = holder;
            _redTrialSentinelPieceKind = wantedKind;
            ExpansionCore.DebugInfo(
                $"[Belvedere] Spawned crimson '{wantedKind}' sentinel ({footprint.x:F2}x{footprint.y:F2}x{footprint.z:F2}m) blocking Room 46 Belvedere archway.");
        }

        private void TryAttachRoom46NorthDoors()
        {
            if (_root == null || _r46DoorsAttached) return;

            var westData = TryGetUploadedBundle(ObjR46DoorWest);
            var eastData = TryGetUploadedBundle(ObjR46DoorEast);
            if (westData == null || eastData == null) return;

            var master = FindNativeMaterial("Bequest__MasterMaterial");
            var outline = FindNativeMaterial("Outline");

            _r46NorthDoorWestGo = SpawnBundleChildren("Room46NorthDoor_West", westData, _root.transform, master, outline);
            _r46NorthDoorEastGo = SpawnBundleChildren("Room46NorthDoor_East", eastData, _root.transform, master, outline);
            _r46NorthDoorWestGo.transform.localPosition = R46NorthDoorWestHingePos;
            _r46NorthDoorEastGo.transform.localPosition = R46NorthDoorEastHingePos;

            // Spatial AudioSource right at the Room 46 hearth passage / North rear doorway
            var audioGo = new GameObject("Room46HearthPassageAudio");
            audioGo.transform.SetParent(_root.transform, false);
            audioGo.transform.localPosition = new Vector3(0.0f, 1.25f, 8.95f);
            _r46DoorAudioSource = audioGo.AddComponent<AudioSource>();
            _r46DoorAudioSource.playOnAwake = false;
            _r46DoorAudioSource.spatialBlend = 0.55f;
            _r46DoorAudioSource.minDistance = 4.0f;
            _r46DoorAudioSource.maxDistance = 28.0f;
            _r46DoorAudioSource.rolloffMode = AudioRolloffMode.Linear;
            ExpansionAudioService.BindMixerGroup(_r46DoorAudioSource, MixerBus.Gameplay);

            _r46DoorsAttached = true;
            ApplyFireplacePassagePose(_fireplaceProgress);
            ExpansionCore.DebugInfo("[Belvedere] Attached Room 46 hinged North Rear Double Oak Doors.");
        }

        private void BindRank9TunnelVisualSubObjects(GameObject room46Go)
        {
            if (room46Go == null) return;
            _tunnelSlots[0].WallPlugGo  = FindDirectChild(room46Go, "GatehouseA9BackPlug");
            _tunnelSlots[0].OpenDecorGo = FindDirectChild(room46Go, "GatehouseA9OpenRamp");
            _tunnelSlots[1].WallPlugGo  = FindDirectChild(room46Go, "Rank9B9Plug");
            _tunnelSlots[1].OpenDecorGo = FindDirectChild(room46Go, "Rank9B9Portal");
            _tunnelSlots[2].WallPlugGo  = FindDirectChild(room46Go, "Rank9D9Plug");
            _tunnelSlots[2].OpenDecorGo = FindDirectChild(room46Go, "Rank9D9Portal");
            _tunnelSlots[3].WallPlugGo  = FindDirectChild(room46Go, "GatehouseE9BackPlug");
            _tunnelSlots[3].OpenDecorGo = FindDirectChild(room46Go, "GatehouseE9OpenRamp");

            for (int i = 0; i < _tunnelSlots.Length; i++)
            {
                if (_tunnelSlots[i].OpenDecorGo != null)
                    _tunnelSlots[i].OpenDecorGo.SetActive(false);
            }
        }

        private void TryAttachTunnelArchDoors()
        {
            if (_root == null || _tunnelDoorsAttached) return;

            var westData = TryGetUploadedBundle(ObjGHDoorWest);
            var eastData = TryGetUploadedBundle(ObjGHDoorEast);
            if (westData == null || eastData == null) return;

            var master = FindNativeMaterial("Bequest__MasterMaterial");
            var outline = FindNativeMaterial("Outline");

            for (int i = 0; i < _tunnelSlots.Length; i++)
            {
                var s = _tunnelSlots[i];
                s.DoorWestGo = SpawnBundleChildren($"TunnelArchDoor_{s.Label}_West", westData, _root.transform, master, outline);
                s.DoorEastGo = SpawnBundleChildren($"TunnelArchDoor_{s.Label}_East", eastData, _root.transform, master, outline);
                s.DoorWestGo.transform.localPosition = new Vector3(s.DoorArchCenterX - 1.20f, 0.0f, s.DoorHingeZ);
                s.DoorEastGo.transform.localPosition = new Vector3(s.DoorArchCenterX + 1.20f, 0.0f, s.DoorHingeZ);

                // B9/D9 arched oak doors are only visible when that rear wall opens into a Tunnel passage;
                // A9/E9 Gatehouse doors are always visible (closed at 0 deg by default, swinging outward when open!)
                bool visible = s.IsCornerGatehouse || s.PassageOpen;
                s.DoorWestGo.SetActive(visible);
                s.DoorEastGo.SetActive(visible);
                ApplyTunnelArchDoorPose(s);
            }

            _tunnelDoorsAttached = true;
            SyncRank9TunnelPassages(immediate: true);
            ExpansionCore.DebugInfo("[Belvedere] Attached hinged A9/E9 Gatehouse & B9/D9 Tunnel arched double oak doors.");
        }

        private static GameObject AddTunnelThresholdRampCollider(string name, Transform parent, float localCenterX)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(localCenterX, -0.18f, -0.18f);
            // Tilt -10.4 deg around X so +Z (north) rises smoothly from Tunnel sill (Y=-0.16) to flagstones (Y=0.00)
            go.transform.localRotation = Quaternion.Euler(-10.4f, 0f, 0f);
            var col = go.AddComponent<BoxCollider>();
            col.size = new Vector3(2.56f, 0.20f, 1.05f);
            go.SetActive(false);
            return go;
        }

        private void SyncRank9TunnelPassages(bool immediate)
        {
            if (_root == null) return;

            // 1. Scan active Rank 9 North-facing Tunnel rooms under __SYSTEM/Room Spawn Pools (O(N), zero alloc)
            for (int i = 0; i < _tunnelSlots.Length; i++)
            {
                _tunnelSlots[i].HasTunnel = false;
                _tunnelSlots[i].TunnelRoomGo = null;
                _tunnelSlots[i].TunnelRoomComp = null;
                _tunnelSlots[i].TunnelCubbyGo = null;
            }

            var pool = ExpansionSceneCache.GetRoomSpawnPools();
            if (pool != null)
            {
                Transform poolTf = pool.transform;
                int count = poolTf.childCount;
                for (int i = 0; i < count; i++)
                {
                    var ch = poolTf.GetChild(i);
                    if (ch == null || !ch.gameObject.activeInHierarchy) continue;

                    string nm = ch.name;
                    if (string.IsNullOrEmpty(nm) || nm.IndexOf("Tunnel", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    Vector3 pos = ch.position;
                    if (pos.y < -50f || Mathf.Abs(pos.z - 95.0f) > 1.6f) continue;

                    int col = Mathf.RoundToInt((pos.x - 15.0f) / 10.0f);
                    int slotIdx = col == 0 ? 0 : (col == 1 ? 1 : (col == 3 ? 2 : (col == 4 ? 3 : -1)));
                    if (slotIdx < 0) continue;

                    var roomComp = ch.GetComponent<Room>();
                    float yaw = ch.eulerAngles.y;
                    bool facesNorth = Mathf.Abs(Mathf.DeltaAngle(yaw, 0f)) < 25f ||
                                      Mathf.Abs(Mathf.DeltaAngle(yaw, 180f)) < 25f;
                    if (!facesNorth) continue;

                    var s = _tunnelSlots[slotIdx];
                    s.HasTunnel = true;
                    s.TunnelRoomGo = ch.gameObject;
                    s.TunnelRoomComp = roomComp;
                    var cubbyTf = ch.Find("_CULLABLE/_NONSTATIC/Tunnel Rank 9 Cubby");
                    s.TunnelCubbyGo = cubbyTf != null ? cubbyTf.gameObject : null;
                }
            }

            // 2. Apply physical passage state to each Rank 9 slot
            bool orangeActive = WeatherAndGroundsController.IsOrangeSnowActive;
            var player = ExpansionSceneCache.GetPlayerTransform();
            bool playerInsideManor = player != null && player.position.z < 99.8f && player.position.y > -3.5f;

            for (int i = 0; i < _tunnelSlots.Length; i++)
            {
                var s = _tunnelSlots[i];
                bool wasOpen = s.PassageOpen;
                bool open = s.HasTunnel && orangeActive;
                s.PassageOpen = open;

                // A. Back/Wall plug:
                //    - Corner Gatehouses (A9/E9): hide rear wall plug whenever a Rank 9 Tunnel is drafted here so
                //      vanilla `Tunnel Rank 9 Cubby` is NEVER sliced by a white limestone wall (even before Orange!).
                //    - B9/D9 Rear Facade: hide plug when passage is open OR while player is indoors inspecting the
                //      vanilla cubby, and keep plug active from outside when Orange is inactive!
                bool showWallPlug = s.IsCornerGatehouse
                    ? !s.HasTunnel
                    : (!open && (!s.HasTunnel || !playerInsideManor));

                if (s.WallPlugGo != null && s.WallPlugGo.activeSelf != showWallPlug)
                    s.WallPlugGo.SetActive(showWallPlug);
                if (s.BackBlockerColGo != null && s.BackBlockerColGo.activeSelf != showWallPlug)
                    s.BackBlockerColGo.SetActive(showWallPlug);

                // B. Front door blocker, threshold ramp, open portal decor & vestibule light
                if (s.FrontDoorBlockerColGo != null && s.FrontDoorBlockerColGo.activeSelf == open)
                    s.FrontDoorBlockerColGo.SetActive(!open);
                if (s.FrontInteractColGo != null && s.FrontInteractColGo.activeSelf == open)
                    s.FrontInteractColGo.SetActive(!open);
                if (s.OpenDecorGo != null && s.OpenDecorGo.activeSelf != open)
                    s.OpenDecorGo.SetActive(open);
                if (s.RampColGo != null && s.RampColGo.activeSelf != open)
                    s.RampColGo.SetActive(open);
                if (s.VestibuleLight != null && s.VestibuleLight.enabled != open)
                    s.VestibuleLight.enabled = open;

                // C. Hinged arched double oak doors visibility & open animation
                if (s.DoorWestGo != null && s.DoorEastGo != null)
                {
                    bool showDoors = s.IsCornerGatehouse || open;
                    if (s.DoorWestGo.activeSelf != showDoors) s.DoorWestGo.SetActive(showDoors);
                    if (s.DoorEastGo.activeSelf != showDoors) s.DoorEastGo.SetActive(showDoors);
                }

                float targetProg = open ? 1.0f : 0.0f;
                if (immediate)
                {
                    s.DoorOpenProgress = targetProg;
                    ApplyTunnelArchDoorPose(s);
                }
                else if (Mathf.Abs(s.DoorOpenProgress - targetProg) > 0.001f)
                {
                    _anyTunnelDoorAnimating = true;
                    if (open && !wasOpen && !s.OpenSoundPlayed)
                    {
                        s.OpenSoundPlayed = true;
                        ExpansionAudioService.PlayOneShot2D("Orchard_Gate_Open", 0.42f, 0.94f, MixerBus.Gameplay);
                    }
                }
                if (!open)
                    s.OpenSoundPlayed = false;

                // D. Replace vanilla `Tunnel Rank 9 Cubby` dead-end wooden barricade ONLY while Orange passage is open!
                if (s.TunnelCubbyGo != null)
                {
                    if (open)
                    {
                        if (s.TunnelCubbyGo.activeSelf)
                        {
                            s.TunnelCubbyGo.SetActive(false);
                            s.CubbyHiddenByUs = true;
                            ExpansionCore.DebugInfo($"[Belvedere] Opened real walkable Belvedere passage from Rank 9 Tunnel ({s.Label}).");
                        }
                    }
                    else if (s.CubbyHiddenByUs && !s.TunnelCubbyGo.activeSelf)
                    {
                        s.TunnelCubbyGo.SetActive(true);
                        s.CubbyHiddenByUs = false;
                    }
                }
            }
        }

        private void UpdateTunnelArchDoorAnimations()
        {
            bool stillAnimating = false;
            float step = Time.unscaledDeltaTime * TunnelDoorAnimSpeed;
            for (int i = 0; i < _tunnelSlots.Length; i++)
            {
                var s = _tunnelSlots[i];
                float target = s.PassageOpen ? 1.0f : 0.0f;
                if (Mathf.Abs(s.DoorOpenProgress - target) > 0.001f)
                {
                    s.DoorOpenProgress = Mathf.MoveTowards(s.DoorOpenProgress, target, step);
                    ApplyTunnelArchDoorPose(s);
                    if (Mathf.Abs(s.DoorOpenProgress - target) > 0.001f)
                        stillAnimating = true;
                }
            }
            _anyTunnelDoorAnimating = stillAnimating;
        }

        private static void ApplyTunnelArchDoorPose(Rank9TunnelSlot s)
        {
            float t = Mathf.Clamp01(s.DoorOpenProgress);
            float eased = t * t * (3f - 2f * t);
            // Swing cleanly OUTWARD (+Z) into Belvedere by +-92 deg (zero clipping with West Loggia, FlankBed or SE Gate!)
            if (s.DoorWestGo != null)
                s.DoorWestGo.transform.localRotation = Quaternion.Euler(0f, -TunnelArchDoorOpenAngleDeg * eased, 0f);
            if (s.DoorEastGo != null)
                s.DoorEastGo.transform.localRotation = Quaternion.Euler(0f, +TunnelArchDoorOpenAngleDeg * eased, 0f);
        }

        private void EnsureRoom46ReferencesCached()
        {
            if (_cachedRoomsRoot == null)
                _cachedRoomsRoot = GameObject.Find("/ROOMS");
            if (_cachedRoomsRoot == null) return;

            if (_antechamberRoom == null)
            {
                var ante = _cachedRoomsRoot.transform.Find("Antechamber");
                if (ante != null)
                {
                    _antechamberRoom = ante.GetComponent<Room>();
                    var st = ante.Find("STATIC");
                    if (st != null) _antechamberStaticGo = st.gameObject;
                    var la = ante.Find("Lights A");
                    if (la != null) _antechamberLightsGo = la.gameObject;
                    var ts = ante.Find("_CULLING CONTAINER/Top Spot VOL");
                    if (ts != null) _antechamberTopSpotGo = ts.gameObject;
                }
            }
            if (_vanillaRoom46Go == null)
            {
                var r46 = _cachedRoomsRoot.transform.Find("Antechamber/Room 46");
                if (r46 != null)
                {
                    _vanillaRoom46Go = r46.gameObject;
                    var wallColTf = r46.Find("_COLLIDERS/WALL COLIDER");
                    if (wallColTf != null)
                        _room46WallCollider = wallColTf.GetComponent<Collider>();

                    // Locate "L9/10 - Yon Window Light" & "NOTHING - Volumetric" by direct child scan
                    // (literal '/' in "L9/10 - Yon Window Light" breaks Transform.Find!)
                    var lightsTf = r46.Find("_CULLABLE/_LIGHTS");
                    if (lightsTf != null)
                    {
                        int childCount = lightsTf.childCount;
                        for (int i = 0; i < childCount; i++)
                        {
                            var ch = lightsTf.GetChild(i);
                            if (ch == null) continue;
                            string chName = ch.name;
                            if (string.Equals(chName, "L9/10 - Yon Window Light", StringComparison.Ordinal))
                            {
                                _room46YonWindowLightGo = ch.gameObject;
                                _room46YonWindowLight = ch.GetComponent<Light>();
                            }
                            else if (string.Equals(chName, "NOTHING - Volumetric", StringComparison.Ordinal))
                            {
                                _room46VolumetricLightGo = ch.gameObject;
                            }
                        }
                    }
                }
            }
            if (_antechamberDoorsTf == null)
            {
                _antechamberDoorsTf = _cachedRoomsRoot.transform.Find("Antechamber/NON STATIC/Antechamber Sliding Doors");
                if (_antechamberDoorsTf != null)
                {
                    var camTf = _antechamberDoorsTf.Find("Ante Chamber Camera");
                    if (camTf != null)
                        _antechamberCameraGo = camTf.gameObject;
                }
            }
        }

        private void SyncRoom46WestWindowLights(bool insideRoom46)
        {
            // Both base-game West-window lights ("NOTHING - Volumetric" VLB beam + dust particles at World X=29.02
            // and "L9/10 - Yon Window Light" at World X=28.29) sit outside Room 46's West wall and look floating/weird
            // when viewed from the Belvedere; keep them enabled ONLY while the player is inside Room 46.
            if (_room46VolumetricLightGo != null && _room46VolumetricLightGo.activeSelf != insideRoom46)
                _room46VolumetricLightGo.SetActive(insideRoom46);
            if (_room46YonWindowLightGo != null && _room46YonWindowLightGo.activeSelf != insideRoom46)
                _room46YonWindowLightGo.SetActive(insideRoom46);
            if (_room46YonWindowLight != null && _room46YonWindowLight.enabled != insideRoom46)
                _room46YonWindowLight.enabled = insideRoom46;
        }

        private void EnsureManorInteriorLoadedFromBelvedere()
        {
            if (_manorInteriorRestoredOnEntry) return;
            _manorInteriorRestoredOnEntry = true;

            try
            {
                EnsureRoom46ReferencesCached();

                // 1. CRITICAL FIX: Exiting Entrance Hall onto the Grounds fires `Exiting House Box`, which calls
                //    `GridManager.DisableRoomColliders()` (and can switch `CurrentState` off NORMAL) without necessarily
                //    setting `GridState.ALL_OFF`. Walking back into the house via Belvedere -> Room 46 bypasses
                //    `Entering House Box` at the Front Steps, so we MUST restore `GridState.NORMAL` AND call
                //    `EnableRoomColliders()` here so Antechamber & all drafted Manor rooms load as soon as the player steps south!
                var gm = GridManager.Instance;
                if (gm != null)
                {
                    if (gm.CurrentState != GridState.NORMAL)
                        gm.CurrentState = GridState.NORMAL;
                    try { gm.EnableRoomColliders(); } catch { }
                }

                // 2. Wake /ROOMS master Culler if disabled while outdoors
                if (_cachedRoomsRoot != null)
                {
                    if (!_cachedRoomsRoot.activeSelf)
                        _cachedRoomsRoot.SetActive(true);
                    var roomsCuller = _cachedRoomsRoot.GetComponent<Culler>();
                    if (roomsCuller != null && roomsCuller.CullingType == CullingState.Forced_off)
                    {
                        roomsCuller.CullingType = CullingState.Auto;
                        try { roomsCuller.TurnOn(); } catch { }
                    }
                }

                // 3. Ensure FirstPersonController vertical room checks are active indoors
                var player = ExpansionSceneCache.GetPlayerObject();
                if (player != null)
                {
                    var fpc = player.GetComponent<FirstPersonController>();
                    if (fpc != null && !fpc.EnableYCheck)
                        fpc.EnableYCheck = true;
                }

                ExpansionCore.DebugInfo("[Belvedere] Restored Manor interior GridManager (CurrentState=NORMAL, EnableRoomColliders) on entry via Room 46.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[Belvedere] EnsureManorInteriorLoadedFromBelvedere error: {ex.Message}");
            }
        }

        private void EnsureRoom46LoadedAndForcedOn(bool forceActivateRoom46, bool restoreManorGrid = true)
        {
            EnsureRoom46ReferencesCached();

            // 1. When stepping indoors into Room 46 / Antechamber (NOT merely peering in from the garden),
            //    restore Manor interior GridManager state & room colliders so proceeding south loads the whole house!
            if (restoreManorGrid)
            {
                EnsureManorInteriorLoadedFromBelvedere();
            }

            // 2. Wake /ROOMS master Culler if disabled while outdoors
            if (_cachedRoomsRoot != null)
            {
                if (!_cachedRoomsRoot.activeSelf)
                    _cachedRoomsRoot.SetActive(true);
                var roomsCuller = _cachedRoomsRoot.GetComponent<Culler>();
                if (roomsCuller != null && roomsCuller.CullingType == CullingState.Forced_off)
                {
                    roomsCuller.CullingType = CullingState.Auto;
                    try { roomsCuller.TurnOn(); } catch { }
                }
            }

            // 3. CRITICAL FIX: GridManager only covers the 5x9 manor grid (Ranks 1..9); when viewing or entering
            //    Room 46 (Rank 10) from Belvedere, GridManager._lastRoomCoordinate is still Entrance Hall (2,0),
            //    so Antechamber's Room/Culler (which owns all _childRenderers & _childLights under /ROOMS/Antechamber/Room 46!)
            //    gets turned OFF every frame unless CullingType == Forced_on + TurnOn()!
            if (_antechamberRoom != null)
            {
                if (!_antechamberRoom.gameObject.activeSelf)
                    _antechamberRoom.gameObject.SetActive(true);

                if (_antechamberRoom.CullingType != CullingState.Forced_on || !_forcingAntechamberOn)
                {
                    _antechamberRoom.CullingType = CullingState.Forced_on;
                    _forcingAntechamberOn = true;
                    try { _antechamberRoom.TurnOn(); } catch { }
                }
                else if (!_antechamberRoom.IsDrawing)
                {
                    try { _antechamberRoom.TurnOn(); } catch { }
                }
            }

            // 4. Activate /ROOMS/Antechamber/Room 46 hierarchy & split out its rotating fireplace once
            if (_vanillaRoom46Go != null && (forceActivateRoom46 || _vanillaRoom46Go.activeSelf))
            {
                if (!_vanillaRoom46Go.activeSelf)
                    _vanillaRoom46Go.SetActive(true);

                Transform r46 = _vanillaRoom46Go.transform;
                EnableChildPath(r46, "_CULLABLE");
                EnableChildPath(r46, "_CULLABLE/_STATIC");
                EnableChildPath(r46, "_CULLABLE/_LIGHTS");
                SyncRoom46WestWindowLights(insideRoom46: restoreManorGrid);
                EnableChildPath(r46, "_CULLABLE/_NONSTATIC");
                EnableChildPath(r46, "_COLLIDERS");
                EnableChildPath(r46, "_GAMEPLAY");

                if (!_fireplaceExtracted)
                    EnsureRoom46FireplaceExtracted();
            }
        }

        private void EnsureRoom46FireplaceExtracted()
        {
            if (_fireplaceExtracted) return;
            EnsureRoom46ReferencesCached();
            if (_vanillaRoom46Go == null) return;

            var staticRoot = _vanillaRoom46Go.transform.Find("_CULLABLE/_STATIC");
            if (staticRoot == null) return;

            try
            {
                // Create the real rotating vertical hinge pivot at Room 46's West fireplace jamb (33.90, 0.00, 108.24)
                _fireplacePivotGo = new GameObject("CotR_Room46_RotatingFireplacePivot");
                _fireplacePivotGo.transform.SetParent(staticRoot, false);
                _fireplacePivotGo.transform.position = FireplacePivotWorldPos;
                _fireplacePivotGo.transform.rotation = Quaternion.identity;

                int extractedMeshes = 0;
                int extractedTris = 0;
                string[] targetNames =
                {
                    "_Combined Mesh [Layer 9 - Cast Receive]",
                    "_Combined Mesh [Layer 9 - Just Receive]",
                    "_Combined Mesh [_NO LIGHT II]"
                };

                for (int t = 0; t < targetNames.Length; t++)
                {
                    var childTf = staticRoot.Find(targetNames[t]);
                    if (childTf == null) continue;
                    var mf = childTf.GetComponent<MeshFilter>();
                    var mr = childTf.GetComponent<MeshRenderer>();
                    if (mf == null || mr == null || mf.sharedMesh == null || !mf.sharedMesh.isReadable) continue;

                    bool liftWallLintel = (t == 0);
                    int trisMoved = SplitFireplaceFromCombinedMesh(mf, mr, _fireplacePivotGo.transform, liftWallLintel);
                    if (trisMoved > 0)
                    {
                        extractedMeshes++;
                        extractedTris += trisMoved;
                    }
                }

                // Attach a solid carved dark-limestone backing slab onto the back of the rotating fireplace
                // so it looks monumental and solid from inside the hearth passage AND when swung open into Room 46!
                if (_cachedFireplaceBackingChunk == null)
                    _cachedFireplaceBackingChunk = BuildFireplaceBackingChunk();
                if (_cachedFireplaceBackingChunk != null)
                {
                    var master = FindNativeMaterial("Bequest__MasterMaterial");
                    var outline = FindNativeMaterial("Outline");
                    var backList = new List<UploadedChunk>(1) { _cachedFireplaceBackingChunk };
                    var backGo = SpawnBundleChildren("FireplaceBackingSlab", backList, _fireplacePivotGo.transform, master, outline);
                    SetLayerRecursive(backGo.transform, 19);
                }

                // Attach clickable fireplace collider directly on the rotating pivot (front face at World Z=107.72,
                // 11cm proud of non-readable COLLIDER 46 at Z=107.83 so crosshair raycasts inside Room 46 hit cleanly!)
                _fireplaceInteractColGo = new GameObject(TagFireplaceDoor);
                _fireplaceInteractColGo.transform.SetParent(_fireplacePivotGo.transform, false);
                _fireplaceInteractColGo.transform.localPosition = new Vector3(1.07f, 0.92f, -0.16f);
                var fpBox = _fireplaceInteractColGo.AddComponent<BoxCollider>();
                fpBox.size = new Vector3(2.14f, 1.82f, 0.72f);
                _fireplaceInteractCol = fpBox;
                RegisterBelvedereInteractable(_fireplaceInteractColGo);

                _fireplaceExtracted = true;
                ApplyFireplacePassagePose(_fireplaceProgress);
                ExpansionCore.DebugInfo($"[Belvedere] Extracted vanilla Room 46 fireplace onto rotating hinge pivot ({extractedMeshes} combined meshes, {extractedTris} tris).");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[Belvedere] Failed to extract Room 46 fireplace: {ex.Message}");
            }
        }

        private static int SplitFireplaceFromCombinedMesh(MeshFilter srcMf, MeshRenderer srcMr, Transform pivotParent, bool liftNorthWallLintel)
        {
            Mesh src = srcMf.sharedMesh;
            Transform srcTf = srcMf.transform;
            var srcVerts = src.vertices;
            int vCount = srcVerts.Length;
            if (vCount == 0) return 0;

            var worldVerts = new Vector3[vCount];
            for (int i = 0; i < vCount; i++)
                worldVerts[i] = srcTf.TransformPoint(srcVerts[i]);

            int subCount = src.subMeshCount;
            var keepSubs = new List<int>[subCount];
            var fpSubs = new List<int>[subCount];
            int totalFpTris = 0;

            for (int s = 0; s < subCount; s++)
            {
                var tris = src.GetTriangles(s);
                var keep = new List<int>(tris.Length);
                var fp = new List<int>(Math.Min(tris.Length, 4096));

                for (int i = 0; i < tris.Length; i += 3)
                {
                    int i0 = tris[i], i1 = tris[i + 1], i2 = tris[i + 2];
                    Vector3 w0 = worldVerts[i0], w1 = worldVerts[i1], w2 = worldVerts[i2];
                    if (IsRoom46FireplaceTri(w0, w1, w2))
                    {
                        fp.Add(i0); fp.Add(i1); fp.Add(i2);
                        totalFpTris++;
                    }
                    else
                    {
                        keep.Add(i0); keep.Add(i1); keep.Add(i2);
                    }
                }
                keepSubs[s] = keep;
                fpSubs[s] = fp;
            }

            if (totalFpTris == 0) return 0;

            // 1. Build Static clone (remaining room geometry, with North wall lintel cleanly lifted from Y=1.51 -> Y=1.85!)
            var staticMesh = Object.Instantiate(src);
            staticMesh.name = src.name + "_CotR_StaticNoFireplace";
            staticMesh.hideFlags = HideFlags.DontUnloadUnusedAsset;

            if (liftNorthWallLintel)
            {
                var modVerts = new Vector3[vCount];
                for (int i = 0; i < vCount; i++)
                {
                    Vector3 w = worldVerts[i];
                    if (Mathf.Abs(w.z - 108.244f) < 0.03f && w.x >= 34.05f && w.x <= 35.90f && w.y >= 1.45f && w.y <= 1.58f)
                    {
                        w.y = 1.85f;
                        modVerts[i] = srcTf.InverseTransformPoint(w);
                    }
                    else
                    {
                        modVerts[i] = srcVerts[i];
                    }
                }
                staticMesh.vertices = modVerts;
            }

            staticMesh.subMeshCount = subCount;
            for (int s = 0; s < subCount; s++)
                staticMesh.SetTriangles(keepSubs[s].ToArray(), s);
            staticMesh.RecalculateBounds();
            srcMf.sharedMesh = staticMesh;

            // 2. Build compacted Rotating Fireplace mesh in pivot-local space (preserving all shader attributes & submeshes!)
            var oldToNew = new int[vCount];
            for (int i = 0; i < vCount; i++) oldToNew[i] = -1;
            var usedOld = new List<int>(4096);
            for (int s = 0; s < subCount; s++)
            {
                var fp = fpSubs[s];
                for (int i = 0; i < fp.Count; i++)
                {
                    int oi = fp[i];
                    if (oldToNew[oi] < 0)
                    {
                        oldToNew[oi] = usedOld.Count;
                        usedOld.Add(oi);
                    }
                }
            }

            int nv = usedOld.Count;
            var fpVerts = new Vector3[nv];
            var srcNormals = src.normals;
            var srcTangents = src.tangents;
            var srcUv = src.uv;
            var srcUv2 = src.uv2;
            var srcColors = src.colors32;

            bool hasNrm = srcNormals != null && srcNormals.Length == vCount;
            bool hasTan = srcTangents != null && srcTangents.Length == vCount;
            bool hasUv  = srcUv != null && srcUv.Length == vCount;
            bool hasUv2 = srcUv2 != null && srcUv2.Length == vCount;
            bool hasCol = srcColors != null && srcColors.Length == vCount;

            var fpNormals  = hasNrm ? new Vector3[nv] : null;
            var fpTangents = hasTan ? new Vector4[nv] : null;
            var fpUv       = hasUv  ? new Vector2[nv] : null;
            var fpUv2      = hasUv2 ? new Vector2[nv] : null;
            var fpColors   = hasCol ? new Color32[nv] : null;

            for (int i = 0; i < nv; i++)
            {
                int oi = usedOld[i];
                Vector3 w = worldVerts[oi];
                // Compress deep firebox rear shell cleanly to Z=108.46 so rotating +102 deg around (33.90, 0, 108.24)
                // leaves 100% of the 1.66m doorway opening (X=34.14..35.80) unobstructed!
                if (w.z > 108.46f) w.z = 108.46f;
                fpVerts[i] = w - FireplacePivotWorldPos;

                if (hasNrm) fpNormals[i]  = srcTf.TransformDirection(srcNormals[oi]);
                if (hasTan) fpTangents[i] = srcTangents[oi];
                if (hasUv)  fpUv[i]       = srcUv[oi];
                if (hasUv2) fpUv2[i]      = srcUv2[oi];
                if (hasCol) fpColors[i]   = srcColors[oi];
            }

            var fpMesh = new Mesh { name = src.name + "_CotR_RotatingFireplace" };
            fpMesh.hideFlags = HideFlags.DontUnloadUnusedAsset;
            if (nv > 65535) fpMesh.indexFormat = IndexFormat.UInt32;
            fpMesh.vertices = fpVerts;
            if (hasNrm) fpMesh.normals = fpNormals;
            if (hasTan) fpMesh.tangents = fpTangents;
            if (hasUv)  fpMesh.uv = fpUv;
            if (hasUv2) fpMesh.uv2 = fpUv2;
            if (hasCol) fpMesh.colors32 = fpColors;

            fpMesh.subMeshCount = subCount;
            for (int s = 0; s < subCount; s++)
            {
                var fp = fpSubs[s];
                var remapped = new int[fp.Count];
                for (int i = 0; i < fp.Count; i++)
                    remapped[i] = oldToNew[fp[i]];
                fpMesh.SetTriangles(remapped, s);
            }
            fpMesh.RecalculateBounds();

            var fpGo = new GameObject(srcMf.gameObject.name + "_FireplacePart");
            fpGo.layer = srcMf.gameObject.layer;
            fpGo.transform.SetParent(pivotParent, false);
            var fpMf = fpGo.AddComponent<MeshFilter>();
            fpMf.sharedMesh = fpMesh;
            var fpMr = fpGo.AddComponent<MeshRenderer>();
            fpMr.sharedMaterials = srcMr.sharedMaterials;
            fpMr.shadowCastingMode = srcMr.shadowCastingMode;
            fpMr.receiveShadows = srcMr.receiveShadows;
            return totalFpTris;
        }

        private static bool IsRoom46FireplaceTri(Vector3 w0, Vector3 w1, Vector3 w2)
        {
            if (w0.x < 33.84f || w0.x > 36.10f || w0.y < -0.05f || w0.y > 1.87f || w0.z < 107.70f || w0.z > 109.10f) return false;
            if (w1.x < 33.84f || w1.x > 36.10f || w1.y < -0.05f || w1.y > 1.87f || w1.z < 107.70f || w1.z > 109.10f) return false;
            if (w2.x < 33.84f || w2.x > 36.10f || w2.y < -0.05f || w2.y > 1.87f || w2.z < 107.70f || w2.z > 109.10f) return false;

            float maxX = Mathf.Max(w0.x, Mathf.Max(w1.x, w2.x));
            float minX = Mathf.Min(w0.x, Mathf.Min(w1.x, w2.x));
            float maxY = Mathf.Max(w0.y, Mathf.Max(w1.y, w2.y));
            // Exclude static flanking vertical wood wall mouldings (X<=33.935 or X>=36.008 at Y<=1.55)
            if ((maxX <= 33.935f || minX >= 36.008f) && maxY <= 1.55f)
                return false;

            return true;
        }

        private static UploadedChunk BuildFireplaceBackingChunk()
        {
            var cb = new ChunkBuilder { Key = "Main" };
            // Solid carved dark-limestone hearth back panel + wrought-iron strap framing in pivot-local space
            // Pivot is at World (33.90, 0.00, 108.24) -> spans X=[0.06..2.08], Y=[0.00..1.83], Z=[0.16..0.24]
            AppendBoxToChunk(cb, "Mat_LimestoneTrim", 0.06f, 2.08f, 0.00f, 1.83f, 0.16f, 0.24f, 0.35f);
            AppendBoxToChunk(cb, "Mat_QuoinSlate",    0.16f, 1.98f, 0.10f, 1.72f, 0.23f, 0.27f, 0.40f);
            AppendBoxToChunk(cb, "Mat_WroughtIron",   0.06f, 1.05f, 0.34f, 0.42f, 0.25f, 0.29f, 0.50f);
            AppendBoxToChunk(cb, "Mat_WroughtIron",   0.06f, 1.05f, 1.42f, 1.50f, 0.25f, 0.29f, 0.50f);
            var raw = FinalizeProceduralChunk(cb, hullThickness: 0.011f);
            return UploadChunk("CotR_Room46_FireplaceBacking", raw);
        }

        private static void SetLayerRecursive(Transform t, int layer)
        {
            if (t == null) return;
            t.gameObject.layer = layer;
            int count = t.childCount;
            for (int i = 0; i < count; i++)
                SetLayerRecursive(t.GetChild(i), layer);
        }

        private void SetFireplacePassageState(bool open, bool animate)
        {
            if (open)
                EnsureRoom46LoadedAndForcedOn(forceActivateRoom46: true);
            EnsureRoom46FireplaceExtracted();

            _fireplaceTargetOpen = open;
            if (!animate)
            {
                _fireplaceAnimActive = false;
                _fireplaceProgress = open ? 1.0f : 0.0f;
                ApplyFireplacePassagePose(_fireplaceProgress);
                return;
            }

            EnsureGateAudioClipsCached();
            _fireplaceAnimActive = true;
            _fireplaceGrindSoundPlayed = false;

            if (_r46DoorAudioSource != null && _cachedBarSlideClip != null)
            {
                _r46DoorAudioSource.PlayOneShot(_cachedBarSlideClip, 0.65f);
                ExpansionAudioService.RecordOneShot(_cachedBarSlideClip, _r46DoorAudioSource.pitch, MixerBus.Gameplay, "3D");
            }
        }

        private void UpdateFireplacePassageAnimation()
        {
            float target = _fireplaceTargetOpen ? 1.0f : 0.0f;
            float speed = 1.0f / FireplaceAnimDur;

            if (!_fireplaceGrindSoundPlayed)
            {
                _fireplaceGrindSoundPlayed = true;
                if (_r46DoorAudioSource != null && _cachedFireplaceGrindClip != null)
                {
                    _r46DoorAudioSource.PlayOneShot(_cachedFireplaceGrindClip, 0.88f);
                    ExpansionAudioService.RecordOneShot(_cachedFireplaceGrindClip, _r46DoorAudioSource.pitch, MixerBus.Gameplay, "3D");
                }
            }

            _fireplaceProgress = Mathf.MoveTowards(_fireplaceProgress, target, Time.deltaTime * speed);
            ApplyFireplacePassagePose(_fireplaceProgress);

            if (Mathf.Abs(_fireplaceProgress - target) < 0.001f)
            {
                _fireplaceProgress = target;
                ApplyFireplacePassagePose(_fireplaceProgress);
                _fireplaceAnimActive = false;
            }
        }

        private void ApplyFireplacePassagePose(float linearProgress)
        {
            float eased = SmoothEaseInOut(Mathf.Clamp01(linearProgress));

            // 1. Swing Room 46's exterior North Rear Double Oak Doors cleanly INWARD (-Z into the 1.41m stone vestibule,
            //    shifting hinge offset slightly inward as the leaf opens so its +-0.067m thickness clears the X=+-0.80m
            //    stone passage walls, baseboard plinths, and Z=9.59m exterior pilasters with zero clipping or z-fighting!)
            float openAngleDeg = R46NorthDoorOpenAngleDeg * eased;
            float sinOpen = Mathf.Sin(openAngleDeg * Mathf.Deg2Rad);
            float hingeInsetX = 0.088f * sinOpen;
            float hingeInsetZ = -0.035f * sinOpen;
            if (_r46NorthDoorWestGo != null)
            {
                _r46NorthDoorWestGo.transform.localPosition = new Vector3(
                    R46NorthDoorWestHingePos.x + hingeInsetX,
                    R46NorthDoorWestHingePos.y,
                    R46NorthDoorWestHingePos.z + hingeInsetZ);
                _r46NorthDoorWestGo.transform.localRotation = Quaternion.Euler(0f, +openAngleDeg, 0f);
            }
            if (_r46NorthDoorEastGo != null)
            {
                _r46NorthDoorEastGo.transform.localPosition = new Vector3(
                    R46NorthDoorEastHingePos.x - hingeInsetX,
                    R46NorthDoorEastHingePos.y,
                    R46NorthDoorEastHingePos.z + hingeInsetZ);
                _r46NorthDoorEastGo.transform.localRotation = Quaternion.Euler(0f, -openAngleDeg, 0f);
            }

            // 2. Rotate vanilla Room 46's stone & wrought-iron fireplace inward (-Z into Room 46) around West jamb pivot!
            if (_fireplacePivotGo != null)
                _fireplacePivotGo.transform.rotation = Quaternion.Euler(0f, +FireplaceOpenAngleDeg * eased, 0f);

            // 3. Release doorway blocker & exterior closed-door click collider once well underway (> 45% open)
            //    or permanently if Belvedere is already unlocked!
            bool passable = linearProgress >= 0.45f || IsBelvedereUnlocked;
            if (_r46PassageBlockerColGo != null && _r46PassageBlockerColGo.activeSelf == passable)
                _r46PassageBlockerColGo.SetActive(!passable);
            bool hideDoorClick = passable || _fireplaceTargetOpen;
            if (_r46NorthDoorInteractGo != null && _r46NorthDoorInteractGo.activeSelf == hideDoorClick)
                _r46NorthDoorInteractGo.SetActive(!hideDoorClick);
            if (_r46LeverInteractGo != null && _r46LeverInteractGo.activeSelf == hideDoorClick)
                _r46LeverInteractGo.SetActive(!hideDoorClick);
        }

        // --------------------------------------------------------------------
        // Rank 9 Tunnel Walkout Sync, Belvedere Audio & Terrain Bypass
        // --------------------------------------------------------------------
        private void CheckCornerTunnelWalkout()
        {
            // Keep Rank 9 Tunnel passages (A9/B9/D9/E9) in sync with newly drafted Tunnels & Orange Mora-Jai state
            SyncRank9TunnelPassages(immediate: false);

            var player = ExpansionSceneCache.GetPlayerTransform();
            if (player == null) return;

            Vector3 p = player.position;
            _inBelvedere = p.y > -2.0f && p.z >= 99.6f && p.z <= 121.5f && p.x >= 9.0f && p.x <= 61.0f &&
                             !(p.x >= 30.2f && p.x <= 39.8f && p.z >= 99.6f && p.z <= 109.6f); // exclude Room 46 interior

            // Belvedere ambient wind fade + Mary's Corarica Letter duck + zone music trigger
            if (_gardenWindAudio != null)
            {
                float targetVol = _inBelvedere
                    ? (NativeDocumentHelper.IsDocumentOpen() ? _gardenWindBaseVol * 0.45f : _gardenWindBaseVol)
                    : 0f;
                if (targetVol > 0.001f && _gardenWindAudio.clip != null && !_gardenWindAudio.isPlaying)
                    _gardenWindAudio.Play();
                _gardenWindAudio.volume = Mathf.MoveTowards(_gardenWindAudio.volume, targetVol, Time.unscaledDeltaTime * 0.25f);
                if (targetVol <= 0.001f && _gardenWindAudio.volume <= 0.001f && _gardenWindAudio.isPlaying)
                    _gardenWindAudio.Stop();
            }

            if (_inBelvedere && !_wasInBelvedere)
            {
                if (WeatherAndGroundsController.ActiveWeatherColor == MoraJaiColor.Yellow &&
                    _moonShardVisible && !_starsUnseenTriggeredToday)
                {
                    _starsUnseenTriggeredToday = true;
                    if (ExpansionAudioService.PlayVanillaGroup("The Stars Unseen", fadeIn: 6.0f, oncePerDay: true))
                    {
                        _activeBelvedereMusicGroup = "The Stars Unseen";
                        ExpansionAudioService.SetEvolvingLevel("The Stars Unseen", 1);
                    }
                }
                else if (!_belvedereMusicTriggeredToday)
                {
                    _belvedereMusicTriggeredToday = true;
                    if (ExpansionAudioService.PlayVanillaGroup("Bequest Ambience", fadeIn: 10.0f, oncePerDay: true))
                        _activeBelvedereMusicGroup = "Bequest Ambience";
                }
            }
            else if (!_inBelvedere && _wasInBelvedere && !string.IsNullOrEmpty(_activeBelvedereMusicGroup))
            {
                var tm = ExpansionAudioService.GetTrackManager();
                if (tm != null && tm.IsGroupPlaying(_activeBelvedereMusicGroup))
                    ExpansionAudioService.FadeGroup(_activeBelvedereMusicGroup, 0f, 5.0f, play: false);
                _activeBelvedereMusicGroup = null;
            }
            _wasInBelvedere = _inBelvedere;
        }

        private void UpdateTerrainWallBypass()
        {
            if (_cachedPlayerCc == null)
            {
                var player = ExpansionSceneCache.GetPlayerObject();
                if (player != null) _cachedPlayerCc = player.GetComponent<CharacterController>();
                if (_cachedPlayerCc == null) return;
            }

            Vector3 p = _cachedPlayerCc.transform.position;

            // 1. Unified East/Belvedere bypass for non-readable THE Terrain Main COLLIDER
            //    (Extends south to Z=97.8 so players walking straight out of Rank 9 Tunnels cross Z=99..100 effortlessly!)
            if (_terrainMainCollider != null)
            {
                bool inZone = (p.y > -3.4f) && (
                    (p.x >= 66.5f && p.x <= 72.1f && p.z >= -1.0f && p.z <= 22.0f) ||
                    (p.x >= 60.0f && p.x <= 75.0f && p.z >= 20.5f && p.z <= 109.0f) ||
                    (p.x >= 8.5f && p.x <= 61.5f && p.z >= 97.8f && p.z <= 122.0f));
                if (inZone != _ignoringTerrainWall)
                {
                    _ignoringTerrainWall = inZone;
                    Physics.IgnoreCollision(_cachedPlayerCc, _terrainMainCollider, inZone);
                }
            }

            // 2. Surgical bypass for non-readable Room 46 WALL COLIDER (COLLIDER 46) strictly inside the open fireplace passage
            //    (solid custom stone passage side walls at X=34.22 & X=35.78 prevent clipping into Room 46's side walls!)
            if (_room46WallCollider != null)
            {
                bool bypassWall = _fireplaceProgress >= 0.45f &&
                                  p.y >= -0.5f && p.y <= 3.0f &&
                                  p.x >= 33.7f && p.x <= 36.3f &&
                                  p.z >= 106.5f && p.z <= 110.2f;
                if (bypassWall != _ignoringRoom46Wall)
                {
                    _ignoringRoom46Wall = bypassWall;
                    Physics.IgnoreCollision(_cachedPlayerCc, _room46WallCollider, bypassWall);
                }
            }

            // 3. Never trap or shove the player while the fireplace is actively rotating!
            if (_fireplaceInteractCol != null)
            {
                bool ignoreFp = _fireplaceAnimActive;
                if (ignoreFp != _ignoringFireplaceCol)
                {
                    _ignoringFireplaceCol = ignoreFp;
                    Physics.IgnoreCollision(_cachedPlayerCc, _fireplaceInteractCol, ignoreFp);
                }
            }
        }

        private void UpdateRoom46AndUndergroundVisibility()
        {
            if (_root == null) return;
            var player = ExpansionSceneCache.GetPlayerTransform();
            if (player == null) return;

            Vector3 p = player.position;

            // 1. Hide Belvedere & its -19.5m retaining bastion skirt while underground (Inner Sanctum at Y=-14.08, Reservoir, Orindian B2)
            //    (Overlook Cavern visibility is managed centrally by ExteriorVisibilityCoordinator!)
            bool underground = p.y < -5.5f;
            if (_root.activeSelf == underground)
            {
                _root.SetActive(!underground);
                // Re-apply vanilla lever pose on reactivation because Unity resets Animator states when a GameObject re-enables!
                if (!underground && _vanillaLeverAttached)
                    SyncVanillaLeverPose(down: IsBelvedereUnlocked || _fireplaceTargetOpen, animate: false);
            }
            if (underground)
            {
                SetAntechamberUpperHiddenForBelvedere(false);
                SyncRoom46WestWindowLights(false);
                ReleaseForcedAntechamberCulling();
                ReleaseAllForcedRank9Tunnels();
                return;
            }

            // 2. Keep Room 46 + Antechamber graphics & lights Forced_on whenever the player is inside Room 46
            //    OR anywhere in the Belvedere (so peering through Room 46's West & East windows always shows
            //    Room 46's real lit interior instead of empty space!).
            //    Only restore Manor GridManager & room colliders once the player steps inside Room 46 proper
            //    (or crosses into Antechamber from Room 46), resetting the entry latch once back outdoors!
            bool insideRoom46Interior = p.y >= -1.5f && p.y <= 5.5f &&
                                        p.x >= 30.0f && p.x <= 40.0f &&
                                        p.z >= 99.6f && p.z <= 109.65f;
            bool inBelvedereView = p.y >= -2.0f && p.y <= 8.5f &&
                                     p.x >= 9.0f && p.x <= 61.0f &&
                                     p.z >= 99.6f && p.z <= 122.5f;
            bool inAntechamberSeam = _forcingAntechamberOn &&
                                     p.y >= -1.5f && p.y <= 5.5f &&
                                     p.x >= 30.0f && p.x <= 40.0f &&
                                     p.z >= 90.0f && p.z < 99.6f;

            // Reset the manor-entry latch once back outside Room 46 & Tunnel thresholds so every re-entry restores room colliders
            if (p.z >= 109.8f && _manorInteriorRestoredOnEntry)
                _manorInteriorRestoredOnEntry = false;

            // 2a. Keep any OPEN Rank 9 Tunnel passage forced ON while in Belvedere view (so looking back South
            //     through open Gatehouse / Rear Wall oak doors shows the real lit Tunnel interior, never skybox void!)
            //     and restore Manor GridManager & room colliders whenever re-entering the Manor through an open Tunnel!
            for (int i = 0; i < _tunnelSlots.Length; i++)
            {
                var s = _tunnelSlots[i];
                if (s.TunnelRoomComp == null)
                {
                    s.ForcingTunnelOn = false;
                    continue;
                }

                float worldSlotX = BelvedereOrigin.x + s.LocalCenterX;
                bool nearOpenTunnel = s.PassageOpen && p.y >= -2.5f && p.y <= 7.0f &&
                                      ((inBelvedereView) ||
                                       (Mathf.Abs(p.x - worldSlotX) <= 3.2f && p.z >= 96.0f && p.z <= 106.0f));
                bool reenteringManorViaTunnel = s.PassageOpen && p.y >= -2.5f && p.y <= 5.5f &&
                                                Mathf.Abs(p.x - worldSlotX) <= 2.4f && p.z >= 95.5f && p.z < 100.2f;

                if (reenteringManorViaTunnel)
                {
                    EnsureManorInteriorLoadedFromBelvedere();
                }

                if (nearOpenTunnel)
                {
                    if (_cachedRoomsRoot != null && !_cachedRoomsRoot.activeSelf)
                        _cachedRoomsRoot.SetActive(true);
                    if (s.TunnelRoomComp.CullingType != CullingState.Forced_on || !s.ForcingTunnelOn)
                    {
                        s.TunnelRoomComp.CullingType = CullingState.Forced_on;
                        s.ForcingTunnelOn = true;
                        try { s.TunnelRoomComp.TurnOn(); } catch { }
                    }
                    else if (!s.TunnelRoomComp.IsDrawing)
                    {
                        try { s.TunnelRoomComp.TurnOn(); } catch { }
                    }
                }
                else if (s.ForcingTunnelOn)
                {
                    s.ForcingTunnelOn = false;
                    if (s.TunnelRoomComp.CullingType == CullingState.Forced_on)
                    {
                        s.TunnelRoomComp.CullingType = CullingState.Auto;
                        try { s.TunnelRoomComp.AutoBehaviour(); } catch { }
                    }
                }
            }

            if (insideRoom46Interior)
            {
                EnsureRoom46LoadedAndForcedOn(forceActivateRoom46: true, restoreManorGrid: true);
            }
            else if (inAntechamberSeam)
            {
                // Entering Antechamber south from Room 46: ensure Manor GridManager & room colliders are active,
                // and keep Antechamber Forced_on ONLY until GridManager officially registers Antechamber as LastRoom!
                EnsureManorInteriorLoadedFromBelvedere();
                var gm = GridManager.Instance;
                if (gm != null && _antechamberRoom != null && gm.LastRoom == _antechamberRoom)
                    ReleaseForcedAntechamberCulling();
            }
            else if (inBelvedereView)
            {
                EnsureRoom46LoadedAndForcedOn(forceActivateRoom46: true, restoreManorGrid: false);
            }
            else if (_forcingAntechamberOn)
            {
                ReleaseForcedAntechamberCulling();
            }

            // Always gate Room 46's exterior-mounted West-window lights so they only show while inside Room 46
            SyncRoom46WestWindowLights(insideRoom46Interior);

            // 2b. Belvedere Permanent Unlock Benefit:
            //     "Unlocks all Antechamber doors when Room 46 is reached."
            //     Triggers cleanly once per day the moment the player steps inside Room 46 proper
            //     (whether arriving via the Belvedere rotating fireplace OR the normal Antechamber North Door!).
            if (!_antechamberDoorsUnlockedToday &&
                PermanentUnlockManager.IsUnlocked(BelvedereUnlockId) &&
                !PermanentUnlockManager.IsSequenceRunning)
            {
                bool enteredRoom46Proper = p.y >= -1.5f && p.y <= 5.5f &&
                                           p.x >= 30.2f && p.x <= 39.8f &&
                                           p.z >= 100.0f && p.z <= 108.6f;
                if (!enteredRoom46Proper)
                {
                    string curRoom = ExpansionSceneCache.GetCurrentRoomName();
                    enteredRoom46Proper = string.Equals(curRoom, "Room 46", StringComparison.OrdinalIgnoreCase);
                }

                if (enteredRoom46Proper)
                    UnlockAllAntechamberDoorsOnRoom46Reached();
            }

            // 3. Hide ONLY the protruding Room 46 exterior shell (`Room46Wing`) once inside Room 46 proper (Z <= 108.75)
            //    OR while Antechamber's overhead cutscene camera (`Ante Chamber Camera` at Y=8.4) is active,
            //    so looking out Room 46's vanilla East/West windows shows the unobstructed Belvedere & Rank 9 wings
            //    AND Room 46's saddle roof never blocks the overhead Antechamber door-opening cutscene!
            bool anteCamActive = _antechamberCameraGo != null && _antechamberCameraGo.activeInHierarchy;

            // Hide Antechamber's own 8.8m-tall room/skylight shell while forcing /ROOMS/Antechamber ON strictly
            // for outdoor Belvedere viewing (so Room 46's lit interior stays visible through its windows while
            // Antechamber's tall skylight never pokes out above Rank9ManorRoof!).
            // Keep Antechamber visible when standing right at the open Room 46 North doorway threshold (where
            // Room46Wing's 5.28..8.25m roof completely occludes Antechamber's skylight) so looking South through
            // Room 46 toward the Antechamber North Door never exposes skybox void beneath/around the door!
            bool lookingIntoRoom46Doorway = (_fireplaceProgress > 0.05f || IsBelvedereUnlocked) &&
                                            p.y >= -1.5f && p.y <= 3.5f &&
                                            p.x >= 32.2f && p.x <= 37.8f &&
                                            p.z >= 109.65f && p.z <= 113.5f;
            bool hideAntechamberUpper = !anteCamActive && inBelvedereView && !insideRoom46Interior && !inAntechamberSeam && !lookingIntoRoom46Doorway;
            SetAntechamberUpperHiddenForBelvedere(hideAntechamberUpper);

            if (_room46WingGo != null)
            {
                bool hideExteriorShell = anteCamActive ||
                                         (p.y >= -1.0f && p.y <= 5.5f &&
                                          p.x >= 30.2f && p.x <= 39.8f &&
                                          p.z >= 99.6f && p.z <= 108.75f);
                if (_room46WingGo.activeSelf == hideExteriorShell)
                    _room46WingGo.SetActive(!hideExteriorShell);
            }

            // 4. Hide the Rank 9 central exterior roof & upper eave slab (World Z=[91.8..100.0], Y=[4.15..6.80])
            //    whenever the player is inside Rank 9 of the Manor (e.g. climbing Clock Tower in A9/B9/D9/E9)
            //    OR while `Ante Chamber Camera` (Y=8.4 looking straight down into Antechamber) is active,
            //    so it never clips through staircases, ceilings, or the Antechamber door-opening cutscene!
            if (_rank9RoofGo != null)
            {
                bool hideRank9Roof = anteCamActive ||
                                     (p.y >= -1.0f &&
                                      p.x >= 9.5f && p.x <= 60.5f &&
                                      p.z >= 88.5f && p.z <= 99.85f);
                if (_rank9RoofGo.activeSelf == hideRank9Roof)
                    _rank9RoofGo.SetActive(!hideRank9Roof);
            }
        }

        private void SetAntechamberUpperHiddenForBelvedere(bool hide)
        {
            if (hide)
            {
                if (_antechamberStaticGo != null && _antechamberStaticGo.activeSelf)
                    _antechamberStaticGo.SetActive(false);
                if (_antechamberLightsGo != null && _antechamberLightsGo.activeSelf)
                    _antechamberLightsGo.SetActive(false);
                if (_antechamberTopSpotGo != null && _antechamberTopSpotGo.activeSelf)
                    _antechamberTopSpotGo.SetActive(false);
                _hidAntechamberUpperForBelvedere = true;
            }
            else if (_hidAntechamberUpperForBelvedere)
            {
                if (_antechamberStaticGo != null && !_antechamberStaticGo.activeSelf)
                    _antechamberStaticGo.SetActive(true);
                if (_antechamberLightsGo != null && !_antechamberLightsGo.activeSelf)
                    _antechamberLightsGo.SetActive(true);
                if (_antechamberTopSpotGo != null && !_antechamberTopSpotGo.activeSelf)
                    _antechamberTopSpotGo.SetActive(true);
                _hidAntechamberUpperForBelvedere = false;
            }
        }

        private void ReleaseForcedAntechamberCulling()
        {
            SetAntechamberUpperHiddenForBelvedere(false);
            if (!_forcingAntechamberOn) return;
            _forcingAntechamberOn = false;
            if (_antechamberRoom != null && _antechamberRoom.CullingType == CullingState.Forced_on)
            {
                _antechamberRoom.CullingType = CullingState.Auto;
                try { _antechamberRoom.AutoBehaviour(); } catch { }
            }
        }

        private void ReleaseAllForcedRank9Tunnels()
        {
            for (int i = 0; i < _tunnelSlots.Length; i++)
            {
                var s = _tunnelSlots[i];
                if (!s.ForcingTunnelOn) continue;
                s.ForcingTunnelOn = false;
                if (s.TunnelRoomComp != null && s.TunnelRoomComp.CullingType == CullingState.Forced_on)
                {
                    s.TunnelRoomComp.CullingType = CullingState.Auto;
                    try { s.TunnelRoomComp.AutoBehaviour(); } catch { }
                }
            }
        }

    }
}
