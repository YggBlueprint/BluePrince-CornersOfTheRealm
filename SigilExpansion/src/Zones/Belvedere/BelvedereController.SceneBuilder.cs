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
        // Scene Assembly, Colliders & Unity Forward Lighting
        // --------------------------------------------------------------------
        private void BuildBelvedereIfReady()
        {
            var groundData = TryGetUploadedBundle(ObjGround);
            var room46Data = TryGetUploadedBundle(ObjRoom46);
            var gazeboData = TryGetUploadedBundle(ObjGazebo);
            var propsData = TryGetUploadedBundle(ObjProps);
            if (groundData == null || room46Data == null || gazeboData == null || propsData == null)
                return;

            var master = FindNativeMaterial("Bequest__MasterMaterial");
            var outline = FindNativeMaterial("Outline");

            _root = new GameObject("CotR_Belvedere");
            _root.transform.position = BelvedereOrigin;
            _root.transform.rotation = Quaternion.identity;

            _groundGo = SpawnBundleChildren("Ground", groundData, _root.transform, master, outline);
            _room46Go = SpawnBundleChildren("Room46Exterior", room46Data, _root.transform, master, outline);
            _gazeboGo = SpawnBundleChildren("MoonDialGazebo", gazeboData, _root.transform, master, outline);
            _propsGo  = SpawnBundleChildren("ParterresAndProps", propsData, _root.transform, master, outline);

            // Bind toggleable Rank 9 roof, Room 46 & Rank 9 Tunnel passage sub-objects before runtime patches
            _room46WingGo = FindDirectChild(_room46Go, "Room46Wing");
            _rank9RoofGo = FindDirectChild(_room46Go, "Rank9ManorRoof");
            BindRank9TunnelVisualSubObjects(_room46Go);

            // Runtime architectural patches (seals Rank 9 <-> A9/E9 wall void gap & upgrades flat black tunnel arches to arched iron-bound oak doors)
            BuildRuntimeArchitecturePatches(_root.transform, _room46Go, room46Data, master, outline);

            // Hide the legacy custom Gazebo_MaryLetter_* OBJ chunk and spawn a cloned vanilla Red Letter 3D
            // envelope recolored Mt. Holly Blue flush on the wrought-iron Gazebo table ("CotR_Belvedere_MaryLetter - doc").
            var legacyMaryObj = FindDirectChild(_gazeboGo, MaryLetterDocName);
            if (legacyMaryObj != null)
            {
                legacyMaryObj.name = "Legacy_MaryLetterObj_Hidden";
                legacyMaryObj.SetActive(false);
            }
            _maryLetterDocAnchor = SpawnGazeboBlueLetterProp(_root.transform);

            TryAttachSnowOverlay();
            TrySpawnVanillaBotanicalPack();
            SpawnGardenSongbirds(_root.transform);
            TryAttachRoom46NorthDoors();
            TryAttachTunnelArchDoors();
            TryAttachVanillaHearthLever();
            TryAttachEastNorthConnector();
            SyncRedChallengeArchwaySentinel();

            // Bind remaining toggleable sub-objects created by SplitObjectNames
            _waterGo = FindDirectChild(_groundGo, "Reflecting_Basins_Water");
            _moonShardCrystalGo = FindDirectChild(_gazeboGo, "Gazebo_Lunar_Crystal");
            _wildflowersGo = FindDirectChild(_propsGo, "Parterres_Wildflower_Accents");
            _digBedEarthGo = FindDirectChild(_propsGo, "E11_Shovel_DigBed_Earth");
            _digBedEarthOutlineGo = _digBedEarthGo != null ? FindDirectChild(_digBedEarthGo, "OUT_Mesh") : null;
            BuildDigBedDugHole(_root.transform, master);

            if (_moonShardCrystalGo != null)
                _moonShardCrystalGo.SetActive(_moonShardVisible);

            BuildGardenCollidersAndInteractables(_root.transform);
            BuildWestBenchAllowanceToken(_root.transform);
            BuildGardenLighting(_root.transform);
            BuildPondWaterTableInscription(_root.transform);
            SyncRank9TunnelPassages(immediate: true);
            ApplyWeatherVisuals();
            MaintainPlaceholdersAndExterior();
            UpdateRoom46AndUndergroundVisibility();

            ExpansionCore.DebugInfo("[Belvedere] Assembled live 2x5 Belvedere behind Room 46 at (35, 0, 100).");
        }

        private void BuildRuntimeArchitecturePatches(Transform parent, GameObject room46Go, List<UploadedChunk> room46Data, Material master, Material outline)
        {
            // 1. Seal the 0.95m vertical void gap between Rank 9 rear masonry (X=+-16.0 in pre-reexport OBJ)
            //    and A9/E9 Gatehouses (X=+-16.95), auto-skipping if a re-exported OBJ already bridges X=+-17.15!
            if (NeedsRank9WallGapSeal(room46Data))
            {
                if (_cachedWallGapSealChunk == null)
                    _cachedWallGapSealChunk = BuildWallGapSealChunk();
                if (_cachedWallGapSealChunk != null)
                {
                    var list = new List<UploadedChunk>(1) { _cachedWallGapSealChunk };
                    SpawnBundleChildren("Rank9_WallGapSeal", list, parent, master, outline);
                }

                // Upper eave band closure (Z=[-8.0..0.0], Y=[4.15..4.55]) parented under _rank9RoofGo
                // so it hides cleanly alongside the Rank 9 central roof whenever the player is inside Rank 9 (e.g. Clock Tower A9/B9/D9/E9)!
                if (_cachedWallGapEaveSealChunk == null)
                    _cachedWallGapEaveSealChunk = BuildWallGapEaveSealChunk();
                if (_cachedWallGapEaveSealChunk != null)
                {
                    var eaveParent = _rank9RoofGo != null ? _rank9RoofGo.transform : parent;
                    var list = new List<UploadedChunk>(1) { _cachedWallGapEaveSealChunk };
                    SpawnBundleChildren("Rank9_WallGapEaveSeal", list, eaveParent, master, outline);
                }
            }

            // 2. Replace flat pitch-black Rank9_TunnelDark arch cutouts with recessed arched iron-bound oak double doors
            var tunnelDark = FindDirectChild(room46Go, "Rank9_TunnelDark");
            if (tunnelDark != null)
            {
                tunnelDark.SetActive(false);
                if (_cachedTunnelOakDoorsChunk == null)
                    _cachedTunnelOakDoorsChunk = BuildTunnelOakDoorsChunk();
                if (_cachedTunnelOakDoorsChunk != null)
                {
                    var list = new List<UploadedChunk>(1) { _cachedTunnelOakDoorsChunk };
                    SpawnBundleChildren("A9E9_TunnelOakDoors", list, parent, master, outline);
                }
            }
        }

        private static bool NeedsRank9WallGapSeal(List<UploadedChunk> room46Data)
        {
            if (room46Data == null) return false;
            for (int c = 0; c < room46Data.Count; c++)
            {
                var ch = room46Data[c];
                if (ch == null || !string.Equals(ch.ObjectKey, "Main", StringComparison.OrdinalIgnoreCase) || ch.MainMesh == null || ch.Groups == null)
                    continue;
                int limestoneSub = -1;
                for (int g = 0; g < ch.Groups.Count; g++)
                {
                    if (string.Equals(ch.Groups[g], "Mat_Limestone", StringComparison.OrdinalIgnoreCase))
                    {
                        limestoneSub = g;
                        break;
                    }
                }
                if (limestoneSub < 0) continue;
                var verts = ch.MainMesh.vertices;
                var tris = ch.MainMesh.GetTriangles(limestoneSub);
                for (int i = 0; i + 2 < tris.Length; i += 3)
                {
                    Vector3 v0 = verts[tris[i]];
                    Vector3 v1 = verts[tris[i + 1]];
                    Vector3 v2 = verts[tris[i + 2]];
                    float minAbsX = Math.Min(Math.Abs(v0.x), Math.Min(Math.Abs(v1.x), Math.Abs(v2.x)));
                    float maxAbsX = Math.Max(Math.Abs(v0.x), Math.Max(Math.Abs(v1.x), Math.Abs(v2.x)));
                    float minY = Math.Min(v0.y, Math.Min(v1.y, v2.y));
                    float maxY = Math.Max(v0.y, Math.Max(v1.y, v2.y));
                    float minZ = Math.Min(v0.z, Math.Min(v1.z, v2.z));
                    float maxZ = Math.Max(v0.z, Math.Max(v1.z, v2.z));
                    // Only skip if Mat_Limestone masonry itself actually bridges across the X=+-16.0..16.95 gap at wall height!
                    // (Avoids false positives from Rank9_Trim A9/E9 Gatehouse archway trim vertices at X=+-17.16!)
                    if (minAbsX <= 16.15f && maxAbsX >= 16.85f && maxY >= 1.50f && minY <= 3.50f && maxZ >= -0.25f && minZ <= 0.15f)
                        return false;
                }
            }
            return true;
        }

        private static bool NeedsOrindianStairCliffExtension(List<UploadedChunk> plinthData)
        {
            if (plinthData == null) return false;
            for (int c = 0; c < plinthData.Count; c++)
            {
                var ch = plinthData[c];
                // Only inspect the visible exterior "Main" mound chunk — never the hidden OverlookVanillaCavern interior shell!
                if (ch == null || !string.Equals(ch.ObjectKey, "Main", StringComparison.OrdinalIgnoreCase) || ch.MainMesh == null)
                    continue;
                var verts = ch.MainMesh.vertices;
                for (int i = 0; i < verts.Length; i++)
                {
                    Vector3 v = verts[i];
                    if (v.x >= 47.0f && v.z >= 4.50f && v.y >= 1.15f)
                        return false; // Re-exported Blender OBJ already includes NE stair cliff & rubble-grounding crags!
                }
            }
            return true;
        }

        private static UploadedChunk BuildOrindianStairCliffExtensionChunk()
        {
            var cb = new ChunkBuilder { Key = "Main" };
            // 1. Sculpted faceted basalt crags grounding the cantilevered North-East STONE WORK platform & staircase
            //    (local X[40.0..51.0], local Z[+0.8..+7.3] -> World X[75.0..86.0], World Z[100.8..107.3]),
            //    stepped strictly beneath verified STONE WORK undersides and plunging to Y=-15.5m.
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 43.2f,  -3.5f, 1.8f, 3.2f, 5.6f, 2.2f, 741, 38.0f,  1.66f);
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 44.8f,  -3.8f, 3.8f, 2.8f, 5.6f, 2.0f, 742, 38.0f,  1.12f, 46.8f);
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 48.8f,  -3.8f, 1.4f, 3.0f, 5.4f, 2.2f, 743, 38.0f,  0.54f);
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 48.5f,  -4.0f, 3.6f, 2.8f, 5.4f, 2.0f, 744, 38.0f,  0.76f);
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 46.0f,  -4.2f, 5.2f, 2.6f, 5.4f, 1.9f, 745, 38.0f,  0.55f);
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 48.5f,  -4.4f, 5.7f, 2.8f, 5.4f, 2.0f, 746, 38.0f,  0.04f);
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 49.4f,  -4.6f, 6.9f, 2.5f, 5.4f, 1.7f, 747, 48.4f,  0.48f);
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 44.4f, -10.2f, 2.8f, 3.6f, 6.4f, 2.8f, 748, 38.0f, -1.20f);
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 48.4f, -10.2f, 2.8f, 3.6f, 6.4f, 2.8f, 749, 38.0f, -1.20f);
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 47.6f, -10.5f, 6.0f, 3.8f, 6.4f, 2.8f, 750, 38.0f, -1.50f);
            // 2. North-East rubble-block escarpment shelf grounding all 7 vanilla NE STONE WORK rubble blocks
            //    (local X[47.3..51.0], Z[-0.2..7.1], Y_base=0.58..1.06; strictly minX>=46.6 so zero stair tread pokes!)
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 49.2f,  -3.0f,  0.8f, 3.4f, 5.0f, 2.6f, 758, 46.8f,  1.28f, 53.0f);
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 49.4f,  -3.0f,  3.2f, 3.4f, 5.0f, 2.6f, 759, 46.8f,  1.28f, 53.0f);
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 48.8f,  -3.0f,  5.6f, 3.4f, 5.0f, 2.8f, 760, 46.6f,  1.24f, 53.0f);
            // 3. West Overlook ledge seal grounding the 4 West STONE WORK rubble blocks (local X[30.7..34.1], Z[-9.0..-0.8])
            //    and closing the horizontal void slot looking West from the Overlook platform (strictly X>=28.9, clear of tunnel & stairs!)
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 32.0f,  -1.2f, -7.8f, 2.8f, 3.8f, 2.6f, 751, 29.0f,  1.45f, 34.4f);
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 31.6f,  -1.2f, -5.2f, 2.8f, 3.8f, 2.6f, 752, 29.0f,  1.45f, 34.2f);
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 31.6f,  -1.0f, -2.2f, 3.0f, 4.0f, 2.8f, 753, 29.0f,  1.52f, 34.4f);
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 30.4f,   0.4f, -3.8f, 2.4f, 2.6f, 3.2f, 756, 28.9f,  2.35f, 32.2f);
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 30.2f,   0.4f, -6.8f, 2.4f, 2.6f, 2.8f, 757, 28.9f,  2.35f, 32.0f);
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 34.6f,  -1.8f, -5.0f, 2.8f, 3.4f, 4.4f, 754, 31.8f,  0.56f, 37.5f);
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 34.8f,  -1.8f, -1.2f, 2.8f, 3.4f, 2.8f, 755, 31.8f,  0.56f, 38.0f);
            var raw = FinalizeProceduralChunk(cb, hullThickness: 0.015f);
            return UploadChunk("CotR_Belvedere_OrindianStairCliffExt", raw);
        }

        private static UploadedChunk BuildSEGateSouthGapSealChunk()
        {
            var cb = new ChunkBuilder { Key = "Main" };
            // Dressed limestone cheek-pier bridging the 35cm vertical gap between the E9 Gatehouse east wall
            // (local X=24.65) and the SE Gate south flank fence (local X=25.00) at Z[1.56..2.12], with a clean
            // recessed bar-pocket at Y[1.05..1.31], X[24.74..25.00] so the sliding iron bar (X=24.83, Y=1.18)
            // glides unobstructed while SEGate_BarKeepersBrass (Z=2.11..2.23) mounts flush against solid stone.
            AppendBoxToChunk(cb, "Mat_LimestoneTrim", 24.58f, 25.01f, -0.02f, 1.05f, 1.56f, 2.11f, 0.35f);
            AppendBoxToChunk(cb, "Mat_LimestoneTrim", 24.58f, 25.01f,  1.31f, 3.22f, 1.56f, 2.11f, 0.35f);
            AppendBoxToChunk(cb, "Mat_LimestoneTrim", 24.58f, 24.72f,  1.05f, 1.31f, 1.56f, 2.11f, 0.35f);
            AppendBoxToChunk(cb, "Mat_LimestoneTrim", 24.56f, 25.05f,  3.22f, 3.34f, 1.52f, 2.15f, 0.35f);
            var raw = FinalizeProceduralChunk(cb, hullThickness: 0.012f);
            return UploadChunk("CotR_Belvedere_SEGateSouthGapSeal", raw);
        }

        private static UploadedChunk BuildRiverCutCliffMaskChunk()
        {
            var cb = new ChunkBuilder { Key = "Main" };
            // Grounded low-poly angular dark-slate shoreline cliff buttresses matching the adjacent vanilla
            // `orindian view` gorge rocks (cool charcoal-slate RGB~(45,55,68) with crisp 0.10m distance-scaled
            // Mt. Holly ink outline). Hugs the exact 90-deg vertical green box skirt of
            // `orindian view - OUTDOORS - Cast Recieve` (Local X=31.57, Y=-24.39..-72.75, Z=26.32..59.08),
            // plunging deeply below the river surface (Y=-37m) while capping smoothly beneath the pine tree
            // trunks so ZERO vertical green box edge shows and ZERO round boulders perch atop the grass.
            AppendAngularGorgeCragToChunk(cb, "Mat_GorgeCliffRock", 28.4f, -27.2f, 44.5f, 3.6f, 6.2f, 4.4f, 781, minX: 26.2f, maxY: -20.8f, slopeRisePerX: 0.28f);
            AppendAngularGorgeCragToChunk(cb, "Mat_GorgeCliffRock", 30.6f, -28.4f, 50.8f, 3.8f, 6.8f, 4.8f, 782, minX: 27.6f, maxY: -22.2f, slopeRisePerX: 0.30f);
            AppendAngularGorgeCragToChunk(cb, "Mat_GorgeCliffRock", 32.0f, -29.6f, 56.6f, 3.8f, 7.2f, 4.6f, 783, minX: 28.6f, maxY: -23.5f, slopeRisePerX: 0.28f);
            AppendAngularGorgeCragToChunk(cb, "Mat_GorgeCliffRock", 32.4f, -30.8f, 60.4f, 3.5f, 7.4f, 3.8f, 784, minX: 29.2f, maxY: -24.1f, slopeRisePerX: 0.26f);
            var raw = FinalizeProceduralChunk(cb, hullThickness: 0.10f);
            return UploadChunk("CotR_Belvedere_RiverCutCliffMask", raw);
        }

        private static UploadedChunk BuildNEHeadlandCliffChunk()
        {
            var cb = new ChunkBuilder { Key = "Main" };
            // Grounded alpine dark-slate cliff promontory anchoring vanilla `Alternate Views/BAKES/NOLIGHT`
            // background headland cards (`TREES (6)` at World X[113.7..158.5] Z[165.1..184.0] Y_bot=-8.3,
            // `TREES (3)` at World X[145.5..197.3] Z[162.6..179.7] Y_bot=-5.0) and the 12 mid-air pine billboards
            // (`TREE UI (109..120)` at World X[98.7..131.9] Z[130.1..178.6] Y[-5.6..-2.0]) solidly down into
            // the river/fjord below Y=-37m. Historically hidden behind the foreground cliff from the Overlook,
            // these cards were exposed from the Belvedere north balustrade as floating cutouts over the water.
            // All coords are local to BelvedereOrigin (35, 0, 100).

            // 1. Connecting rocky ridge grounding `TREE UI (109..120)` from foreground cliff out to the headland
            AppendAngularGorgeCragToChunk(cb, "Mat_GorgeCliffRock",  68.5f, -18.0f, 38.5f, 10.0f, 22.5f, 10.0f, 791, minX:  58.0f, maxY: -1.5f, slopeRisePerX: 0.10f);
            AppendAngularGorgeCragToChunk(cb, "Mat_GorgeCliffRock",  75.5f, -18.5f, 49.5f, 11.0f, 22.5f, 10.5f, 792, minX:  64.0f, maxY: -2.2f, slopeRisePerX: 0.10f);
            AppendAngularGorgeCragToChunk(cb, "Mat_GorgeCliffRock",  83.5f, -19.0f, 59.5f, 12.0f, 22.5f, 11.0f, 793, minX:  71.0f, maxY: -3.0f, slopeRisePerX: 0.10f);
            AppendAngularGorgeCragToChunk(cb, "Mat_GorgeCliffRock",  91.5f, -19.0f, 66.5f, 12.5f, 22.5f, 11.0f, 794, minX:  78.0f, maxY: -3.8f, slopeRisePerX: 0.08f);

            // 2. Upper headland cliff crest wrapping cleanly ABOVE `TREES (6)`'s flat Y=-8.3m bottom edge across its
            //    entire X[78.7..123.5], Z[65.1..84.0] footprint (including the westernmost prow at X=78..85, Z=66..84)
            AppendAngularGorgeCragToChunk(cb, "Mat_GorgeCliffRock",  78.0f, -19.0f, 67.5f, 11.5f, 22.0f, 10.5f, 795, minX:  68.0f, maxY: -5.4f, slopeRisePerX: 0.08f);
            AppendAngularGorgeCragToChunk(cb, "Mat_GorgeCliffRock",  81.0f, -19.0f, 77.0f, 12.0f, 22.0f, 11.5f, 804, minX:  70.0f, maxY: -5.2f, slopeRisePerX: 0.08f);
            AppendAngularGorgeCragToChunk(cb, "Mat_GorgeCliffRock",  88.0f, -19.0f, 83.5f, 12.5f, 22.0f, 11.0f, 805, minX:  76.0f, maxY: -5.2f, slopeRisePerX: 0.08f);
            AppendAngularGorgeCragToChunk(cb, "Mat_GorgeCliffRock",  94.0f, -18.5f, 72.5f, 13.5f, 22.5f, 12.0f, 796, minX:  81.0f, maxY: -4.8f, slopeRisePerX: 0.08f);
            AppendAngularGorgeCragToChunk(cb, "Mat_GorgeCliffRock", 107.0f, -18.0f, 75.5f, 14.0f, 22.5f, 12.5f, 797, minX:  93.0f, maxY: -4.5f, slopeRisePerX: 0.08f);
            AppendAngularGorgeCragToChunk(cb, "Mat_GorgeCliffRock", 120.0f, -18.0f, 77.0f, 14.0f, 22.5f, 12.0f, 798, minX: 105.0f, maxY: -4.2f, slopeRisePerX: 0.08f);

            // 3. Eastern cliff continuation under `TREES (3)` (Y_bot=-5.0m)
            AppendAngularGorgeCragToChunk(cb, "Mat_GorgeCliffRock", 134.0f, -17.5f, 74.0f, 14.5f, 23.0f, 12.0f, 799, minX: 118.0f, maxY: -3.6f, slopeRisePerX: 0.06f);
            AppendAngularGorgeCragToChunk(cb, "Mat_GorgeCliffRock", 150.0f, -17.5f, 72.0f, 15.0f, 23.0f, 12.0f, 800, minX: 133.0f, maxY: -3.5f, slopeRisePerX: 0.06f);

            // 4. Broad submerged shoreline buttresses plunging from Y~-16m down below the river surface (Y=-37m)
            AppendAngularGorgeCragToChunk(cb, "Mat_GorgeCliffRock",  74.5f, -33.5f, 67.5f, 12.5f, 16.5f, 11.5f, 801, minX:  62.0f, maxY: -15.5f, slopeRisePerX: 0.14f);
            AppendAngularGorgeCragToChunk(cb, "Mat_GorgeCliffRock",  78.0f, -33.5f, 78.0f, 13.0f, 16.5f, 12.5f, 806, minX:  65.0f, maxY: -15.5f, slopeRisePerX: 0.12f);
            AppendAngularGorgeCragToChunk(cb, "Mat_GorgeCliffRock",  94.0f, -34.0f, 71.0f, 14.5f, 16.5f, 12.5f, 802, minX:  79.0f, maxY: -16.0f, slopeRisePerX: 0.12f);
            AppendAngularGorgeCragToChunk(cb, "Mat_GorgeCliffRock", 114.0f, -34.0f, 73.5f, 15.0f, 16.5f, 13.0f, 803, minX:  97.0f, maxY: -16.0f, slopeRisePerX: 0.12f);

            var raw = FinalizeProceduralChunk(cb, hullThickness: 0.12f);
            return UploadChunk("CotR_Belvedere_NEHeadlandCliff", raw);
        }

        private static void AppendAngularGorgeCragToChunk(ChunkBuilder cb, string mat, float cx, float cy, float cz, float rx, float ry, float rz, int seed, float minX, float maxY, float slopeRisePerX)
        {
            // Unsubdivided 20-face angular icosahedron displaced into bold flat cliff buttress facets matching Mt. Holly's
            // vanilla low-poly alpine gorge cliffs (sloping down into the river on -X, rising into the hillside on +X,
            // and capped smoothly below maxY so the rocky bank seats cleanly beneath the shoreline pine trunks).
            const float phi = 1.61803398875f;
            var icoVerts = new Vector3[]
            {
                new Vector3(-1,  phi, 0).normalized, new Vector3( 1,  phi, 0).normalized,
                new Vector3(-1, -phi, 0).normalized, new Vector3( 1, -phi, 0).normalized,
                new Vector3( 0, -1,  phi).normalized, new Vector3( 0,  1,  phi).normalized,
                new Vector3( 0, -1, -phi).normalized, new Vector3( 0,  1, -phi).normalized,
                new Vector3( phi, 0, -1).normalized, new Vector3( phi, 0,  1).normalized,
                new Vector3(-phi, 0, -1).normalized, new Vector3(-phi, 0,  1).normalized
            };
            int[] baseFaces =
            {
                0,11,5,  0,5,1,  0,1,7,  0,7,10, 0,10,11,
                1,5,9,   5,11,4, 11,10,2, 10,7,6, 7,1,8,
                3,9,4,   3,4,2,  3,2,6,  3,6,8,  3,8,9,
                4,9,5,   2,4,11, 6,2,10, 8,6,7,  9,8,1
            };

            var rng = new System.Random(seed);
            float yaw = (float)(rng.NextDouble() * Math.PI * 2.0);
            float cyaw = (float)Math.Cos(yaw), syaw = (float)Math.Sin(yaw);

            var displaced = new Vector3[icoVerts.Length];
            for (int i = 0; i < icoVerts.Length; i++)
            {
                Vector3 n = icoVerts[i];
                // Rotate base icosahedron by seed yaw so no two cliff buttresses align symmetrically
                float nx = n.x * cyaw - n.z * syaw;
                float nz = n.x * syaw + n.z * cyaw;
                float ny = n.y;
                float jitter = (float)(0.80 + rng.NextDouble() * 0.36);
                float dx = nx * rx * jitter;
                float dz = nz * rz * jitter;
                // Broaden the submerged base slightly as it plunges down into the river so the bluff looks anchored, never ball-shaped
                if (ny < -0.15f) { dx *= 1.18f; dz *= 1.12f; }
                float dy = ny * ry * jitter + dx * slopeRisePerX;
                if (ny > 0.2f) dy *= 0.85f;
                float px = cx + dx;
                if (px < minX) px = minX;
                float py = cy + dy;
                float slopedCap = maxY + Math.Max(0f, px - cx) * slopeRisePerX;
                if (py > slopedCap) py = slopedCap;
                displaced[i] = new Vector3(px, py, cz + dz);
            }

            var tris = GetOrAddSubTris(cb, mat);
            bool rough = MaterialSpecs.TryGetValue(mat, out var sp) && sp.RoughSurface;
            float u2 = rough ? 0.875f : 0.415f;
            const float v2 = 0.375f;
            Vector3 center = new Vector3(cx, cy, cz);

            for (int i = 0; i < baseFaces.Length; i += 3)
            {
                Vector3 p0 = displaced[baseFaces[i]];
                Vector3 p1 = displaced[baseFaces[i + 1]];
                Vector3 p2 = displaced[baseFaces[i + 2]];
                Vector3 faceN = Vector3.Cross(p1 - p0, p2 - p0);
                if (faceN.sqrMagnitude < 1e-8f) continue;
                faceN.Normalize();
                Vector3 outward = ((p0 + p1 + p2) * (1f / 3f)) - center;
                if (Vector3.Dot(faceN, outward) < 0f) faceN = -faceN;
                AppendOrientedTri(cb, tris, p0, p1, p2, faceN, 0.18f, u2, v2);
            }
        }

        private static bool NeedsOrindianSWGapSeal(List<UploadedChunk> cavernData)
        {
            if (cavernData == null) return false;
            for (int c = 0; c < cavernData.Count; c++)
            {
                var ch = cavernData[c];
                if (ch == null || !string.Equals(ch.ObjectKey, "Main", StringComparison.OrdinalIgnoreCase) || ch.MainMesh == null)
                    continue;
                var verts = ch.MainMesh.vertices;
                for (int i = 0; i < verts.Length; i++)
                {
                    Vector3 v = verts[i];
                    if (v.z <= -16.0f && v.y >= 3.0f && v.x >= 37.5f && v.x <= 45.0f)
                        return false; // Re-exported Blender OBJ already includes SW cavern gap crags!
                }
            }
            return true;
        }

        private static UploadedChunk BuildOrindianSWGapSealChunk()
        {
            var cb = new ChunkBuilder { Key = "Main" };
            // Watertight faceted dark-slate crags sealing the SW Overlook cavern gap between Overlook_NEStoneMound
            // (which ended at local Z~-13.5) and Overlook_VanillaCavern_Trimmed (trimmed at Z>-16.8), closing the void
            // window looking west into the culled Manor while staying >=0.9m clear of the East Garden Stone Bench
            // (36.9,-13.88) / balustrade (X=37.0) and 100% clear of vanilla STONE WORK stairs/pillars.
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 39.4f, 2.2f, -14.8f, 2.0f, 4.2f, 2.2f, 761, 38.1f,  7.5f, 40.2f);
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 40.8f, 2.4f, -16.8f, 2.4f, 4.6f, 2.4f, 762, 38.2f,  8.5f, 43.2f);
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 42.2f, 2.6f, -18.8f, 2.6f, 5.0f, 2.4f, 763, 39.2f,  9.5f, 44.8f);
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 39.2f, 8.5f, -14.6f, 2.2f, 5.8f, 2.4f, 764, 38.1f, 14.5f, 40.3f);
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 40.6f, 9.2f, -16.8f, 2.6f, 6.4f, 2.6f, 765, 38.1f, 15.8f, 43.2f);
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 42.2f, 9.8f, -18.8f, 2.8f, 6.8f, 2.6f, 766, 39.0f, 16.5f, 44.8f);
            var raw = FinalizeProceduralChunk(cb, hullThickness: 0.015f);
            return UploadChunk("CotR_Belvedere_OrindianSWGapSeal", raw);
        }

        private static UploadedChunk BuildOrindianNECliffShoulderChunk()
        {
            var cb = new ChunkBuilder { Key = "Main" };
            // Always-built grounded dark-slate cliff shoulder crags at the East Garden NE cliff edge
            // (BelvedereOrigin = (35, 0, 100)):
            //   1. Completely buries vanilla ACTUAL RUINS (`STONE WORK`) lower chevron stairs
            //      (World X[70.8..74.8], Y[0.60..2.50], Z[88.35..90.44]) and floating rubble block
            //      (World X[72.21..73.46], Y[0.85..2.13], Z[86.47..88.29]) that poke out of Overlook_NEStoneMound.
            //   2. Seals the low grass gap behind the East balustrade rail (World X[72.8..75.3], Z[85.0..89.5])
            //      while staying cleanly clear of East Garden N3 apron (World X <= 71.20), Stone Bench (2),
            //      and the elevated Orindian Overlook floor/pillars (World X >= 75.5).
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 37.9f, 1.3f, -10.5f, 2.0f, 2.8f, 2.4f, 767, 36.25f, 4.2f, 39.8f);
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 38.2f, 1.4f, -12.6f, 1.9f, 2.6f, 2.1f, 768, 36.70f, 4.2f, 39.9f);
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 39.3f, 1.2f, -13.2f, 1.7f, 2.6f, 1.9f, 769, 37.80f, 4.0f, 40.3f);
            // 3. NW Orindian Cliff base seal closing the sky-void pocket beneath the overhanging cliff wall
            //    at World X[71.6..75.5], Z[101.5..106.5] (local X[36.6..40.5], Z[+1.5..+6.5]), cleanly below the
            //    Orindian Ruins upper ledge (Y=3.03) and tucked behind the Belvedere wildflower border!
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 38.6f, -1.2f,  4.6f, 2.2f, 2.6f, 2.4f, 770, 36.60f, 1.05f, 41.2f);
            AppendCragBoulderToChunk(cb, "Mat_CliffRock", 39.2f, -1.2f,  2.8f, 2.2f, 2.6f, 2.2f, 771, 37.00f, 1.05f, 41.8f);
            var raw = FinalizeProceduralChunk(cb, hullThickness: 0.015f);
            return UploadChunk("CotR_Belvedere_OrindianNECliffShoulder", raw);
        }

        private static void AppendCragBoulderToChunk(ChunkBuilder cb, string mat, float cx, float cy, float cz, float rx, float ry, float rz, int seed, float minX, float maxY, float maxX = 1e6f)
        {
            // Subdivided icosahedron (1 subdivision -> 80 faceted faces) displaced by coherent low-freq lobes
            // matching make_east_north_connector_blender.py's add_boulder crag silhouette!
            const float phi = 1.61803398875f;
            var icoVerts = new List<Vector3>(42)
            {
                new Vector3(-1,  phi, 0).normalized, new Vector3( 1,  phi, 0).normalized,
                new Vector3(-1, -phi, 0).normalized, new Vector3( 1, -phi, 0).normalized,
                new Vector3( 0, -1,  phi).normalized, new Vector3( 0,  1,  phi).normalized,
                new Vector3( 0, -1, -phi).normalized, new Vector3( 0,  1, -phi).normalized,
                new Vector3( phi, 0, -1).normalized, new Vector3( phi, 0,  1).normalized,
                new Vector3(-phi, 0, -1).normalized, new Vector3(-phi, 0,  1).normalized
            };
            int[] baseFaces =
            {
                0,11,5,  0,5,1,  0,1,7,  0,7,10, 0,10,11,
                1,5,9,   5,11,4, 11,10,2, 10,7,6, 7,1,8,
                3,9,4,   3,4,2,  3,2,6,  3,6,8,  3,8,9,
                4,9,5,   2,4,11, 6,2,10, 8,6,7,  9,8,1
            };

            var midCache = new Dictionary<long, int>(64);
            var subFaces = new List<int>(240);
            int GetMid(int a, int b)
            {
                long key = a < b ? (((long)a << 32) | (uint)b) : (((long)b << 32) | (uint)a);
                if (midCache.TryGetValue(key, out int idx)) return idx;
                Vector3 mid = (icoVerts[a] + icoVerts[b]).normalized;
                idx = icoVerts.Count;
                icoVerts.Add(mid);
                midCache[key] = idx;
                return idx;
            }
            for (int i = 0; i < baseFaces.Length; i += 3)
            {
                int a = baseFaces[i], b = baseFaces[i + 1], c = baseFaces[i + 2];
                int ab = GetMid(a, b), bc = GetMid(b, c), ca = GetMid(c, a);
                subFaces.Add(a);  subFaces.Add(ab); subFaces.Add(ca);
                subFaces.Add(b);  subFaces.Add(bc); subFaces.Add(ab);
                subFaces.Add(c);  subFaces.Add(ca); subFaces.Add(bc);
                subFaces.Add(ab); subFaces.Add(bc); subFaces.Add(ca);
            }

            var rng = new System.Random(seed);
            var dirs = new (float dx, float dy, float dz, float w)[7];
            for (int d = 0; d < 7; d++)
            {
                dirs[d] = (
                    (float)(rng.NextDouble() * 2.0 - 1.0),
                    (float)(rng.NextDouble() * 2.0 - 1.0),
                    (float)(rng.NextDouble() * 2.0 - 1.0),
                    (float)(0.82 + rng.NextDouble() * 0.42));
            }

            var displaced = new Vector3[icoVerts.Count];
            for (int i = 0; i < icoVerts.Count; i++)
            {
                Vector3 n = icoVerts[i];
                float s = 1.0f;
                for (int d = 0; d < 7; d++)
                {
                    float dot = n.x * dirs[d].dx + n.y * dirs[d].dy + n.z * dirs[d].dz;
                    if (dot > 0.35f)
                        s *= 1.0f + (dirs[d].w - 1.0f) * (dot - 0.35f) * 0.616f;
                }
                s += (float)(rng.NextDouble() * 0.08 - 0.04);
                float px = cx + n.x * rx * s;
                float pyRel = n.y * ry * s;
                if (pyRel < -ry * 0.65f)
                    pyRel = -ry * 0.65f + (pyRel + ry * 0.65f) * 0.25f;
                float py = cy + pyRel;
                float pz = cz + n.z * rz * s;
                if (px < minX) px = minX;
                if (px > maxX) px = maxX;
                if (py > maxY) py = maxY;
                displaced[i] = new Vector3(px, py, pz);
            }

            var tris = GetOrAddSubTris(cb, mat);
            bool rough = MaterialSpecs.TryGetValue(mat, out var sp) && sp.RoughSurface;
            float u2 = rough ? 0.875f : 0.415f;
            const float v2 = 0.375f;
            Vector3 center = new Vector3(cx, cy, cz);

            for (int i = 0; i < subFaces.Count; i += 3)
            {
                Vector3 p0 = displaced[subFaces[i]];
                Vector3 p1 = displaced[subFaces[i + 1]];
                Vector3 p2 = displaced[subFaces[i + 2]];
                Vector3 faceN = Vector3.Cross(p1 - p0, p2 - p0);
                if (faceN.sqrMagnitude < 1e-8f) continue;
                faceN.Normalize();
                Vector3 outward = ((p0 + p1 + p2) * (1f / 3f)) - center;
                if (Vector3.Dot(faceN, outward) < 0f) faceN = -faceN;
                AppendOrientedTri(cb, tris, p0, p1, p2, faceN, 0.18f, u2, v2);
            }
        }

        private static UploadedChunk BuildWallGapSealChunk()
        {
            var cb = new ChunkBuilder { Key = "Main" };
            for (int side = -1; side <= 1; side += 2)
            {
                float a = side * 15.96f;
                float b = side * 17.05f;
                float x0 = Math.Min(a, b);
                float x1 = Math.Max(a, b);

                // Seamless Rank 9 limestone ashlar rear wall infill (thin Z=[-0.08..0.00] so it never pokes inside Rank 9 rooms!)
                AppendBoxToChunk(cb, "Mat_Limestone", x0, x1, 0.0f, 4.55f, -0.08f, -0.002f, 0.25f);
                // Matching exterior limestone baseboard plinth & upper cornice fascia (flush with Rank9_Trim!)
                AppendBoxToChunk(cb, "Mat_LimestoneTrim", x0, x1, 0.0f, 0.598f, -0.08f, 0.138f, 0.35f);
                AppendBoxToChunk(cb, "Mat_LimestoneTrim", x0, x1, 4.49f, 4.81f, -0.08f, 0.10f, 0.35f);
            }
            var raw = FinalizeProceduralChunk(cb, hullThickness: 0.014f);
            return UploadChunk("CotR_Belvedere_WallGapSeal", raw);
        }

        private static UploadedChunk BuildWallGapEaveSealChunk()
        {
            var cb = new ChunkBuilder { Key = "Main" };
            for (int side = -1; side <= 1; side += 2)
            {
                float a = side * 15.96f;
                float b = side * 17.05f;
                float x0 = Math.Min(a, b);
                float x1 = Math.Max(a, b);

                // Upper eave band & matching rear cornice trim closure for Belvedere / Clock Tower roofview continuity (toggled with _rank9RoofGo)
                AppendBoxToChunk(cb, "Mat_Limestone", x0, x1, 4.15f, 4.548f, -7.998f, -0.082f, 0.25f);
                float ca = side * 16.16f;
                float cbX = side * 17.05f;
                AppendBoxToChunk(cb, "Mat_LimestoneTrim", Math.Min(ca, cbX), Math.Max(ca, cbX), 4.432f, 4.688f, -8.18f, -0.082f, 0.35f);
            }
            var raw = FinalizeProceduralChunk(cb, hullThickness: 0.014f);
            return UploadChunk("CotR_Belvedere_WallGapEaveSeal", raw);
        }

        private static UploadedChunk BuildTunnelOakDoorsChunk()
        {
            var cb = new ChunkBuilder { Key = "Main" };

            for (int side = -1; side <= 1; side += 2)
            {
                float sx = side;
                float tx = sx * 20.80f;
                float innerX = sx * 17.00f;

                // --- A. Front (+Z) Arched Double Oak Tunnel Doors (Z=3.20, X=+-20.80) ---
                const float zFront = 3.20f;
                const float fSpring = 1.85f;
                const float fRad = 1.21f;
                const float zDoorBack = zFront - 0.03f;
                const float zDoorFront = zFront + 0.045f;

                AppendArchedSlabZ(cb, "Mat_OakDoor", tx, 0.04f, fSpring, fRad, zDoorBack, zDoorFront, 18, 0.40f);
                // Central vertical oak astragal & horizontal rails
                AppendBoxToChunk(cb, "Mat_OakDoor", tx - 0.05f, tx + 0.05f, 0.05f, fSpring + fRad - 0.03f, zDoorFront - 0.01f, zDoorFront + 0.035f, 0.40f);
                AppendBoxToChunk(cb, "Mat_OakDoor", tx - fRad + 0.03f, tx + fRad - 0.03f, 0.11f, 0.37f, zDoorFront - 0.01f, zDoorFront + 0.025f, 0.40f);
                AppendBoxToChunk(cb, "Mat_OakDoor", tx - fRad + 0.03f, tx + fRad - 0.03f, 1.13f, 1.27f, zDoorFront - 0.01f, zDoorFront + 0.025f, 0.40f);
                AppendBoxToChunk(cb, "Mat_OakDoor", tx - fRad + 0.03f, tx + fRad - 0.03f, fSpring - 0.06f, fSpring + 0.06f, zDoorFront - 0.01f, zDoorFront + 0.025f, 0.40f);
                // 4 raised oak door panels (2 per leaf)
                for (int lf = -1; lf <= 1; lf += 2)
                {
                    float px = tx + lf * 0.57f;
                    AppendBoxToChunk(cb, "Mat_OakDoor", px - 0.39f, px + 0.39f, 0.41f, 1.05f, zDoorFront, zDoorFront + 0.030f, 0.40f);
                    AppendBoxToChunk(cb, "Mat_OakDoor", px - 0.31f, px + 0.31f, 0.48f, 0.98f, zDoorFront + 0.02f, zDoorFront + 0.044f, 0.40f);
                    AppendBoxToChunk(cb, "Mat_OakDoor", px - 0.39f, px + 0.39f, 1.31f, 1.75f, zDoorFront, zDoorFront + 0.030f, 0.40f);
                    AppendBoxToChunk(cb, "Mat_OakDoor", px - 0.31f, px + 0.31f, 1.38f, 1.68f, zDoorFront + 0.02f, zDoorFront + 0.044f, 0.40f);
                }
                // Wrought-iron strap hinges, radial arched transom bars & twin brass knobs
                for (int hs = -1; hs <= 1; hs += 2)
                {
                    float hx0 = hs < 0 ? (tx - fRad + 0.02f) : (tx + fRad - 0.54f);
                    float hx1 = hs < 0 ? (tx - fRad + 0.54f) : (tx + fRad - 0.02f);
                    AppendBoxToChunk(cb, "Mat_WroughtIron", hx0, hx1, 0.46f, 0.54f, zDoorFront + 0.01f, zDoorFront + 0.048f, 0.50f);
                    AppendBoxToChunk(cb, "Mat_WroughtIron", hx0, hx1, 1.54f, 1.62f, zDoorFront + 0.01f, zDoorFront + 0.048f, 0.50f);
                }
                for (int r = 1; r <= 5; r++)
                {
                    float ra = (float)(Math.PI * r / 6.0);
                    AppendStrutToChunk(cb, "Mat_WroughtIron",
                        new Vector3(tx, fSpring + 0.04f, zDoorFront + 0.035f),
                        new Vector3(tx + (float)Math.Cos(ra) * (fRad - 0.04f), fSpring + (float)Math.Sin(ra) * (fRad - 0.04f), zDoorFront + 0.035f),
                        0.022f);
                }
                for (int h = -1; h <= 1; h += 2)
                {
                    float hx = tx + h * 0.14f;
                    AppendBoxToChunk(cb, "Mat_WroughtIron", hx - 0.04f, hx + 0.04f, 1.07f, 1.31f, zDoorFront + 0.01f, zDoorFront + 0.046f, 0.50f);
                    AppendBoxToChunk(cb, "Mat_Brass", hx - 0.045f, hx + 0.045f, 1.155f, 1.245f, zDoorFront + 0.042f, zDoorFront + 0.105f, 0.50f);
                }

                // --- B. Inner (+-X) Arched Double Oak Tunnel Doors (X=+-17.0, Z=1.55) ---
                const float archZ = 1.55f;
                const float iSpring = 1.95f;
                const float iRad = 1.26f;
                float faceDir = -sx; // Faces inward toward courtyard (+X for A9, -X for E9)
                float xSlabIn = innerX + sx * 0.14f;
                float xSlabOut = innerX + sx * 0.01f;
                float xMin = Math.Min(xSlabIn, xSlabOut);
                float xMax = Math.Max(xSlabIn, xSlabOut);
                float xFace = xSlabOut;

                AppendArchedSlabX(cb, "Mat_OakDoor", archZ, 0.04f, iSpring, iRad, xMin, xMax, 18, 0.40f);
                // Central vertical oak astragal & horizontal rails
                AppendBoxToChunkXFace(cb, "Mat_OakDoor", xFace, faceDir, -0.01f, 0.035f, 0.05f, iSpring + iRad - 0.03f, archZ - 0.05f, archZ + 0.05f, 0.40f);
                AppendBoxToChunkXFace(cb, "Mat_OakDoor", xFace, faceDir, -0.01f, 0.025f, 0.11f, 0.37f, archZ - iRad + 0.03f, archZ + iRad - 0.03f, 0.40f);
                AppendBoxToChunkXFace(cb, "Mat_OakDoor", xFace, faceDir, -0.01f, 0.025f, 1.17f, 1.31f, archZ - iRad + 0.03f, archZ + iRad - 0.03f, 0.40f);
                AppendBoxToChunkXFace(cb, "Mat_OakDoor", xFace, faceDir, -0.01f, 0.025f, iSpring - 0.06f, iSpring + 0.06f, archZ - iRad + 0.03f, archZ + iRad - 0.03f, 0.40f);
                // 4 raised oak panels
                for (int lf = -1; lf <= 1; lf += 2)
                {
                    float pz = archZ + lf * 0.60f;
                    AppendBoxToChunkXFace(cb, "Mat_OakDoor", xFace, faceDir, 0.0f, 0.030f, 0.41f, 1.09f, pz - 0.41f, pz + 0.41f, 0.40f);
                    AppendBoxToChunkXFace(cb, "Mat_OakDoor", xFace, faceDir, 0.02f, 0.044f, 0.48f, 1.02f, pz - 0.33f, pz + 0.33f, 0.40f);
                    AppendBoxToChunkXFace(cb, "Mat_OakDoor", xFace, faceDir, 0.0f, 0.030f, 1.35f, 1.85f, pz - 0.41f, pz + 0.41f, 0.40f);
                    AppendBoxToChunkXFace(cb, "Mat_OakDoor", xFace, faceDir, 0.02f, 0.044f, 1.42f, 1.78f, pz - 0.33f, pz + 0.33f, 0.40f);
                }
                // Wrought-iron strap hinges, radial transom bars & twin brass knobs
                for (int hs = -1; hs <= 1; hs += 2)
                {
                    float hz0 = hs < 0 ? (archZ - iRad + 0.02f) : (archZ + iRad - 0.54f);
                    float hz1 = hs < 0 ? (archZ - iRad + 0.54f) : (archZ + iRad - 0.02f);
                    AppendBoxToChunkXFace(cb, "Mat_WroughtIron", xFace, faceDir, 0.01f, 0.048f, 0.48f, 0.56f, hz0, hz1, 0.50f);
                    AppendBoxToChunkXFace(cb, "Mat_WroughtIron", xFace, faceDir, 0.01f, 0.048f, 1.62f, 1.70f, hz0, hz1, 0.50f);
                }
                for (int r = 1; r <= 5; r++)
                {
                    float ra = (float)(Math.PI * r / 6.0);
                    float rx = xFace + faceDir * 0.035f;
                    AppendStrutToChunk(cb, "Mat_WroughtIron",
                        new Vector3(rx, iSpring + 0.04f, archZ),
                        new Vector3(rx, iSpring + (float)Math.Sin(ra) * (iRad - 0.04f), archZ + (float)Math.Cos(ra) * (iRad - 0.04f)),
                        0.022f);
                }
                for (int h = -1; h <= 1; h += 2)
                {
                    float hz = archZ + h * 0.14f;
                    AppendBoxToChunkXFace(cb, "Mat_WroughtIron", xFace, faceDir, 0.01f, 0.046f, 1.11f, 1.35f, hz - 0.04f, hz + 0.04f, 0.50f);
                    AppendBoxToChunkXFace(cb, "Mat_Brass", xFace, faceDir, 0.042f, 0.105f, 1.195f, 1.285f, hz - 0.045f, hz + 0.045f, 0.50f);
                }
            }

            var raw = FinalizeProceduralChunk(cb, hullThickness: 0.011f);
            return UploadChunk("CotR_Belvedere_TunnelOakDoors", raw);
        }

        private static void AppendBoxToChunkXFace(ChunkBuilder cb, string mat, float xFace, float faceDir, float d0, float d1, float y0, float y1, float z0, float z1, float uvScale)
        {
            float xa = xFace + faceDir * d0;
            float xb = xFace + faceDir * d1;
            AppendBoxToChunk(cb, mat, Math.Min(xa, xb), Math.Max(xa, xb), y0, y1, z0, z1, uvScale);
        }

        private static void AppendBoxToChunk(ChunkBuilder cb, string mat, float x0, float x1, float y0, float y1, float z0, float z1, float uvScale)
        {
            var tris = GetOrAddSubTris(cb, mat);
            bool rough = MaterialSpecs.TryGetValue(mat, out var sp) && sp.RoughSurface;
            float u2 = rough ? 0.875f : 0.415f;
            const float v2 = 0.375f;

            // +Z face
            AppendQuad(cb, tris, new Vector3(x1, y0, z1), new Vector3(x1, y1, z1), new Vector3(x0, y1, z1), new Vector3(x0, y0, z1), Vector3.forward, uvScale, u2, v2);
            // -Z face
            AppendQuad(cb, tris, new Vector3(x0, y0, z0), new Vector3(x0, y1, z0), new Vector3(x1, y1, z0), new Vector3(x1, y0, z0), Vector3.back, uvScale, u2, v2);
            // +X face
            AppendQuad(cb, tris, new Vector3(x1, y0, z0), new Vector3(x1, y1, z0), new Vector3(x1, y1, z1), new Vector3(x1, y0, z1), Vector3.right, uvScale, u2, v2);
            // -X face
            AppendQuad(cb, tris, new Vector3(x0, y0, z1), new Vector3(x0, y1, z1), new Vector3(x0, y1, z0), new Vector3(x0, y0, z0), Vector3.left, uvScale, u2, v2);
            // +Y face
            AppendQuad(cb, tris, new Vector3(x0, y1, z0), new Vector3(x0, y1, z1), new Vector3(x1, y1, z1), new Vector3(x1, y1, z0), Vector3.up, uvScale, u2, v2);
            // -Y face
            AppendQuad(cb, tris, new Vector3(x0, y0, z1), new Vector3(x0, y0, z0), new Vector3(x1, y0, z0), new Vector3(x1, y0, z1), Vector3.down, uvScale, u2, v2);
        }

        private static void AppendArchedSlabZ(ChunkBuilder cb, string mat, float cx, float y0, float ySpring, float rad, float z0, float z1, int segs, float uvScale)
        {
            var tris = GetOrAddSubTris(cb, mat);
            bool rough = MaterialSpecs.TryGetValue(mat, out var sp) && sp.RoughSurface;
            float u2 = rough ? 0.875f : 0.415f;
            const float v2 = 0.375f;

            // Lower rectangular body
            AppendBoxToChunk(cb, mat, cx - rad, cx + rad, y0, ySpring, z0, z1, uvScale);

            // Semicircular arch head (front +Z cap, back -Z cap, outer rim)
            Vector3 cF = new Vector3(cx, ySpring, z1);
            Vector3 cB = new Vector3(cx, ySpring, z0);
            for (int i = 0; i < segs; i++)
            {
                float a0 = (float)(Math.PI * i / segs);
                float a1 = (float)(Math.PI * (i + 1) / segs);
                float px0 = cx + (float)Math.Cos(a0) * rad;
                float py0 = ySpring + (float)Math.Sin(a0) * rad;
                float px1 = cx + (float)Math.Cos(a1) * rad;
                float py1 = ySpring + (float)Math.Sin(a1) * rad;

                Vector3 f0 = new Vector3(px0, py0, z1);
                Vector3 f1 = new Vector3(px1, py1, z1);
                Vector3 b0 = new Vector3(px0, py0, z0);
                Vector3 b1 = new Vector3(px1, py1, z0);

                AppendOrientedTri(cb, tris, cF, f0, f1, Vector3.forward, uvScale, u2, v2);
                AppendOrientedTri(cb, tris, cB, b1, b0, Vector3.back, uvScale, u2, v2);

                float midA = 0.5f * (a0 + a1);
                Vector3 rimN = new Vector3((float)Math.Cos(midA), (float)Math.Sin(midA), 0f).normalized;
                AppendOrientedQuad(cb, tris, b0, b1, f1, f0, rimN, uvScale, u2, v2);
            }
        }

        private static void AppendArchedSlabX(ChunkBuilder cb, string mat, float cz, float y0, float ySpring, float rad, float x0, float x1, int segs, float uvScale)
        {
            var tris = GetOrAddSubTris(cb, mat);
            bool rough = MaterialSpecs.TryGetValue(mat, out var sp) && sp.RoughSurface;
            float u2 = rough ? 0.875f : 0.415f;
            const float v2 = 0.375f;

            // Lower rectangular body
            AppendBoxToChunk(cb, mat, x0, x1, y0, ySpring, cz - rad, cz + rad, uvScale);

            // Semicircular arch head (+X cap, -X cap, outer rim)
            Vector3 cPos = new Vector3(x1, ySpring, cz);
            Vector3 cNeg = new Vector3(x0, ySpring, cz);
            for (int i = 0; i < segs; i++)
            {
                float a0 = (float)(Math.PI * i / segs);
                float a1 = (float)(Math.PI * (i + 1) / segs);
                float pz0 = cz + (float)Math.Cos(a0) * rad;
                float py0 = ySpring + (float)Math.Sin(a0) * rad;
                float pz1 = cz + (float)Math.Cos(a1) * rad;
                float py1 = ySpring + (float)Math.Sin(a1) * rad;

                Vector3 p0 = new Vector3(x1, py0, pz0);
                Vector3 p1 = new Vector3(x1, py1, pz1);
                Vector3 n0 = new Vector3(x0, py0, pz0);
                Vector3 n1 = new Vector3(x0, py1, pz1);

                AppendOrientedTri(cb, tris, cPos, p0, p1, Vector3.right, uvScale, u2, v2);
                AppendOrientedTri(cb, tris, cNeg, n1, n0, Vector3.left, uvScale, u2, v2);

                float midA = 0.5f * (a0 + a1);
                Vector3 rimN = new Vector3(0f, (float)Math.Sin(midA), (float)Math.Cos(midA)).normalized;
                AppendOrientedQuad(cb, tris, n0, n1, p1, p0, rimN, uvScale, u2, v2);
            }
        }

        private static void AppendStrutToChunk(ChunkBuilder cb, string mat, Vector3 a, Vector3 b, float halfThick)
        {
            Vector3 dir = b - a;
            float len = dir.magnitude;
            if (len < 1e-4f) return;
            dir /= len;
            Vector3 refUp = Math.Abs(dir.y) < 0.9f ? Vector3.up : Vector3.right;
            Vector3 u = Vector3.Cross(dir, refUp).normalized * halfThick;
            Vector3 v = Vector3.Cross(dir, u).normalized * halfThick;

            var tris = GetOrAddSubTris(cb, mat);
            bool rough = MaterialSpecs.TryGetValue(mat, out var sp) && sp.RoughSurface;
            float u2 = rough ? 0.875f : 0.415f;
            const float v2 = 0.375f;

            Vector3 a0 = a - u - v, a1 = a + u - v, a2 = a + u + v, a3 = a - u + v;
            Vector3 b0 = b - u - v, b1 = b + u - v, b2 = b + u + v, b3 = b - u + v;

            AppendOrientedQuad(cb, tris, a0, a1, b1, b0, -v.normalized, 0.5f, u2, v2);
            AppendOrientedQuad(cb, tris, a1, a2, b2, b1, u.normalized, 0.5f, u2, v2);
            AppendOrientedQuad(cb, tris, a2, a3, b3, b2, v.normalized, 0.5f, u2, v2);
            AppendOrientedQuad(cb, tris, a3, a0, b0, b3, -u.normalized, 0.5f, u2, v2);
            AppendOrientedQuad(cb, tris, a0, a3, a2, a1, -dir, 0.5f, u2, v2);
            AppendOrientedQuad(cb, tris, b0, b1, b2, b3, dir, 0.5f, u2, v2);
        }

        private static void AppendQuad(ChunkBuilder cb, List<int> tris, Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector3 n, float uvScale, float u2, float v2)
        {
            int b = cb.VCount;
            AddChunkVert(cb, p0, n, uvScale, u2, v2);
            AddChunkVert(cb, p1, n, uvScale, u2, v2);
            AddChunkVert(cb, p2, n, uvScale, u2, v2);
            AddChunkVert(cb, p3, n, uvScale, u2, v2);
            tris.Add(b); tris.Add(b + 1); tris.Add(b + 2);
            tris.Add(b); tris.Add(b + 2); tris.Add(b + 3);
        }

        private static void AppendOrientedTri(ChunkBuilder cb, List<int> tris, Vector3 p0, Vector3 p1, Vector3 p2, Vector3 desiredN, float uvScale, float u2, float v2)
        {
            if (Vector3.Dot(Vector3.Cross(p1 - p0, p2 - p0), desiredN) < 0f)
            {
                var tmp = p1; p1 = p2; p2 = tmp;
            }
            int b = cb.VCount;
            AddChunkVert(cb, p0, desiredN, uvScale, u2, v2);
            AddChunkVert(cb, p1, desiredN, uvScale, u2, v2);
            AddChunkVert(cb, p2, desiredN, uvScale, u2, v2);
            tris.Add(b); tris.Add(b + 1); tris.Add(b + 2);
        }

        private static void AppendOrientedQuad(ChunkBuilder cb, List<int> tris, Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector3 desiredN, float uvScale, float u2, float v2)
        {
            if (Vector3.Dot(Vector3.Cross(p1 - p0, p2 - p0), desiredN) < 0f)
            {
                var tmp = p1; p1 = p3; p3 = tmp;
            }
            AppendQuad(cb, tris, p0, p1, p2, p3, desiredN, uvScale, u2, v2);
        }

        private static void AddChunkVert(ChunkBuilder cb, Vector3 p, Vector3 n, float uvScale, float u2, float v2)
        {
            float ax = Math.Abs(n.x), ay = Math.Abs(n.y), az = Math.Abs(n.z);
            float u1, v1;
            if (ay >= ax && ay >= az) { u1 = p.x * uvScale; v1 = p.z * uvScale; }
            else if (ax >= ay && ax >= az) { u1 = p.z * uvScale; v1 = p.y * uvScale; }
            else { u1 = p.x * uvScale; v1 = p.y * uvScale; }

            cb.Verts.Add(p.x); cb.Verts.Add(p.y); cb.Verts.Add(p.z);
            cb.Nrms.Add(n.x);  cb.Nrms.Add(n.y);  cb.Nrms.Add(n.z);
            cb.Uv1s.Add(u1);   cb.Uv1s.Add(v1);
            cb.Uv2s.Add(u2);   cb.Uv2s.Add(v2);
            cb.VCount++;
        }

        private static RawObjectChunk FinalizeProceduralChunk(ChunkBuilder cb, float hullThickness)
        {
            var mainVerts = cb.Verts.ToArray();
            var mainNormals = cb.Nrms.ToArray();
            var mainSubTris = new int[cb.SubTris.Count][];
            for (int s = 0; s < cb.SubTris.Count; s++)
                mainSubTris[s] = cb.SubTris[s].ToArray();

            float[] hullVerts = null;
            int[] hullTris = null;
            if (hullThickness > 0.0005f && cb.VCount > 0)
            {
                int hullTriCount = 0;
                for (int s = 0; s < mainSubTris.Length; s++)
                {
                    if (!ShouldSkipOutline(cb.Groups[s]))
                        hullTriCount += mainSubTris[s].Length;
                }
                if (hullTriCount > 0)
                {
                    var smooth = new Dictionary<(int, int, int), (float x, float y, float z)>(cb.VCount);
                    for (int i = 0; i < cb.VCount; i++)
                    {
                        int o = i * 3;
                        var key = ((int)Math.Round(mainVerts[o] * 500f), (int)Math.Round(mainVerts[o + 1] * 500f), (int)Math.Round(mainVerts[o + 2] * 500f));
                        if (smooth.TryGetValue(key, out var acc))
                            smooth[key] = (acc.x + mainNormals[o], acc.y + mainNormals[o + 1], acc.z + mainNormals[o + 2]);
                        else
                            smooth[key] = (mainNormals[o], mainNormals[o + 1], mainNormals[o + 2]);
                    }
                    hullVerts = new float[cb.VCount * 3];
                    for (int i = 0; i < cb.VCount; i++)
                    {
                        int o = i * 3;
                        var key = ((int)Math.Round(mainVerts[o] * 500f), (int)Math.Round(mainVerts[o + 1] * 500f), (int)Math.Round(mainVerts[o + 2] * 500f));
                        var acc = smooth[key];
                        float lenSq = acc.x * acc.x + acc.y * acc.y + acc.z * acc.z;
                        float dx, dy, dz;
                        if (lenSq > 1e-8f) { float inv = 1f / (float)Math.Sqrt(lenSq); dx = acc.x * inv; dy = acc.y * inv; dz = acc.z * inv; }
                        else { dx = mainNormals[o]; dy = mainNormals[o + 1]; dz = mainNormals[o + 2]; }
                        hullVerts[o] = mainVerts[o] + dx * hullThickness;
                        hullVerts[o + 1] = mainVerts[o + 1] + dy * hullThickness;
                        hullVerts[o + 2] = mainVerts[o + 2] + dz * hullThickness;
                    }
                    hullTris = new int[hullTriCount];
                    int write = 0;
                    for (int s = 0; s < mainSubTris.Length; s++)
                    {
                        if (ShouldSkipOutline(cb.Groups[s])) continue;
                        var tris = mainSubTris[s];
                        for (int i = 0; i < tris.Length; i += 3)
                        {
                            hullTris[write++] = tris[i];
                            hullTris[write++] = tris[i + 2];
                            hullTris[write++] = tris[i + 1];
                        }
                    }
                }
            }

            return new RawObjectChunk
            {
                ObjectKey = cb.Key,
                MainVerts = mainVerts,
                MainNormals = mainNormals,
                MainUv1 = cb.Uv1s.ToArray(),
                MainUv2 = cb.Uv2s.ToArray(),
                MainSubTris = mainSubTris,
                Groups = cb.Groups,
                HullVerts = hullVerts,
                HullTris = hullTris
            };
        }

        private void TryAttachSnowOverlay()
        {
            if (_root == null || _snowOverlayGo != null) return;
            var snowData = TryGetUploadedBundle(ObjSnowOverlay);
            if (snowData == null) return;

            var master = FindNativeMaterial("Bequest__MasterMaterial");
            _snowOverlayGo = SpawnBundleChildren("SnowOverlay", snowData, _root.transform, master, null);
            _snowOverlayGo.SetActive(_currentWeather == BelvedereWeather.Snow);
        }

        private void TryAttachEastNorthConnector()
        {
            if (_root == null || _connectorAttached) return;

            var coveData       = TryGetUploadedBundle(ObjConnCove);
            var cavernData     = TryGetUploadedBundle(ObjConnOverlookCavern);
            var rockIntactData = TryGetUploadedBundle(ObjConnRockIntact);
            var rockSmashData  = TryGetUploadedBundle(ObjConnRockSmash);
            var gateStaticData = TryGetUploadedBundle(ObjConnGateStatic);
            var leafSouthData  = TryGetUploadedBundle(ObjConnGateLeafSouth);
            var leafNorthData  = TryGetUploadedBundle(ObjConnGateLeafNorth);
            var gateBarData    = TryGetUploadedBundle(ObjConnGateBar);
            if (coveData == null || cavernData == null || rockIntactData == null || rockSmashData == null ||
                gateStaticData == null || leafSouthData == null || leafNorthData == null || gateBarData == null)
                return;

            var master = FindNativeMaterial("Bequest__MasterMaterial");
            var outline = FindNativeMaterial("Outline");

            _connCoveGo = SpawnBundleChildren("EastNorth_DirectTunnel", coveData, _root.transform, master, outline);
            // Cast airtight TwoSided shadows from the rock-cut tunnel shell so outdoor directional sunlight never leaks
            // unexplained light/shadow bands onto the enclosed tunnel floor or interior arch walls.
            var tunnelRenderers = _connCoveGo.GetComponentsInChildren<MeshRenderer>(true);
            for (int ri = 0; ri < tunnelRenderers.Length; ri++)
            {
                var tr = tunnelRenderers[ri];
                if (tr != null && !string.Equals(tr.gameObject.name, "OUT_Mesh", StringComparison.Ordinal))
                    tr.shadowCastingMode = ShadowCastingMode.TwoSided;
            }

            // Unified Persistent Option A1 Overlook Cavern & NE Stone Mound (replaces vanilla ACTUAL RUINS/ROCKS EVERYWHERE!)
            // Spawned as an independent root at BelvedereOrigin so climbing out of Blackbridge Grotto (Y < -5.5)
            // keeps the Overlook cavern rock walls 100% solid even while _root (Belvedere bastion) hides underground!
            _orindianCliffPlinthGo = new GameObject("CotR_OverlookUnifiedCavern");
            _orindianCliffPlinthGo.transform.position = BelvedereOrigin;
            _orindianCliffPlinthGo.transform.rotation = Quaternion.identity;
            var cavernMeshesGo = SpawnBundleChildren("CavernMeshes", cavernData, _orindianCliffPlinthGo.transform, master, outline);
            _overlookVanillaCavernGo = FindDirectChild(cavernMeshesGo, "OverlookVanillaCavern");
            if (_overlookVanillaCavernGo != null)
                _overlookVanillaCavernGo.SetActive(ExteriorVisibilityCoordinator.IsPlayerInOrindianRuins);

            if (NeedsOrindianStairCliffExtension(cavernData))
            {
                if (_cachedOrindianStairCliffChunk == null)
                    _cachedOrindianStairCliffChunk = BuildOrindianStairCliffExtensionChunk();
                if (_cachedOrindianStairCliffChunk != null && _orindianCliffPlinthGo != null)
                {
                    var extList = new List<UploadedChunk>(1) { _cachedOrindianStairCliffChunk };
                    SpawnBundleChildren("OrindianStairCliffExtension", extList, _orindianCliffPlinthGo.transform, master, outline);
                }
            }

            if (NeedsOrindianSWGapSeal(cavernData))
            {
                if (_cachedOrindianSWGapSealChunk == null)
                    _cachedOrindianSWGapSealChunk = BuildOrindianSWGapSealChunk();
                if (_cachedOrindianSWGapSealChunk != null && _orindianCliffPlinthGo != null)
                {
                    var swList = new List<UploadedChunk>(1) { _cachedOrindianSWGapSealChunk };
                    SpawnBundleChildren("OrindianSWGapSeal", swList, _orindianCliffPlinthGo.transform, master, outline);
                }
            }

            if (_cachedOrindianNECliffShoulderChunk == null)
                _cachedOrindianNECliffShoulderChunk = BuildOrindianNECliffShoulderChunk();
            if (_cachedOrindianNECliffShoulderChunk != null && _orindianCliffPlinthGo != null)
            {
                var neList = new List<UploadedChunk>(1) { _cachedOrindianNECliffShoulderChunk };
                SpawnBundleChildren("OrindianNECliffShoulder", neList, _orindianCliffPlinthGo.transform, master, outline);
            }

            if (_cachedRiverCutCliffMaskChunk == null)
                _cachedRiverCutCliffMaskChunk = BuildRiverCutCliffMaskChunk();
            if (_cachedRiverCutCliffMaskChunk != null && _orindianCliffPlinthGo != null)
            {
                var riverList = new List<UploadedChunk>(1) { _cachedRiverCutCliffMaskChunk };
                SpawnBundleChildren("NorthRiverCutCliffMask", riverList, _orindianCliffPlinthGo.transform, master, outline);
            }

            if (_cachedNEHeadlandCliffChunk == null)
                _cachedNEHeadlandCliffChunk = BuildNEHeadlandCliffChunk();
            if (_cachedNEHeadlandCliffChunk != null && _orindianCliffPlinthGo != null)
            {
                var headlandList = new List<UploadedChunk>(1) { _cachedNEHeadlandCliffChunk };
                SpawnBundleChildren("NorthEastHeadlandCliff", headlandList, _orindianCliffPlinthGo.transform, master, outline);
            }

            // Stepped NE Stone Mound blockers preventing sequence-break climbing from East Garden AND sealing the
            // hollow 7.0-10.6m Overlook_NEStoneMound rock dome (local X[28.6..35.2], Z[-9.6..-1.2]) against the
            // elevated Orindian Ruins Overlook floor (Y=1.64) so players can never walk inside the pitch-black rock interior!
            // (Strictly local X >= 28.60 so the L-shaped rock-cut tunnel at X=25.35..28.35 stays 100% clear,
            // and StoneMoundBlocker_E west face sits at World X=71.20 [local X=36.20] so the East Garden Hedge Maze's
            // upper-right N3 archway [World X=69.48..70.92, Z=86.70] and its North Lawn approach [Z=86.88..88.70]
            // remain 100% unobstructed while overlapping airtight with StoneMoundBlocker_Mid, Outer_E_N & EastBalustradeWall!)
            AddBoxCollider("StoneMoundBlocker_W",       _orindianCliffPlinthGo.transform, new Vector3(30.85f, 2.6f, -5.4f),  new Vector3(4.5f, 6.0f, 8.4f));
            AddBoxCollider("StoneMoundBlocker_SWFlank", _orindianCliffPlinthGo.transform, new Vector3(33.9f,  2.6f, -5.0f),  new Vector3(2.6f, 6.0f, 3.0f));
            AddBoxCollider("StoneMoundBlocker_Mid",     _orindianCliffPlinthGo.transform, new Vector3(33.8f,  2.6f, -8.5f),  new Vector3(5.0f, 6.0f, 5.6f));
            AddBoxCollider("StoneMoundBlocker_E",       _orindianCliffPlinthGo.transform, new Vector3(37.95f, 2.6f, -10.6f), new Vector3(3.5f, 6.0f, 5.2f));
            AddBoxCollider("StoneMoundBlocker_SE",      _orindianCliffPlinthGo.transform, new Vector3(40.5f,  2.6f, -12.5f), new Vector3(4.6f, 6.0f, 4.4f));
            // Smooth 50.8° diagonal safety perimeter chamfer sealing the upper-right NE East Garden corner pocket
            // 0.30m SW of vanilla ORINDIAN RUINS/COLLIDER's diagonal cliff overhang (P1=(71.43,87.23)->P2=(67.62,91.90))
            // so players smoothly glide around the corner without entering any acute pocket or backface trap,
            // while leaving a full 1.38m clear apron directly north of Hedge Maze N3 archway (X=[69.48..70.92], Z=86.88)!
            var neCornerGo = new GameObject("StoneMoundBlocker_NECornerGuard");
            neCornerGo.transform.SetParent(_orindianCliffPlinthGo.transform, false);
            neCornerGo.transform.localPosition = new Vector3(35.810f, 2.6f, -11.852f);
            neCornerGo.transform.localRotation = Quaternion.Euler(0f, 50.79f, 0f);
            var neCornerBox = neCornerGo.AddComponent<BoxCollider>();
            neCornerBox.size = new Vector3(3.00f, 6.0f, 0.80f);

            bool courtActive = ExteriorVisibilityCoordinator.IsCourtCliffActive;
            _orindianCliffPlinthGo.SetActive(courtActive);
            ExteriorVisibilityCoordinator.RegisterOrindianCavernRoots(_orindianCliffPlinthGo, _overlookVanillaCavernGo);

            _connRockIntactGo    = SpawnBundleChildren("EastNorth_RockIntact",    rockIntactData, _root.transform, master, outline);
            _connRockSmashedGo   = SpawnBundleChildren("EastNorth_RockSmashed",   rockSmashData,  _root.transform, master, outline);
            _connGateStaticGo    = SpawnBundleChildren("EastNorth_GateStatic",    gateStaticData, _root.transform, master, outline);
            if (_cachedSEGateSouthGapSealChunk == null)
                _cachedSEGateSouthGapSealChunk = BuildSEGateSouthGapSealChunk();
            if (_cachedSEGateSouthGapSealChunk != null)
            {
                var seGapList = new List<UploadedChunk>(1) { _cachedSEGateSouthGapSealChunk };
                SpawnBundleChildren("EastNorth_SEGateSouthGapSeal", seGapList, _root.transform, master, outline);
            }
            _connGateLeafSouthGo = SpawnBundleChildren("EastNorth_GateLeafSouth", leafSouthData,  _root.transform, master, outline);
            _connGateLeafNorthGo = SpawnBundleChildren("EastNorth_GateLeafNorth", leafNorthData,  _root.transform, master, outline);
            _connGateBarGo       = SpawnBundleChildren("EastNorth_GateBar",       gateBarData,    _root.transform, master, outline);

            // Position hinged gate leaves at their exact hinge pivots & bar at its closed slide origin
            _connGateLeafSouthGo.transform.localPosition = SEGateSouthHingePos;
            _connGateLeafNorthGo.transform.localPosition = SEGateNorthHingePos;
            _connGateBarGo.transform.localPosition = SEGateBarClosedPos;

            // Dedicated spatial AudioSource positioned right at the SE wrought-iron gate
            var audioGo = new GameObject("EastNorth_SEGateAudio");
            audioGo.transform.SetParent(_root.transform, false);
            audioGo.transform.localPosition = new Vector3(25.0f, 1.45f, 3.50f);
            _seGateAudioSource = audioGo.AddComponent<AudioSource>();
            _seGateAudioSource.playOnAwake = false;
            _seGateAudioSource.spatialBlend = 0.65f;
            _seGateAudioSource.minDistance = 4.0f;
            _seGateAudioSource.maxDistance = 28.0f;
            _seGateAudioSource.rolloffMode = AudioRolloffMode.Linear;
            ExpansionAudioService.BindMixerGroup(_seGateAudioSource, MixerBus.Gameplay);

            _connectorAttached = true;
            ApplyConnectorStates();
            ExpansionCore.DebugInfo("[Belvedere] Attached East-North two-sided connector (fissured rock + animated SE wrought-iron gate).");
        }

        private void ApplyConnectorStates()
        {
            bool smashed = ExpansionSaveState.Current.EastNorthRockSmashed;
            bool gateOpen = ExpansionSaveState.Current.NorthEastGateUnlocked;

            if (_connRockIntactGo != null)  _connRockIntactGo.SetActive(!smashed);
            if (_connRockSmashedGo != null) _connRockSmashedGo.SetActive(smashed);
            if (_eastRockBlockerColGo != null) _eastRockBlockerColGo.SetActive(!smashed);

            _gateAnimActive = false;
            _gateSwingSoundPlayed = false;
            _gateAnimElapsed = 0f;

            ApplyGatePose(barProgress: gateOpen ? 1f : 0f, southProgress: gateOpen ? 1f : 0f, northProgress: gateOpen ? 1f : 0f);
            if (_seGateBlockerColGo != null) _seGateBlockerColGo.SetActive(!gateOpen);
            if (_seGateBarInteractGo != null) _seGateBarInteractGo.SetActive(!gateOpen);
        }

        private void StartGateOpenAnimation()
        {
            EnsureGateAudioClipsCached();

            _gateAnimActive = true;
            _gateSwingSoundPlayed = false;
            _gateAnimElapsed = 0f;

            // Disable the sliding bar interaction immediately so it cannot be double-clicked
            if (_seGateBarInteractGo != null) _seGateBarInteractGo.SetActive(false);

            // Start from exact closed pose & play metallic bar-slide click
            ApplyGatePose(0f, 0f, 0f);
            if (_seGateAudioSource != null && _cachedBarSlideClip != null)
            {
                _seGateAudioSource.PlayOneShot(_cachedBarSlideClip, 0.62f);
                ExpansionAudioService.RecordOneShot(_cachedBarSlideClip, _seGateAudioSource.pitch, MixerBus.Gameplay, "3D");
            }
        }

        private void UpdateGateOpenAnimation()
        {
            _gateAnimElapsed += Time.deltaTime;
            float t = _gateAnimElapsed;

            // Phase 1: Horizontal wrought-iron bar slides smoothly onto the south flanking fence panel
            float barT = SmoothEaseInOut(Mathf.Clamp01(t / SEGateBarSlideDur));

            // Phase 2: Play Orchard_Gate_Open and swing both heavy iron leaves outward into the East Cove
            if (!_gateSwingSoundPlayed && t >= SEGateSwingStart)
            {
                _gateSwingSoundPlayed = true;
                if (_seGateAudioSource != null && _cachedOrchardGateClip != null)
                {
                    _seGateAudioSource.PlayOneShot(_cachedOrchardGateClip, 0.92f);
                    ExpansionAudioService.RecordOneShot(_cachedOrchardGateClip, _seGateAudioSource.pitch, MixerBus.Gameplay, "3D");
                }
            }

            float southT = SmoothEaseInOut(Mathf.Clamp01((t - SEGateSwingStart) / SEGateSwingDur));
            float northT = SmoothEaseInOut(Mathf.Clamp01((t - (SEGateSwingStart + SEGateNorthStagger)) / SEGateSwingDur));
            ApplyGatePose(barT, southT, northT);

            // Release walkthrough blocker once the double leaves are well underway
            if (t >= 0.95f && _seGateBlockerColGo != null && _seGateBlockerColGo.activeSelf)
                _seGateBlockerColGo.SetActive(false);

            if (t >= SEGateAnimTotalDur)
            {
                ApplyGatePose(1f, 1f, 1f);
                if (_seGateBlockerColGo != null) _seGateBlockerColGo.SetActive(false);
                _gateAnimActive = false;
            }
        }

        private void ApplyGatePose(float barProgress, float southProgress, float northProgress)
        {
            if (_connGateBarGo != null)
                _connGateBarGo.transform.localPosition = Vector3.Lerp(SEGateBarClosedPos, SEGateBarOpenPos, barProgress);
            if (_connGateLeafSouthGo != null)
                _connGateLeafSouthGo.transform.localRotation = Quaternion.Euler(0f, +SEGateOpenAngleDeg * southProgress, 0f);
            if (_connGateLeafNorthGo != null)
                _connGateLeafNorthGo.transform.localRotation = Quaternion.Euler(0f, -SEGateOpenAngleDeg * northProgress, 0f);
        }

        private static float SmoothEaseInOut(float u)
        {
            // Quintic ease-in-out: heavy breakaway from rest + steady swing + gentle settle
            return u * u * u * (u * (u * 6f - 15f) + 10f);
        }

        private static void EnsureGateAudioClipsCached()
        {
            if (_audioClipsSearched) return;
            _audioClipsSearched = true;

            AudioClip fallbackGate = null;
            AudioClip fallbackStone = null;
            var allClips = Resources.FindObjectsOfTypeAll<AudioClip>();
            for (int i = 0; i < allClips.Length; i++)
            {
                var c = allClips[i];
                if (c == null) continue;
                string nm = c.name;
                if (nm == "Orchard_Gate_Open")
                    _cachedOrchardGateClip = c;
                else if (nm == "Slide into Place - Generic Click Metal Small 07 A")
                    _cachedBarSlideClip = c;
                else if (fallbackGate == null && (nm == "West Gate Opened" || nm == "Metal Door Open"))
                    fallbackGate = c;
                else if (fallbackStone == null &&
                         (nm.IndexOf("Stone", StringComparison.OrdinalIgnoreCase) >= 0 ||
                          nm.IndexOf("Secret", StringComparison.OrdinalIgnoreCase) >= 0) &&
                         (nm.IndexOf("Slide", StringComparison.OrdinalIgnoreCase) >= 0 ||
                          nm.IndexOf("Door", StringComparison.OrdinalIgnoreCase) >= 0 ||
                          nm.IndexOf("Move", StringComparison.OrdinalIgnoreCase) >= 0 ||
                          nm.IndexOf("Open", StringComparison.OrdinalIgnoreCase) >= 0))
                    fallbackStone = c;
            }

            if (_cachedOrchardGateClip == null)
                _cachedOrchardGateClip = fallbackGate;
            _cachedFireplaceGrindClip = fallbackStone ?? _cachedOrchardGateClip;
        }

        private void BuildGardenCollidersAndInteractables(Transform parent)
        {
            var colRoot = new GameObject("Colliders");
            colRoot.transform.SetParent(parent, false);

            // 1. Main walkable flagstone & garden floor slab (top flush at Y = 0.0, X in [-25..+25], Z in [-0.5..+20.5])
            AddBoxCollider("FloorSlab", colRoot.transform, new Vector3(0f, -0.50f, 10.0f), new Vector3(52.0f, 1.0f, 22.0f));

            // 2. Protruding Room 46 exterior masonry perimeter walls (hollow shell with REAL walkable North hearth passage at X=[-0.80..+0.80], Z=[8.24..9.65]!)
            AddBoxCollider("Room46ExtWallWest",       colRoot.transform, new Vector3(-4.78f, 3.0f, 4.85f), new Vector3(0.55f, 6.0f, 9.75f));
            AddBoxCollider("Room46ExtWallEast",       colRoot.transform, new Vector3( 4.78f, 3.0f, 4.85f), new Vector3(0.55f, 6.0f, 9.75f));
            AddBoxCollider("Room46ExtWallNorthWest",  colRoot.transform, new Vector3(-2.95f, 3.0f, 9.45f), new Vector3(4.26f, 6.0f, 0.55f));
            AddBoxCollider("Room46ExtWallNorthEast",  colRoot.transform, new Vector3( 2.95f, 3.0f, 9.45f), new Vector3(4.26f, 6.0f, 0.55f));
            // Stone Hearth Passage side jambs, floor & high ceiling collider (ceiling at Y=2.45 clears 2.00m CharacterController cleanly!)
            AddBoxCollider("Room46PassageWallWest",   colRoot.transform, new Vector3(-1.08f, 1.50f, 8.94f), new Vector3(0.56f, 3.0f, 1.85f));
            AddBoxCollider("Room46PassageWallEast",   colRoot.transform, new Vector3( 1.08f, 1.50f, 8.94f), new Vector3(0.56f, 3.0f, 1.85f));
            AddBoxCollider("Room46PassageFloor",      colRoot.transform, new Vector3( 0.00f, -0.50f, 8.95f), new Vector3(2.20f, 1.0f, 2.40f));
            AddBoxCollider("Room46PassageCeiling",    colRoot.transform, new Vector3( 0.00f, 2.55f, 8.95f), new Vector3(2.20f, 0.50f, 2.00f));

            // Toggleable solid blocker across the North Rear Doorway (blocks walking through when closed, disables as fireplace & oak doors swing open!)
            bool alreadyUnlocked = IsBelvedereUnlocked || _fireplaceTargetOpen;
            _r46PassageBlockerColGo = new GameObject("Room46NorthDoorClosedBlocker");
            _r46PassageBlockerColGo.transform.SetParent(colRoot.transform, false);
            _r46PassageBlockerColGo.transform.localPosition = new Vector3(0.0f, 1.15f, 9.64f);
            var r46BlockBox = _r46PassageBlockerColGo.AddComponent<BoxCollider>();
            r46BlockBox.size = new Vector3(1.66f, 2.30f, 0.24f);
            _r46PassageBlockerColGo.SetActive(!alreadyUnlocked);

            // 3. Perimeter limestone balustrade waist walls & West Covered Garden Loggia solid masonry/arcade colliders
            var northBalGo = AddBoxCollider("NorthBalustrade", colRoot.transform, new Vector3(0f, 1.1f, 19.85f), new Vector3(51.0f, 2.2f, 0.60f));
            var northBalCol = northBalGo != null ? northBalGo.GetComponent<Collider>() : null;
            _northBalustradeColId = northBalCol != null ? northBalCol.GetInstanceID() : 0;
            AddBoxCollider("WestLoggiaBackWall", colRoot.transform, new Vector3(-24.65f, 2.6f, 10.4f), new Vector3(0.58f, 5.2f, 19.8f));
            AddBoxCollider("WestLoggiaDeckStep", colRoot.transform, new Vector3(-23.73f, 0.03f, 11.61f), new Vector3(2.30f, 0.06f, 16.82f));
            // 6 Loggia front colonnade columns/end piers (leaving all 5 arched bays 100% open and walkable!)
            float[] loggiaPierZs = { 3.20f, 6.06f, 8.92f, 11.78f, 14.64f, 17.50f };
            for (int lp = 0; lp < loggiaPierZs.Length; lp++)
                AddBoxCollider($"WestLoggiaCol_{lp}", colRoot.transform, new Vector3(-22.85f, 1.85f, loggiaPierZs[lp]), new Vector3(0.48f, 3.60f, 0.48f));
            // 2 Carved stone benches tucked inside Bays 1 & 3 along the solid back wall
            AddBoxCollider("WestLoggiaBench_1", colRoot.transform, new Vector3(-24.14f, 0.56f, 7.49f), new Vector3(0.58f, 1.05f, 1.68f));
            AddBoxCollider("WestLoggiaBench_3", colRoot.transform, new Vector3(-24.14f, 0.56f, 13.21f), new Vector3(0.58f, 1.05f, 1.68f));
            // NW Corner Pavilion solid North wall & East corner piers (South & East arches stay 100% walkable!)
            AddBoxCollider("WestLoggiaPavilionNorthWall", colRoot.transform, new Vector3(-23.75f, 2.30f, 19.73f), new Vector3(2.55f, 4.60f, 0.62f));
            AddBoxCollider("WestLoggiaPavilionPierSE",    colRoot.transform, new Vector3(-22.74f, 2.30f, 17.73f), new Vector3(0.52f, 4.60f, 0.50f));
            AddBoxCollider("WestLoggiaPavilionPierNE",    colRoot.transform, new Vector3(-22.74f, 2.30f, 19.73f), new Vector3(0.52f, 4.60f, 0.62f));
            var eastBalGo = AddBoxCollider("EastBalustradeNorth", colRoot.transform, new Vector3(24.85f, 1.1f, 13.4f), new Vector3(0.60f, 2.2f, 14.3f));
            var eastBalCol = eastBalGo != null ? eastBalGo.GetComponent<Collider>() : null;
            _eastBalustradeNorthColId = eastBalCol != null ? eastBalCol.GetInstanceID() : 0;

            // 3b. Direct L-Shaped Rock-Cut Tunnel colliders (strictly inside local X=25.66..28.44 | World X=60.66..63.44,
            //     100% clear of vanilla ORINDIAN RUINS/COLLIDER westmost overhang at World X=63.51; ZERO open-air Cove!)
            AddBoxCollider("TunnelFloorSlab",    colRoot.transform, new Vector3(27.05f, -0.50f, -1.40f), new Vector3(3.80f, 1.0f, 14.20f));
            AddBoxCollider("TunnelWestWall",     colRoot.transform, new Vector3(25.44f,  1.80f, -3.35f), new Vector3(0.46f, 3.8f,  9.20f));
            AddBoxCollider("TunnelEastWall",     colRoot.transform, new Vector3(28.72f,  1.80f, -1.10f), new Vector3(0.56f, 3.8f, 13.80f));
            AddBoxCollider("TunnelNorthEndWall", colRoot.transform, new Vector3(27.05f,  1.80f,  5.65f), new Vector3(4.20f, 3.8f,  0.70f));
            AddBoxCollider("TunnelCeilingCol",   colRoot.transform, new Vector3(27.05f,  3.65f, -1.20f), new Vector3(4.20f, 0.6f, 14.20f));
            AddBoxCollider("SEGateSouthPierCol", colRoot.transform, new Vector3(25.0f, 1.6f, 0.70f), new Vector3(0.96f, 3.4f, 1.55f));
            AddBoxCollider("SEGateNorthPierCol", colRoot.transform, new Vector3(25.0f, 1.6f, 5.80f), new Vector3(0.96f, 3.4f, 1.00f));
            AddBoxCollider("SEGateFlankSouthCol", colRoot.transform, new Vector3(25.0f, 1.4f, 1.90f), new Vector3(0.50f, 2.8f, 0.90f));
            AddBoxCollider("SEGateFlankNorthCol", colRoot.transform, new Vector3(25.0f, 1.4f, 5.05f), new Vector3(0.50f, 2.8f, 0.85f));

            // Toggleable solid blocker for the locked SE Iron Gate (also physically blocks raycasts from East Cove to the North-side Gate Bar!)
            _seGateBlockerColGo = new GameObject("SEGateClosedBlocker");
            _seGateBlockerColGo.transform.SetParent(colRoot.transform, false);
            _seGateBlockerColGo.transform.localPosition = new Vector3(25.0f, 1.45f, 3.50f);
            var gateBlockBox = _seGateBlockerColGo.AddComponent<BoxCollider>();
            gateBlockBox.size = new Vector3(0.44f, 2.90f, 2.35f);
            _seGateBlockerColGo.SetActive(!ExpansionSaveState.Current.NorthEastGateUnlocked);
            // Rank 9 South rear wall segments + hollow vaulted A9/E9 corner tunnel gatehouse colliders
            // (Strictly north of Z=0.00 / World Z=100.00; leaves B9/D9 [-11.2..-8.8 / +8.8..+11.2] and
            // A9/E9 hollow gatehouse cavities [+-18.60..+-22.05] cleanly toggleable for real walkable Tunnel passages!)
            for (int side = -1; side <= 1; side += 2)
            {
                string tag = side < 0 ? "W" : "E";
                float sx = side;
                int b9d9Idx = side < 0 ? 1 : 2;
                int ghIdx = side < 0 ? 0 : 3;

                // Permanent rear wall segments flanking B9/D9 cutout ([5.00..8.80] and [11.20..17.00]) + outer far corner ([22.05..25.00])
                AddBoxCollider($"SouthWallInner_{tag}", colRoot.transform, new Vector3(sx * 6.90f, 2.5f, 0.04f), new Vector3(3.80f, 5.0f, 0.24f));
                AddBoxCollider($"SouthWallOuter_{tag}", colRoot.transform, new Vector3(sx * 14.10f, 2.5f, 0.04f), new Vector3(5.80f, 5.0f, 0.24f));
                AddBoxCollider($"SouthWallFar_{tag}",   colRoot.transform, new Vector3(sx * 23.525f, 2.5f, 0.04f), new Vector3(2.95f, 5.0f, 0.24f));
                AddBoxCollider($"SouthWallLintel_{_tunnelSlots[b9d9Idx].Label}", colRoot.transform, new Vector3(sx * 10.0f, 4.02f, 0.04f), new Vector3(2.44f, 1.96f, 0.24f));

                // Toggleable B9 / D9 rear wall plug blocker + walkable threshold ramp collider
                var plugColGo = AddBoxCollider($"SouthWallPlugCol_{_tunnelSlots[b9d9Idx].Label}", colRoot.transform, new Vector3(sx * 10.0f, 1.55f, 0.04f), new Vector3(2.44f, 3.10f, 0.24f));
                _tunnelSlots[b9d9Idx].BackBlockerColGo = plugColGo;
                _tunnelSlots[b9d9Idx].RampColGo = AddTunnelThresholdRampCollider($"TunnelRampCol_{_tunnelSlots[b9d9Idx].Label}", colRoot.transform, sx * 10.0f);

                // Hollow A9 / E9 Gatehouse perimeter colliders around interior chamber X=[+-18.60..+-22.05], Y=[0..3.12], Z=[0..3.20]
                string ghLbl = _tunnelSlots[ghIdx].Label;
                AddBoxCollider($"Gatehouse_{ghLbl}_OuterFlank",   colRoot.transform, new Vector3(sx * 23.35f, 2.25f, 1.60f), new Vector3(2.60f, 4.50f, 3.20f));
                AddBoxCollider($"Gatehouse_{ghLbl}_InnerFlank",   colRoot.transform, new Vector3(sx * 17.80f, 2.25f, 1.60f), new Vector3(1.60f, 4.50f, 3.20f));
                AddBoxCollider($"Gatehouse_{ghLbl}_FrontPierIn",  colRoot.transform, new Vector3(sx * 19.10f, 2.25f, 3.04f), new Vector3(1.00f, 4.50f, 0.36f));
                AddBoxCollider($"Gatehouse_{ghLbl}_Ceiling",      colRoot.transform, new Vector3(sx * 20.325f, 3.80f, 1.60f), new Vector3(3.55f, 1.40f, 3.25f));
                AddBoxCollider($"Gatehouse_{ghLbl}_Floor",        colRoot.transform, new Vector3(sx * 20.325f, -0.25f, 1.60f), new Vector3(3.60f, 0.50f, 3.45f));

                // Toggleable Gatehouse rear wall blocker (Z=0.06, off whenever a Rank 9 Tunnel is drafted here)
                // and front oak door blocker (Z=3.20, off whenever Orange Mora-Jai opens the passage!)
                _tunnelSlots[ghIdx].BackBlockerColGo = AddBoxCollider($"Gatehouse_{ghLbl}_BackBlocker", colRoot.transform, new Vector3(sx * 20.325f, 1.56f, 0.08f), new Vector3(3.50f, 3.12f, 0.20f));
                _tunnelSlots[ghIdx].FrontDoorBlockerColGo = AddBoxCollider($"Gatehouse_{ghLbl}_FrontDoorBlocker", colRoot.transform, new Vector3(sx * 20.80f, 1.55f, 3.20f), new Vector3(2.44f, 3.10f, 0.30f));
                _tunnelSlots[ghIdx].RampColGo = AddTunnelThresholdRampCollider($"TunnelRampCol_{ghLbl}", colRoot.transform, sx * 20.0f);
            }

            // 4. Gazebo 4-step climbable octagonal tiers (centered at X=0, Z=16.0, smooth <= 0.18m step rises)
            //    Exact regular octagons matching build_moon_dial_gazebo's circumradii (step_r + 0.045 nosing)
            //    so no invisible square corners protrude toward the twin reflecting basins!
            AddOctagonTierCollider("GazeboStep1", colRoot.transform, 0f, 0.09f, 16.0f, 4.005f, 0.18f);
            AddOctagonTierCollider("GazeboStep2", colRoot.transform, 0f, 0.27f, 16.0f, 3.685f, 0.18f);
            AddOctagonTierCollider("GazeboStep3", colRoot.transform, 0f, 0.45f, 16.0f, 3.365f, 0.18f);
            AddOctagonTierCollider("GazeboDeck",  colRoot.transform, 0f, 0.63f, 16.0f, 3.045f, 0.18f);

            // 5. Gazebo Moon-Dial Pedestal, 8 Columns & Wrought-Iron Table base colliders
            AddBoxCollider("GazeboPedestal", colRoot.transform, new Vector3(0f, 1.32f, 16.0f), new Vector3(1.15f, 1.25f, 1.15f));
            AddBoxCollider("GazeboTableBase", colRoot.transform, new Vector3(1.42f, 1.15f, 14.58f), new Vector3(1.02f, 0.90f, 1.02f));
            for (int k = 0; k < 8; k++)
            {
                float ang = (22.5f + k * 45.0f) * Mathf.Deg2Rad;
                float cx = Mathf.Cos(ang) * 2.66f;
                float cz = 16.0f + Mathf.Sin(ang) * 2.66f;
                AddBoxCollider($"GazeboColumn_{k}", colRoot.transform, new Vector3(cx, 2.25f, cz), new Vector3(0.50f, 3.10f, 0.50f));
            }

            // 5b. Solid Parterre Hedge Beds, Classical Limestone Urn Ring, Topiaries, Reflecting Basins, Exedra Benches & Lamp Piers
            // Prevents players from clipping inside hollow boxwood shrubs/urns/benches while keeping all >=3.0m walkways
            // and the East Row 11 Shovel Dig Bed 100% accessible!

            // West Row 11 (A11-B11) Classical Limestone Botanical Urn & Planter Ring at (-17.4, 15.6) + decorative parterre bed
            // (West curb shifted to X=-21.10 to leave a clear 1.52m promenade alongside the West Covered Garden Loggia!)
            AddBoxCollider("WestUrnRingColA", colRoot.transform, new Vector3(-17.40f, 1.15f, 15.60f), new Vector3(3.15f, 2.30f, 2.40f));
            AddBoxCollider("WestUrnRingColB", colRoot.transform, new Vector3(-17.40f, 1.15f, 15.60f), new Vector3(2.40f, 2.30f, 3.15f));
            AddBoxCollider("WestNorthBedMain", colRoot.transform, new Vector3(-17.85f, 0.70f, 15.55f), new Vector3(6.50f, 1.40f, 5.40f));
            AddBoxCollider("WestNorthBedSouthStrip", colRoot.transform, new Vector3(-11.20f, 0.70f, 14.55f), new Vector3(6.80f, 1.40f, 3.40f));
            AddBoxCollider("WestNorthBedEastTip", colRoot.transform, new Vector3(-8.80f, 0.70f, 16.50f), new Vector3(2.40f, 1.40f, 3.30f));

            // East Row 11 (D11-E11): walkable low turf pad (Y=0..0.14m) so players reach the Shovel Dig Bed cleanly,
            // plus solid collider on the ornamental Topiary Globe at (+9.4, 15.6)
            AddBoxCollider("EastNorthBedTurfPad", colRoot.transform, new Vector3(15.50f, 0.07f, 15.50f), new Vector3(13.00f, 0.14f, 5.20f));
            AddBoxCollider("EastNorthTopiary", colRoot.transform, new Vector3(9.40f, 0.75f, 15.60f), new Vector3(0.95f, 1.50f, 0.95f));

            // Row 10 Flank Parterre Beds (B10 West Birdbath Sanctuary & D10 East Orchard Bench) + Basins + Asymmetric Lamp Piers
            for (int side = -1; side <= 1; side += 2)
            {
                string tag = side < 0 ? "West" : "East";
                float sx = side;

                // B10 / D10 curved stepped planter beds (strictly inset inside curb; preserves concave avenue!)
                AddBoxCollider($"FlankBedBody_{tag}", colRoot.transform, new Vector3(sx * 15.40f, 0.70f, 7.60f), new Vector3(9.60f, 1.40f, 5.70f));
                AddVerticalCylinderCapsuleCollider($"FlankBedNoseS_{tag}", colRoot.transform, sx * 9.85f, 5.70f, 0.0f, 1.15f, 0.90f);
                AddVerticalCylinderCapsuleCollider($"FlankBedNoseN_{tag}", colRoot.transform, sx * 9.85f, 9.50f, 0.0f, 1.15f, 0.90f);

                // Twin apse-ended reflecting basins: solid stadium-shaped waist-high colliders (Y=0..1.15m) matching
                // Reflecting_Basins_ApseStone coping_out (half_w=0.84m, half_straight_l=0.88m at X=+-5.05, Z=12.90).
                // Solid interior + 1.15m vertical height guarantees the player can NEVER step onto the water or get
                // trapped inside from any angle, while semicircular vertical-cylinder endcaps hug the curved stone rims
                // smoothly and stay cleanly below eye height (1.68m).
                const float basinRadius = 0.84f;
                const float basinHalfStraight = 0.88f;
                const float basinHeight = 1.15f;
                AddBoxCollider($"ReflectingBasin_{tag}_Body", colRoot.transform,
                    new Vector3(sx * 5.05f, basinHeight * 0.5f, 12.90f),
                    new Vector3(basinRadius * 2.0f, basinHeight, basinHalfStraight * 2.0f));
                AddVerticalCylinderCapsuleCollider($"ReflectingBasin_{tag}_ApseNorth", colRoot.transform,
                    sx * 5.05f, 12.90f + basinHalfStraight, 0.0f, basinHeight, basinRadius);
                AddVerticalCylinderCapsuleCollider($"ReflectingBasin_{tag}_ApseSouth", colRoot.transform,
                    sx * 5.05f, 12.90f - basinHalfStraight, 0.0f, basinHeight, basinRadius);
                AddBoxCollider($"GatehouseLampPier_{tag}", colRoot.transform, new Vector3(sx * 16.78f, 1.35f, 3.52f), new Vector3(0.64f, 2.70f, 0.64f));
            }
            // Asymmetric lamp / urn piers & East North alcove bench collider (matches redesigned non-mirror layout!)
            AddBoxCollider("BasinLampPier_West", colRoot.transform, new Vector3(-5.05f, 1.35f, 11.15f), new Vector3(0.76f, 2.70f, 0.76f));
            AddBoxCollider("BasinUrnPlinth_East", colRoot.transform, new Vector3(+5.05f, 0.85f, 11.15f), new Vector3(0.76f, 1.70f, 0.76f));
            AddBoxCollider("FlankLampPierN_West", colRoot.transform, new Vector3(-9.05f, 1.35f, 9.85f), new Vector3(0.76f, 2.70f, 0.76f));
            AddBoxCollider("FlankLampPierS_East", colRoot.transform, new Vector3(+9.05f, 1.35f, 5.35f), new Vector3(0.76f, 2.70f, 0.76f));
            // West curved exedra bench collider (West alcove only!):
            // Split into seat (Y=0..0.58) + thin backrest (Y=0.58..1.12) so the open limestone seat surface
            // at Y=0.58m stays clear for crosshair raycasts onto the Allowance Token!
            for (int b = 0; b < 3; b++)
            {
                float angDeg = 60.0f + b * 30.0f;
                float angRad = angDeg * Mathf.Deg2Rad;
                float cosA = Mathf.Cos(angRad);
                float sinA = Mathf.Sin(angRad);
                Quaternion segRot = Quaternion.Euler(0f, 90.0f - angDeg, 0f);

                var seatGo = new GameObject($"ExedraBench_West_{b}");
                seatGo.transform.SetParent(colRoot.transform, false);
                seatGo.transform.localPosition = new Vector3(-12.20f + cosA * 1.75f, 0.29f, 17.25f + sinA * 1.75f);
                seatGo.transform.localRotation = segRot;
                var seatBox = seatGo.AddComponent<BoxCollider>();
                seatBox.size = new Vector3(1.12f, 0.58f, 0.54f);

                var backGo = new GameObject($"ExedraBench_WestBack_{b}");
                backGo.transform.SetParent(colRoot.transform, false);
                backGo.transform.localPosition = new Vector3(-12.20f + cosA * 2.08f, 0.85f, 17.25f + sinA * 2.08f);
                backGo.transform.localRotation = segRot;
                var backBox = backGo.AddComponent<BoxCollider>();
                backBox.size = new Vector3(1.16f, 0.54f, 0.18f);
            }
            // East North alcove weathered plinth + Secret Garden Stone Bench + Garden Obelisk + NE Memorial Cypress trunk
            AddBoxCollider("EastAlcoveStoneBench", colRoot.transform, new Vector3(+12.20f, 0.54f, 18.55f), new Vector3(1.88f, 1.00f, 0.74f));
            AddBoxCollider("EastAlcoveObelisk",    colRoot.transform, new Vector3(+15.10f, 1.10f, 17.25f), new Vector3(1.05f, 2.15f, 1.05f));
            AddBoxCollider("EastMemorialTreeCol",  colRoot.transform, new Vector3(+21.60f, 1.40f, 17.35f), new Vector3(1.15f, 2.80f, 1.15f));
            AddBoxCollider("EastNorthTreeCol",     colRoot.transform, new Vector3(+16.75f, 1.40f, 17.45f), new Vector3(0.80f, 2.80f, 0.80f));

            // 6. Named clickable interaction colliders (registered with shared zero-alloc WorldInteractionService)
            _interactables.Clear();
            _r46LeverInteractGo = AddInteractCollider(TagLever, parent, LocalLeverPos, new Vector3(0.62f, 0.96f, 0.72f));
            _r46LeverInteractGo.SetActive(!alreadyUnlocked);
            RegisterBelvedereInteractable(_r46LeverInteractGo);
            _r46NorthDoorInteractGo = AddInteractCollider(TagNorthDoorOut, parent, LocalNorthDoorOutPos, new Vector3(1.68f, 2.30f, 0.36f));
            _r46NorthDoorInteractGo.SetActive(!alreadyUnlocked);
            RegisterBelvedereInteractable(_r46NorthDoorInteractGo);
            RegisterBelvedereInteractable(AddInteractCollider(
                TagMaryLetter,
                parent,
                LocalMaryLetterPos + new Vector3(0f, 0.04f, 0f),
                new Vector3(0.46f, 0.16f, 0.34f)));
            _digBedInteractColGo = AddInteractCollider(TagDigBed, parent, LocalDigBedPos, new Vector3(3.10f, 0.95f, 2.80f));
            var digBedBox = _digBedInteractColGo.GetComponent<BoxCollider>();
            if (digBedBox != null) digBedBox.isTrigger = true;
            RegisterBelvedereInteractable(_digBedInteractColGo);

            _buriedSketchInteractColGo = AddInteractCollider(
                TagBuriedSketch,
                parent,
                new Vector3(LocalDigBedPos.x + 0.04f, 0.30f, LocalDigBedPos.z - 0.03f),
                new Vector3(1.10f, 0.55f, 1.10f));
            var sketchBox = _buriedSketchInteractColGo.GetComponent<BoxCollider>();
            if (sketchBox != null) sketchBox.isTrigger = true;
            RegisterBelvedereInteractable(_buriedSketchInteractColGo);

            // If vanilla Room 46 fireplace pivot was already extracted earlier today, keep its interactable registered
            if (_fireplaceInteractColGo != null)
                RegisterBelvedereInteractable(_fireplaceInteractColGo);

            // 8. East Garden North-End Power-Hammer Fissured Tunnel Plug (solid blocker + click target ONLY when holding Power Hammer; zero hints!)
            _eastRockBlockerColGo = AddInteractCollider(TagEastFissuredRock, parent, LocalEastRockPos, new Vector3(3.30f, 3.40f, 3.20f));
            _eastRockBlockerColGo.SetActive(!ExpansionSaveState.Current.EastNorthRockSmashed);
            RegisterBelvedereInteractable(_eastRockBlockerColGo);

            // 9. Belvedere SE Wrought-Iron Gate Horizontal Sliding Bar (mounted & reachable EXCLUSIVELY from the Belvedere side!)
            _seGateBarInteractGo = AddInteractCollider(TagSEGateBar, parent, LocalSEGateBarPos, new Vector3(0.42f, 0.92f, 2.60f));
            _seGateBarInteractGo.SetActive(!ExpansionSaveState.Current.NorthEastGateUnlocked);
            RegisterBelvedereInteractable(_seGateBarInteractGo);
        }

        private void BuildGardenLighting(Transform parent)
        {
            // Strictly respect Unity Forward pixel-light cap (4 focal warm amber lights + crystal glow)
            // Calibrated to Mt. Holly exterior twilight levels so Bequest__MasterMaterial never triggers white-out Bloom!
            var lightsRoot = new GameObject("Lights");
            lightsRoot.transform.SetParent(parent, false);

            var warmAmber = new Color(0.92f, 0.63f, 0.32f, 1f);

            // 1. Gazebo interior soffit warm tungsten pool
            AddPointLight("GazeboDomeLight", lightsRoot.transform, new Vector3(0f, 3.85f, 16.0f), warmAmber, 0.75f, 8.5f);

            // 2. Room 46 North Rear Door & Brass Hearth Lever coach light + subtle warm hearth vestibule fill
            bool unlocked = ExpansionSaveState.Current.Room46BelvedereUnlocked;
            _foyerCoachLight = AddPointLight("FoyerCoachLight", lightsRoot.transform, new Vector3(0.95f, 2.65f, 11.15f), warmAmber, unlocked ? 0.68f : 0.50f, 6.8f);
            AddPointLight("HearthPassageLight", lightsRoot.transform, new Vector3(0.0f, 2.02f, 8.95f), warmAmber, 0.44f, 4.2f);

            // 3. West A9 Tunnel Arrival warm lantern pool (positioned at the gatehouse lantern pier, outside the masonry)
            AddPointLight("A9PortalLight", lightsRoot.transform, new Vector3(-16.2f, 2.75f, 3.85f), warmAmber, 0.58f, 6.8f);

            // 4. East Wing & E11 Dig Bed warm lantern pool
            AddPointLight("EastParterreLight", lightsRoot.transform, new Vector3(17.5f, 2.65f, 13.8f), warmAmber, 0.58f, 7.2f);

            // 5. Moon Shard glowing crystal accent (toggled ON only while North Moon Shard rests in the cradle)
            _crystalLight = AddPointLight("MoonShardGlowLight", lightsRoot.transform, new Vector3(0f, 2.15f, 16.0f), new Color(0.96f, 0.84f, 0.48f, 1f), 0.95f, 5.0f);
            _crystalLight.enabled = _moonShardVisible;

            // 6. Three warm amber wrought-iron wall-bracket carriage lantern sconces mounted along the Direct L-Shaped
            //    Rock-Cut Tunnel (alternating East / West / East bays in en_connector_cove.obj). Each PointLight sits
            //    directly at its physical glowing lantern glass core with soft warm falloff over faceted rock & timber!
            var tunnelLanternCol = new Color(0.96f, 0.72f, 0.42f, 1f);
            AddPointLight("DirectTunnelFillLightS",   lightsRoot.transform, new Vector3(28.04f, 1.76f, -4.22f), tunnelLanternCol, 0.72f, 9.2f);
            AddPointLight("DirectTunnelFillLightMid", lightsRoot.transform, new Vector3(26.06f, 1.76f, -2.08f), tunnelLanternCol, 0.72f, 9.2f);
            AddPointLight("DirectTunnelFillLightN",   lightsRoot.transform, new Vector3(28.04f, 1.64f,  2.25f), tunnelLanternCol, 0.74f, 9.5f);

            // 7. Warm amber arcade lantern pool inside the West Covered Garden Loggia (calibrated to Mt. Holly twilight)
            AddPointLight("WestLoggiaArcadeLight", lightsRoot.transform, new Vector3(-23.62f, 3.05f, 10.35f), warmAmber, 0.62f, 11.0f);

            // 7b. Subtle warm vestibule lantern fill lights inside hollow A9/E9 Gatehouses (enabled only when passage is open!)
            _tunnelSlots[0].VestibuleLight = AddPointLight("GatehouseA9VestibuleLight", lightsRoot.transform, new Vector3(-20.4f, 2.55f, 1.65f), warmAmber, 0.56f, 6.2f);
            _tunnelSlots[0].VestibuleLight.enabled = false;
            _tunnelSlots[3].VestibuleLight = AddPointLight("GatehouseE9VestibuleLight", lightsRoot.transform, new Vector3(+20.4f, 2.55f, 1.65f), warmAmber, 0.56f, 6.2f);
            _tunnelSlots[3].VestibuleLight.enabled = false;

            // 8. Belvedere weather-reactive ambient wind bed, 3D basin water & City reverb zone
            BuildBelvedereAudioRig(parent);
        }

        private void BuildBelvedereAudioRig(Transform parent)
        {
            var audioRoot = new GameObject("CotR_BelvedereAudio");
            audioRoot.transform.SetParent(parent, false);

            var windGo = new GameObject("CotR_Belvedere_WindBed");
            windGo.transform.SetParent(audioRoot.transform, false);
            _gardenWindAudio = windGo.AddComponent<AudioSource>();
            _gardenWindAudio.loop = true;
            _gardenWindAudio.spatialBlend = 0f;
            _gardenWindAudio.volume = 0f;
            _gardenWindAudio.playOnAwake = false;
            ExpansionAudioService.BindMixerGroup(_gardenWindAudio, MixerBus.ExteriorAmbience);

            var waterClip = ExpansionAudioService.GetClip("Water Creek");
            if (waterClip != null)
            {
                var waterGo = new GameObject("CotR_Belvedere_BasinWater");
                waterGo.transform.SetParent(audioRoot.transform, false);
                waterGo.transform.localPosition = new Vector3(0f, 0.45f, 12.9f);
                _gardenBasinWaterAudio = waterGo.AddComponent<AudioSource>();
                _gardenBasinWaterAudio.clip = waterClip;
                _gardenBasinWaterAudio.loop = true;
                _gardenBasinWaterAudio.playOnAwake = false;
                _gardenBasinWaterAudio.spatialBlend = 1.0f;
                ExpansionAudioService.ApplyZeroTail3DRolloff(_gardenBasinWaterAudio, 2.0f, 14.0f);
                _gardenBasinWaterAudio.volume = 0.14f;
                ExpansionAudioService.BindMixerGroup(_gardenBasinWaterAudio, MixerBus.BackgroundFx);
                ExpansionAudioService.RegisterProximity3DLoop(_gardenBasinWaterAudio, 14.0f);
            }

            var revGo = new GameObject("CotR_Belvedere_ReverbZone");
            revGo.transform.SetParent(audioRoot.transform, false);
            revGo.transform.localPosition = new Vector3(0f, 1.5f, 11.0f);
            var rz = revGo.AddComponent<AudioReverbZone>();
            rz.reverbPreset = AudioReverbPreset.City;
            rz.minDistance = 12f;
            rz.maxDistance = 30f;
        }

        private void SyncBelvedereAudioForWeather()
        {
            if (_gardenBasinWaterAudio != null)
                _gardenBasinWaterAudio.mute = _currentWeather != BelvedereWeather.Normal;

            if (_gardenWindAudio == null) return;

            string clipName;
            float pitch;
            switch (_currentWeather)
            {
                case BelvedereWeather.Snow:
                    clipName = "ext_blustery_precipice_loop";
                    _gardenWindBaseVol = 0.11f;
                    pitch = 0.78f;
                    break;
                case BelvedereWeather.Drought:
                    clipName = "Wind EXT 1";
                    _gardenWindBaseVol = 0.18f;
                    pitch = 1.0f;
                    break;
                default:
                    clipName = "west_path_ext_light_wind";
                    _gardenWindBaseVol = 0.15f;
                    pitch = 1.0f;
                    break;
            }

            var clip = ExpansionAudioService.GetClip(clipName);
            if (clip != null && _gardenWindAudio.clip != clip)
            {
                _gardenWindAudio.clip = clip;
                if (_inBelvedere && !_gardenWindAudio.isPlaying)
                    _gardenWindAudio.Play();
            }
            _gardenWindAudio.pitch = pitch;
        }

        // --------------------------------------------------------------------
        // Dynamic 3-Weather Visual Switching (Normal / Orange Snow / Pink Drought)
        // --------------------------------------------------------------------
        private void ApplyWeatherVisuals()
        {
            if (_snowOverlayGo != null)
                _snowOverlayGo.SetActive(_currentWeather == BelvedereWeather.Snow);

            if (_waterGo != null)
                _waterGo.SetActive(_currentWeather != BelvedereWeather.Drought);

            if (_pondWaterTableInscriptionGo == null && _root != null)
                BuildPondWaterTableInscription(_root.transform);
            if (_pondWaterTableInscriptionGo != null)
                _pondWaterTableInscriptionGo.SetActive(_currentWeather == BelvedereWeather.Drought);
            if (_pondWaterTableSubmergedHintGo != null)
                _pondWaterTableSubmergedHintGo.SetActive(_currentWeather != BelvedereWeather.Drought);

            if (_wildflowersGo != null)
                _wildflowersGo.SetActive(_currentWeather == BelvedereWeather.Normal);

            SyncBelvedereAudioForWeather();

            // Swap turf, flagstone & boxwood textures/tints cleanly on cached materials
            if (_matCache.TryGetValue("Mat_Flagstone_Normal", out var flagMat) && flagMat != null)
            {
                string texFile = _currentWeather == BelvedereWeather.Snow ? "flagstone_snow.png" : "flagstone_normal.png";
                var tex = GetOrLoadTexture(texFile);
                if (tex != null && flagMat.HasProperty("_ColorTex"))
                    flagMat.SetTexture("_ColorTex", tex);
            }

            if (_matCache.TryGetValue("Mat_Turf_Normal", out var turfMat) && turfMat != null)
            {
                string texFile = _currentWeather switch
                {
                    BelvedereWeather.Snow => "snow_ground.png",
                    BelvedereWeather.Drought => "turf_drought.png",
                    _ => "turf_normal.png"
                };
                var tex = GetOrLoadTexture(texFile);
                if (tex != null && turfMat.HasProperty("_ColorTex"))
                    turfMat.SetTexture("_ColorTex", tex);
            }

            if (_matCache.TryGetValue("Mat_Boxwood_Normal", out var hedgeMat) && hedgeMat != null)
            {
                Color tint = _currentWeather switch
                {
                    BelvedereWeather.Snow => new Color(0.28f, 0.44f, 0.34f, 1f),
                    BelvedereWeather.Drought => new Color(0.54f, 0.48f, 0.24f, 1f),
                    _ => new Color(0.26f, 0.48f, 0.28f, 1f)
                };
                if (hedgeMat.HasProperty("_Color"))
                    hedgeMat.SetColor("_Color", tint);
            }

            // Cover the E11 earth mound in soft snow (matching SnowOverlay, without hard ink outlines)
            // during Orange Snow so it blends into the snowy parterre and awaits discovery on a non-snowy visit.
            bool isSnow = _currentWeather == BelvedereWeather.Snow;
            SyncDigBedVisualState(isSnow);

            if (_matCache.TryGetValue("Mat_DigEarth", out var digEarthMat) && digEarthMat != null)
            {
                var tex = GetOrLoadTexture(isSnow ? "snow_ground.png" : "dig_earth.png");
                if (tex != null && digEarthMat.HasProperty("_ColorTex"))
                    digEarthMat.SetTexture("_ColorTex", tex);
                if (digEarthMat.HasProperty("_Color"))
                    digEarthMat.SetColor("_Color", isSnow
                        ? new Color(0.82f, 0.86f, 0.92f, 1f)
                        : new Color(0.76f, 0.68f, 0.60f, 1f));
                if (digEarthMat.HasProperty("_OpacityDirt"))
                    digEarthMat.SetFloat("_OpacityDirt", isSnow ? 0.16f : 0.24f);
            }
        }

        private void SyncDigBedVisualState(bool isSnow)
        {
            bool dug = ExpansionSaveState.Current.BelvedereDigClaimed && !isSnow;
            if (_digBedEarthGo != null)
                _digBedEarthGo.SetActive(!dug);
            if (_digBedEarthOutlineGo != null)
                _digBedEarthOutlineGo.SetActive(!isSnow && !dug);
            if (_digBedDugHoleGo != null)
                _digBedDugHoleGo.SetActive(dug);
            if (_buriedSketchDocAnchor != null)
                _buriedSketchDocAnchor.SetActive(dug);
            if (_digBedInteractColGo != null)
                _digBedInteractColGo.SetActive(!dug && !isSnow);
            if (_buriedSketchInteractColGo != null)
                _buriedSketchInteractColGo.SetActive(dug);
        }

        private void BuildDigBedDugHole(Transform parent, Material master)
        {
            if (parent == null) return;
            EnsureDugPitAssets(master);
            if (_cachedDugPitMesh == null || _cachedDugPitMat == null) return;

            var go = new GameObject("CotR_Belvedere_DugPit");
            go.transform.SetParent(parent, false);
            // Anchor at Y=0.19f (exact top of Parterres_EstateTurf_Lawns) so the pit floor at y=+0.012..+0.016
            // sits cleanly ABOVE the flat green turf with ZERO grass poking through the dug hole!
            go.transform.localPosition = new Vector3(LocalDigBedPos.x, 0.19f, LocalDigBedPos.z);
            go.transform.localRotation = Quaternion.identity;

            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = _cachedDugPitMesh;
            var mr = go.AddComponent<MeshRenderer>();
            if (_cachedDugPitFloorMat != null)
                mr.sharedMaterials = new Material[] { _cachedDugPitFloorMat, _cachedDugPitMat };
            else
                mr.sharedMaterial = _cachedDugPitMat;
            mr.shadowCastingMode = ShadowCastingMode.On;
            mr.receiveShadows = true;

            _digBedDugHoleGo = go;

            // Spawn physical weathered 1918 S&R Mining Co. envelope resting visibly inside the dug pit!
            // Named BuriedSketchDocName so native /UI OVERLAY CAM/UI Documents lifts it out of the pit on read and returns it on close.
            _buriedSketchDocAnchor = SpawnBuriedSketchLetterProp(parent);

            SyncDigBedVisualState(_currentWeather == BelvedereWeather.Snow);
        }

        private void EnsureDugPitAssets(Material master)
        {
            if (_cachedDugPitMesh == null)
            {
                // Sculpted radial dug-earth pit anchored on Y=0.19f turf:
                //   - Submesh 0: deep-shaded damp earth bowl (y = +0.012..+0.165, strictly ABOVE Y=0.19f turf so ZERO grass peeks through!)
                //   - Submesh 1: raised irregular excavated spoil rim (y = +0.165..+0.250) tapering down into turf (y = -0.015).
                const int rings = 6;
                const int segs = 24;
                var verts = new List<Vector3>((rings + 1) * segs + 1);
                var uvs = new List<Vector2>((rings + 1) * segs + 1);
                var innerTris = new List<int>(3 * segs * 6);
                var rimTris = new List<int>(3 * segs * 6);

                // Center bottom of freshly dug hollow (strictly 12mm above Y=0.19f turf)
                verts.Add(new Vector3(0f, 0.012f, 0f));
                uvs.Add(new Vector2(0.5f, 0.5f));

                float[] rads = { 0.34f, 0.58f, 0.80f, 1.04f, 1.28f, 1.54f };
                float[] ys   = { 0.016f, 0.055f, 0.165f, 0.250f, 0.135f, -0.018f };

                for (int r = 0; r < rings; r++)
                {
                    for (int s = 0; s < segs; s++)
                    {
                        float ang = (s / (float)segs) * Mathf.PI * 2f;
                        float wobble = 1.0f + 0.09f * Mathf.Sin(ang * 3f + r * 0.7f) + 0.06f * Mathf.Cos(ang * 5f);
                        float rx = rads[r] * 1.08f * wobble;
                        float rz = rads[r] * 0.94f * wobble;
                        float hJitter = (r == 3 || r == 4) ? 0.038f * Mathf.Sin(ang * 4f + 0.8f) : 0f;
                        float x = Mathf.Cos(ang) * rx;
                        float z = Mathf.Sin(ang) * rz;
                        verts.Add(new Vector3(x, ys[r] + hJitter, z));
                        uvs.Add(new Vector2(0.5f + x * 0.32f, 0.5f + z * 0.32f));
                    }
                }

                // Inner fan (submesh 0: dark damp pit floor)
                for (int s = 0; s < segs; s++)
                {
                    int next = (s + 1) % segs;
                    innerTris.Add(0);
                    innerTris.Add(1 + next);
                    innerTris.Add(1 + s);
                }
                // Ring quads: rings 0..1 -> dark inner bowl (submesh 0); rings 2..4 -> excavated spoil rim (submesh 1)
                for (int r = 0; r < rings - 1; r++)
                {
                    var dst = r < 2 ? innerTris : rimTris;
                    int rowA = 1 + r * segs;
                    int rowB = 1 + (r + 1) * segs;
                    for (int s = 0; s < segs; s++)
                    {
                        int next = (s + 1) % segs;
                        dst.Add(rowA + s);
                        dst.Add(rowA + next);
                        dst.Add(rowB + next);
                        dst.Add(rowA + s);
                        dst.Add(rowB + next);
                        dst.Add(rowB + s);
                    }
                }

                var mesh = new Mesh { name = "CotR_Belvedere_DugPitMesh", hideFlags = HideFlags.DontUnloadUnusedAsset };
                mesh.SetVertices(verts.ToArray());
                mesh.SetUVs(0, uvs.ToArray());
                mesh.subMeshCount = 2;
                mesh.SetTriangles(innerTris.ToArray(), 0);
                mesh.SetTriangles(rimTris.ToArray(), 1);
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                _cachedDugPitMesh = mesh;
            }

            if (_cachedDugPitFloorMat == null && master != null)
            {
                var mat = new Material(master)
                {
                    name = "CotR_Belvedere_DugPitFloorMat",
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                var tex = GetOrLoadTexture("dig_earth.png");
                if (tex != null && mat.HasProperty("_ColorTex"))
                    mat.SetTexture("_ColorTex", tex);
                if (mat.HasProperty("_Color"))
                    mat.SetColor("_Color", new Color(0.20f, 0.15f, 0.11f, 1f));
                if (mat.HasProperty("_OpacityDirt"))
                    mat.SetFloat("_OpacityDirt", 0.48f);
                if (mat.HasProperty("_OpacityHashes"))
                    mat.SetFloat("_OpacityHashes", 0.22f);
                if (mat.HasProperty("_SpecularOpacity"))
                    mat.SetFloat("_SpecularOpacity", 0.02f);
                _cachedDugPitFloorMat = mat;
            }

            if (_cachedDugPitMat == null && master != null)
            {
                var mat = new Material(master)
                {
                    name = "CotR_Belvedere_DugPitMat",
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                var tex = GetOrLoadTexture("dig_earth.png");
                if (tex != null && mat.HasProperty("_ColorTex"))
                    mat.SetTexture("_ColorTex", tex);
                if (mat.HasProperty("_Color"))
                    mat.SetColor("_Color", new Color(0.46f, 0.37f, 0.29f, 1f));
                if (mat.HasProperty("_OpacityDirt"))
                    mat.SetFloat("_OpacityDirt", 0.36f);
                if (mat.HasProperty("_OpacityHashes"))
                    mat.SetFloat("_OpacityHashes", 0.14f);
                if (mat.HasProperty("_SpecularOpacity"))
                    mat.SetFloat("_SpecularOpacity", 0.04f);
                _cachedDugPitMat = mat;
            }
        }

        private void SpawnRockDustBurst(Vector3 worldPos, bool isSoilDig = false)
        {
            EnsureDustPuffAssets();
            if (_cachedDustPuffMat == null) return;

            var go = new GameObject(isSoilDig ? "CotR_Belvedere_DigSoilBurst" : "CotR_Belvedere_RockDustBurst");
            go.layer = 2;
            go.transform.position = worldPos;

            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = ps.main;
            main.loop = false;
            main.playOnAwake = false;
            main.duration = 1.6f;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 48;

            var life = main.startLifetime;
            life.mode = ParticleSystemCurveMode.TwoConstants;
            life.constantMin = isSoilDig ? 0.55f : 0.85f;
            life.constantMax = isSoilDig ? 1.05f : 1.55f;
            main.startLifetime = life;

            var spd = main.startSpeed;
            spd.mode = ParticleSystemCurveMode.TwoConstants;
            spd.constantMin = isSoilDig ? 0.8f : 1.4f;
            spd.constantMax = isSoilDig ? 2.1f : 3.6f;
            main.startSpeed = spd;

            var sz = main.startSize;
            sz.mode = ParticleSystemCurveMode.TwoConstants;
            sz.constantMin = isSoilDig ? 0.18f : 0.32f;
            sz.constantMax = isSoilDig ? 0.44f : 0.85f;
            main.startSize = sz;

            var grav = main.gravityModifier;
            grav.mode = ParticleSystemCurveMode.Constant;
            grav.constant = isSoilDig ? 0.55f : 0.22f;
            main.gravityModifier = grav;

            var sc = main.startColor;
            sc.mode = ParticleSystemGradientMode.TwoColors;
            sc.colorMin = isSoilDig
                ? new Color(0.38f, 0.30f, 0.22f, 0.85f)
                : new Color(0.68f, 0.66f, 0.62f, 0.78f);
            sc.colorMax = isSoilDig
                ? new Color(0.54f, 0.44f, 0.34f, 0.90f)
                : new Color(0.84f, 0.81f, 0.76f, 0.88f);
            main.startColor = sc;

            var emission = ps.emission;
            emission.enabled = false;

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = isSoilDig ? ParticleSystemShapeType.Hemisphere : ParticleSystemShapeType.Sphere;
            shape.radius = isSoilDig ? 0.55f : 0.95f;

            var colLife = ps.colorOverLifetime;
            colLife.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[]
                {
                    new GradientAlphaKey(0.85f, 0f),
                    new GradientAlphaKey(0.60f, 0.45f),
                    new GradientAlphaKey(0f, 1f)
                });
            colLife.color = new ParticleSystem.MinMaxGradient(grad);

            var pr = go.GetComponent<ParticleSystemRenderer>();
            if (pr != null)
            {
                pr.sharedMaterial = _cachedDustPuffMat;
                pr.renderMode = ParticleSystemRenderMode.Billboard;
                pr.shadowCastingMode = ShadowCastingMode.Off;
                pr.receiveShadows = false;
            }

            ps.Emit(isSoilDig ? 22 : 34);
            ps.Play(true);
            Object.Destroy(go, 2.2f);
        }

        private static void EnsureDustPuffAssets()
        {
            if (_cachedDustPuffTex == null)
            {
                const int S = 64;
                var tex = new Texture2D(S, S, TextureFormat.RGBA32, false)
                {
                    name = "CotR_BelvedereDustPuffTex",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                var px = new Color[S * S];
                float inv = 1f / (S - 1);
                for (int y = 0; y < S; y++)
                {
                    float ny = y * inv * 2f - 1f;
                    int row = y * S;
                    for (int x = 0; x < S; x++)
                    {
                        float nx = x * inv * 2f - 1f;
                        float r = Mathf.Sqrt(nx * nx + ny * ny);
                        float a = Mathf.Clamp01(1f - r);
                        px[row + x] = new Color(1f, 1f, 1f, a * a * 0.85f);
                    }
                }
                tex.SetPixels(px);
                tex.Apply(false, true);
                _cachedDustPuffTex = tex;
            }

            if (_cachedDustPuffMat == null)
            {
                Shader sh = Shader.Find("Legacy Shaders/Particles/Alpha Blended")
                         ?? Shader.Find("Sprites/Default");
                var mat = new Material(sh)
                {
                    name = "CotR_BelvedereDustPuffMat",
                    mainTexture = _cachedDustPuffTex,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", _cachedDustPuffTex);
                if (mat.HasProperty("_TintColor")) mat.SetColor("_TintColor", new Color(0.50f, 0.50f, 0.50f, 0.90f));
                if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
                mat.renderQueue = 3050;
                _cachedDustPuffMat = mat;
            }
        }

        // --------------------------------------------------------------------
        // Vanilla Placeholder Hiding (Clock Tower View + Room 46 Exterior)
        // --------------------------------------------------------------------
        private void MaintainPlaceholdersAndExterior()
        {
            var terrainRoot = ExpansionSceneCache.GetTerrainRoot();
            if (_terrainMainCollider == null && terrainRoot != null)
            {
                var mainCol = terrainRoot.transform.Find("_COLLIDERS/THE Terrain Main COLLIDER");
                if (mainCol != null)
                    _terrainMainCollider = mainCol.GetComponent<Collider>();
            }

            if (_cachedDayRoot == null)
                _cachedDayRoot = GameObject.Find("/DAY");
            if (_cachedRoomsRoot == null)
                _cachedRoomsRoot = GameObject.Find("/ROOMS");

            // Discover overlapping vanilla terrain hills, NW/NE clutter, Court Cliff vista & East Rank 9 facade once per day via O(depth) Transform.Find
            if (!_terrainMeshLookupDone && terrainRoot != null && _cachedRoomsRoot != null)
            {
                _terrainMeshLookupDone = true;
                Transform terrainTf = terrainRoot.transform;
                CacheTerrainHillMeshFilter(terrainTf, "WEST SECTOR/Terrain - West ");
                CacheTerrainHillMeshFilter(terrainTf, "WEST SECTOR/Terrain - West  Top - just recieve");
                CacheTerrainHillMeshFilter(_cachedRoomsRoot.transform, "Room 46 Terrain/Terrain - West ");
                if (_cachedDayRoot != null)
                    CacheTerrainHillMeshFilter(_cachedDayRoot.transform, "_Clocktower - Roofview/Terrain - West ");

                CacheChildMeshFilter(_terrainIntruderMeshFilters, terrainTf, "WEST SECTOR/_NORTH RIVER/Terrain - DriveWAY/Real Drive/BAKE LAYERS/_Combined Mesh [NO LIGHT]");
                CacheChildMeshFilter(_terrainIntruderMeshFilters, terrainTf, "DRIVE SECTOR/ALWAYS ON/ONLY FROM HOUSE/BAKE LAYERS/_Combined Mesh [WATER - Shadows Only]");
                CacheChildMeshFilter(_terrainIntruderMeshFilters, terrainTf, "DRIVE SECTOR/ALWAYS ON/ONLY FROM ROAD/_Combined Mesh [only from road NO LIGHT]");
            }
            PatchPendingTerrainMeshes();

            // Hide vanilla Clock Tower Roofview placeholders behind Room 46 (using O(depth) Transform.Find!)
            if (_cachedDayRoot != null)
            {
                var roofview = _cachedDayRoot.transform.Find("_Clocktower - Roofview/Roofview");
                if (roofview != null)
                {
                    DisableChild(roofview, "WSideFacade/9");
                    DisableChild(roofview, "WSideFacade/9/Rank9");
                    DisableChild(roofview, "WSideFacade/9/Cube");
                    DisableChild(roofview, "WSideFacade/9/Moon Symbol");
                    DisableChild(roofview, "ESideFacade/8/Rank8 (1)");
                    DisableChild(roofview, "ESideFacade/8/Rank8 (2)");
                    DisableChild(roofview, "WSideFacade/4/Rank4 (1)");
                    DisableChild(roofview, "WSideFacade/4/Rank4 (2)");
                }
            }

            // Hide vanilla Room 46 exterior rock/tree/mountain clutter so looking out Room 46's windows reveals our Belvedere & Reddington!
            if (_cachedRoomsRoot != null)
            {
                var r46Terrain = _cachedRoomsRoot.transform.Find("Room 46 Terrain");
                if (r46Terrain != null)
                {
                    DisableChild(r46Terrain, "Westside");
                    DisableChild(r46Terrain, "East Side");
                    DisableChild(r46Terrain, "House Facade");
                    DisableChild(r46Terrain, "Terrain - West ");
                }
            }

            // Cache Room 46 references (West-window lights are gated per-frame by insideRoom46Interior)
            EnsureRoom46ReferencesCached();
        }

        private void CacheTerrainHillMeshFilter(Transform root, string relPath)
        {
            CacheChildMeshFilter(_terrainHillMeshFilters, root, relPath);
        }

        private static void CacheChildMeshFilter(List<MeshFilter> list, Transform root, string relPath)
        {
            var t = root.Find(relPath);
            if (t == null) return;
            var mf = t.GetComponent<MeshFilter>();
            if (mf != null)
                list.Add(mf);
        }

        private void PatchPendingTerrainMeshes()
        {
            for (int m = 0; m < _terrainHillMeshFilters.Count; m++)
            {
                var mf = _terrainHillMeshFilters[m];
                if (mf == null) continue;
                var src = mf.sharedMesh;
                if (src == null || !src.isReadable) continue;
                int id = src.GetInstanceID();
                if (_patchedTerrainResultIds.Contains(id)) continue;
                if (_patchedTerrainBySourceId.TryGetValue(id, out var cachedHill))
                {
                    if (cachedHill != null) mf.sharedMesh = cachedHill;
                    continue;
                }

                try
                {
                    var verts = src.vertices;
                    Transform tf = mf.transform;
                    int lowered = 0;
                    const float targetY = -22.0f;

                    // 1. Depress the entire northern & NE cliff-rim green hill (X=4..98, Z=97.5..160) cleanly below our -19.5m bastion
                    //    so zero lumpy green mounds bulge up behind the Moon-Dial Gazebo or block the sheer valley & Reddington panorama!
                    for (int i = 0; i < verts.Length; i++)
                    {
                        Vector3 wp = tf.TransformPoint(verts[i]);
                        if (wp.x >= 4.0f && wp.x <= 98.0f && wp.z >= 97.5f && wp.z <= 160.0f && wp.y > targetY)
                        {
                            wp.y = targetY;
                            verts[i] = tf.InverseTransformPoint(wp);
                            lowered++;
                        }
                    }

                    // 2. Catch any wide spanning low-poly triangle whose face still cuts above our terrace slab or sheer cliff rim
                    int subCount = src.subMeshCount;
                    for (int s = 0; s < subCount; s++)
                    {
                        var tris = src.GetTriangles(s);
                        for (int ti = 0; ti < tris.Length; ti += 3)
                        {
                            int i0 = tris[ti], i1 = tris[ti + 1], i2 = tris[ti + 2];
                            Vector3 p0 = tf.TransformPoint(verts[i0]);
                            Vector3 p1 = tf.TransformPoint(verts[i1]);
                            Vector3 p2 = tf.TransformPoint(verts[i2]);

                            if (Mathf.Max(p0.x, Mathf.Max(p1.x, p2.x)) < 6.0f || Mathf.Min(p0.x, Mathf.Min(p1.x, p2.x)) > 96.0f) continue;
                            if (Mathf.Max(p0.z, Mathf.Max(p1.z, p2.z)) < 98.0f || Mathf.Min(p0.z, Mathf.Min(p1.z, p2.z)) > 158.0f) continue;
                            if (Mathf.Max(p0.y, Mathf.Max(p1.y, p2.y)) <= -0.10f) continue;

                            if (p0.x >= 2.0f && p0.x <= 105.0f && p0.z >= 95.5f && p0.z <= 170.0f && p0.y > targetY) { p0.y = targetY; verts[i0] = tf.InverseTransformPoint(p0); lowered++; }
                            if (p1.x >= 2.0f && p1.x <= 105.0f && p1.z >= 95.5f && p1.z <= 170.0f && p1.y > targetY) { p1.y = targetY; verts[i1] = tf.InverseTransformPoint(p1); lowered++; }
                            if (p2.x >= 2.0f && p2.x <= 105.0f && p2.z >= 95.5f && p2.z <= 170.0f && p2.y > targetY) { p2.y = targetY; verts[i2] = tf.InverseTransformPoint(p2); lowered++; }
                        }
                    }

                    if (lowered > 0)
                    {
                        var patched = Object.Instantiate(src);
                        patched.name = src.name + "_CotR_BelvedereCut";
                        patched.hideFlags = HideFlags.DontUnloadUnusedAsset;
                        patched.vertices = verts;
                        patched.RecalculateNormals();
                        patched.RecalculateBounds();
                        mf.sharedMesh = patched;
                        _patchedTerrainBySourceId[id] = patched;
                        _patchedTerrainResultIds.Add(patched.GetInstanceID());
                        ExpansionCore.DebugInfo($"[Belvedere] Depressed clipping terrain hill on '{mf.gameObject.name}' ({lowered} verts lowered).");
                    }
                    else
                    {
                        _patchedTerrainBySourceId[id] = null;
                    }
                }
                catch (Exception ex)
                {
                    ExpansionCore.Log.Warning($"[Belvedere] Terrain depression on '{mf.gameObject.name}' failed: {ex.Message}");
                }
            }

            // Sink NW Addressables combined-mesh rock/bush clutter ('west drive NO LIGHT') poking into X[8.0..21.5], Z[114.0..120.5]
            for (int m = 0; m < _terrainIntruderMeshFilters.Count; m++)
            {
                var mf = _terrainIntruderMeshFilters[m];
                if (mf == null) continue;
                var src = mf.sharedMesh;
                if (src == null || !src.isReadable) continue;
                int id = src.GetInstanceID();
                if (_patchedTerrainResultIds.Contains(id)) continue;
                if (_patchedTerrainBySourceId.TryGetValue(id, out var cachedClear))
                {
                    if (cachedClear != null) mf.sharedMesh = cachedClear;
                    continue;
                }

                try
                {
                    var verts = src.vertices;
                    Transform tf = mf.transform;
                    int cleared = 0;

                    for (int i = 0; i < verts.Length; i++)
                    {
                        Vector3 wp = tf.TransformPoint(verts[i]);
                        if (wp.x >= 8.0f && wp.x <= 21.5f && wp.z >= 114.0f && wp.z <= 120.5f && wp.y >= -2.0f && wp.y <= 9.5f)
                        {
                            wp.y = -3.50f;
                            verts[i] = tf.InverseTransformPoint(wp);
                            cleared++;
                        }
                        else if (wp.x >= 45.0f && wp.x <= 105.0f && wp.z >= 96.5f && wp.z <= 150.0f && wp.y > -20.0f)
                        {
                            wp.y = -22.0f;
                            verts[i] = tf.InverseTransformPoint(wp);
                            cleared++;
                        }
                    }

                    if (cleared > 0)
                    {
                        var patched = Object.Instantiate(src);
                        patched.name = src.name + "_CotR_BelvedereCleared";
                        patched.hideFlags = HideFlags.DontUnloadUnusedAsset;
                        patched.vertices = verts;
                        patched.RecalculateBounds();
                        mf.sharedMesh = patched;
                        _patchedTerrainBySourceId[id] = patched;
                        _patchedTerrainResultIds.Add(patched.GetInstanceID());
                        ExpansionCore.DebugInfo($"[Belvedere] Cleared NW clutter on '{mf.gameObject.name}' ({cleared} verts sunk).");
                    }
                    else
                    {
                        _patchedTerrainBySourceId[id] = null;
                    }
                }
                catch (Exception ex)
                {
                    ExpansionCore.Log.Warning($"[Belvedere] NW clutter clear on '{mf.gameObject.name}' failed: {ex.Message}");
                }
            }
        }

        private static void DisableChild(Transform root, string relPath)
        {
            var t = root.Find(relPath);
            if (t != null && t.gameObject.activeSelf)
                t.gameObject.SetActive(false);
        }

        /// <summary>
        /// Spawns a cloned vanilla Red Letter 3D envelope (<c>Red Envelope</c>, same mesh &amp; Bequest
        /// detail shader as the Office / Underground safes) recolored Mt. Holly Blue flush on the
        /// Gazebo wrought-iron tabletop. Named <see cref="MaryLetterDocName"/> so native
        /// <c>/UI OVERLAY CAM/UI Documents</c> lifts it off the table on open and restores it on close!
        /// </summary>
        private static GameObject SpawnGazeboBlueLetterProp(Transform parent)
            => SpawnClonedEnvelopeProp(
                parent,
                MaryLetterDocName,
                "BlueEnvelope_Mesh",
                LocalMaryLetterPos,
                Quaternion.Euler(0f, 32f, 0f),
                0.80f,
                MaryBlueEnvelopeColor);

        private static GameObject SpawnBuriedSketchLetterProp(Transform parent)
            => SpawnClonedEnvelopeProp(
                parent,
                BuriedSketchDocName,
                "BuriedSketchEnvelope_Mesh",
                new Vector3(LocalDigBedPos.x + 0.04f, 0.214f, LocalDigBedPos.z - 0.03f),
                Quaternion.Euler(6f, 214f, -4f),
                0.95f,
                new Color(0.88f, 0.83f, 0.72f, 1f));

        private static GameObject SpawnClonedEnvelopeProp(
            Transform parent,
            string anchorName,
            string meshChildName,
            Vector3 localPos,
            Quaternion localRot,
            float scale,
            Color tint)
        {
            var anchor = new GameObject(anchorName);
            anchor.transform.SetParent(parent, false);
            anchor.transform.localPosition = localPos;
            anchor.transform.localRotation = localRot;
            anchor.transform.localScale = Vector3.one * scale;

            GameObject envSrc = null;
            var ug = ExpansionSceneCache.GetUndergroundRoot();
            Transform wtEnv = ug != null
                ? ug.transform.Find("WATCH TOWERS/_CULLABLE Watch Tower/_GAMEPLAY/Safe Content/RED LETTER UNDERGROUND - doc/Red Envelope")
                : null;
            if (wtEnv != null)
                envSrc = wtEnv.gameObject;

            if (envSrc == null)
            {
                var all = Resources.FindObjectsOfTypeAll<Transform>(); // perf-ok: one-shot on Belvedere build
                for (int i = 0; i < all.Length; i++)
                {
                    var tr = all[i];
                    if (tr != null && string.Equals(tr.name, "Red Envelope", StringComparison.Ordinal) && tr.GetComponent<MeshFilter>() != null)
                    {
                        envSrc = tr.gameObject;
                        break;
                    }
                }
            }

            if (envSrc == null)
            {
                ExpansionCore.Log.Warning($"[Belvedere] Vanilla 'Red Envelope' mesh not found for '{anchorName}'.");
                return anchor;
            }

            int lightLayer = LayerMask.NameToLayer("Light Layer 1");
            int noLightLayer = LayerMask.NameToLayer("NO LIGHT");

            var cloneGo = Object.Instantiate(envSrc, anchor.transform, false);
            cloneGo.name = meshChildName;
            cloneGo.SetActive(true);
            cloneGo.transform.localPosition = Vector3.zero;
            cloneGo.transform.localRotation = Quaternion.identity;
            cloneGo.transform.localScale = Vector3.one;

            var fsms = cloneGo.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
                if (fsms[i] != null) Object.Destroy(fsms[i]);
            var cols = cloneGo.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++)
                if (cols[i] != null) Object.Destroy(cols[i]);
            var lights = cloneGo.GetComponentsInChildren<Light>(true);
            for (int i = 0; i < lights.Length; i++)
                if (lights[i] != null) Object.Destroy(lights[i]);

            var tfs = cloneGo.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < tfs.Length; i++)
            {
                var t = tfs[i];
                if (t == null) continue;
                bool isOut = t.name != null && t.name.StartsWith("OUT_", StringComparison.OrdinalIgnoreCase);
                if (isOut && noLightLayer >= 0) t.gameObject.layer = noLightLayer;
                else if (!isOut && lightLayer >= 0) t.gameObject.layer = lightLayer;
            }

            NativeDocumentHelper.ApplyEnvelopeColorTint(cloneGo, tint, disableLightProbes: false);

            var mrs = cloneGo.GetComponentsInChildren<MeshRenderer>(true);
            for (int i = 0; i < mrs.Length; i++)
            {
                if (mrs[i] == null) continue;
                mrs[i].enabled = true;
                mrs[i].shadowCastingMode = ShadowCastingMode.On;
                mrs[i].receiveShadows = true;
            }

            // Seat bottom face cleanly flush onto the supporting surface
            var mf = cloneGo.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null)
            {
                float minY = mf.sharedMesh.bounds.min.y;
                if (minY < 0f)
                    cloneGo.transform.localPosition = new Vector3(0f, -minY + 0.002f, 0f);
            }

            return anchor;
        }

        private static bool IsBelvedereUnlocked =>
            ExpansionSaveState.Current.Room46BelvedereUnlocked ||
            PermanentUnlockManager.IsUnlocked(BelvedereUnlockId);

    }
}
