using System;
using System.Collections.Generic;
using System.Reflection;
using BluePrinceFramework.Assets;
using Il2Cpp;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion
{
    /// <summary>
    /// Covers interior-facing windows of rooms drafted off the manor edge via the Fenn Aries
    /// Evidence Folder (e.g., Veranda, Terrace, Patio, Greenhouse, Corridor, Bedroom)
    /// with the Cold War Variant 1A "Iconic Ministry Barricade" (3D staggered corrugated cardboard
    /// & charcoal panels, riveted bolted black-iron bracing rails with crimson clamps, stark
    /// crimson // upright-pentagon // quarantine bands, and a pinned beige redacted Seizure Notice)
    /// rendered with native Bequest__MasterMaterial + inverted-hull ink outlines, plus a blackout
    /// backing & solid safety collider—while guaranteeing entry and connecting doorways are NEVER sealed.
    /// (Secret Garden is explicitly skipped per design.)
    /// </summary>
    internal static class FennAriesWindowTape
    {
        private const string TapeRootName = "CotR_FennAriesWindowTape";

        // Strictly edge-only / open-balcony rooms that expose full exterior voids if placed off the manor perimeter
        // (Note: Solarium is an enclosed skylight sunroom with WallType.Closed on N/E/W and drafts in interior tiers.)
        private static readonly HashSet<string> StrictlyEdgeWindowRooms = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "VERANDA", "TERRACE", "PATIO", "GREENHOUSE", "CONSERVATORY", "MORNING ROOM"
        };

        // Known vanilla/custom rooms with exterior windows or open exterior facades (fallback if WallType isn't Window)
        private static readonly HashSet<string> KnownWindowedRooms = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "VERANDA", "TERRACE", "PATIO", "GREENHOUSE", "CONSERVATORY",
            "MORNING ROOM", "CORRIDOR", "BEDROOM", "BOUDOIR", "DRAWING ROOM", "DINING ROOM",
            "EAST WING HALL", "WEST WING HALL", "MASTER BEDROOM", "PARLOR", "STUDY",
            "GARAGE", "HER LADYSHIP'S CHAMBER",
            "BOOKSHOP", "BUNK ROOM", "CLASSROOM", "CONFERENCE ROOM", "DORMITORY", "DOVECOTE",
            "DRAFTING STUDIO", "FOYER", "GUEST BEDROOM", "GYMNASIUM", "KITCHEN", "LABORATORY",
            "LAVATORY", "LIBRARY", "MAID'S CHAMBER", "MAIDS CHAMBER", "MUSIC ROOM", "NURSERY",
            "OFFICE", "PANTRY", "SERVANT'S QUARTERS", "SPARE ROOM"
        };

        // Canonical physical local wall directions inside a 10x10m room tile:
        // physSide: 0 = -Z, 1 = -X, 2 = +Z, 3 = +X
        private static readonly Vector3[] PhysLocalDirs =
        {
            Vector3.back,    // 0: -Z
            Vector3.left,    // 1: -X
            Vector3.forward, // 2: +Z
            Vector3.right    // 3: +X
        };

        private static readonly Vector3[] PhysLocalRight =
        {
            Vector3.left,    // 0
            Vector3.forward, // 1
            Vector3.right,   // 2
            Vector3.back     // 3
        };

        public static bool IsStrictlyEdgeWindowRoom(string cleanRoomName)
        {
            return !string.IsNullOrEmpty(cleanRoomName) && StrictlyEdgeWindowRooms.Contains(cleanRoomName);
        }

        private const string BarricadeObjResource = "BluePrinceExpansion.Props.fenn_barricade_1a.obj";
        private const string BarricadeTexResource = "BluePrinceExpansion.Props.fenn_barricade_1a_tex.png";
        private const float BarricadeOutlineThickness = 0.0085f;

        private static Mesh _barricadeMesh;
        private static Mesh _barricadeHullMesh;
        private static List<string> _barricadeGroups;
        private static Texture2D _barricadeTex;
        private static Material[] _barricadeMats;
        private static Material _outlineMat;
        private static Material _backingMat;
        private static bool _barricadeUsesBequest;

        /// <summary>
        /// Inspects a room placed via the Evidence Folder and seals every interior-facing window wall
        /// with matte criss-crossing red Fenn Aries evidence/police tape + blackout backing.
        /// Uses verified physical local wall axes and world-space direction checks so entry doorways
        /// and exterior perimeter windows are never falsely taped.
        /// </summary>
        public static int ApplyIfNeeded(
            Transform roomRoot,
            string cleanRoomName,
            int col,
            int rank,
            int rotSteps,
            bool[] prefabDoors,
            bool[] prefabWindows,
            bool fromRoomEntry = false)
        {
            if (roomRoot == null) return 0;
            if (string.Equals(cleanRoomName, "SECRET GARDEN", StringComparison.OrdinalIgnoreCase))
                return 0;

            // Skip if already taped
            if (roomRoot.Find(TapeRootName) != null) return 0;

            // Indexed in physical local axes: 0=-Z, 1=-X, 2=+Z, 3=+X
            bool[] windowSides = new bool[4];
            bool[] doorSides = new bool[4];

            // Determine whether Room.WallNorth..WallWest maps to (-Z,-X,+Z,+X) [offset=0, Corridor/Veranda]
            // or (+Z,+X,-Z,-X) [offset=2, Greenhouse-style standard Unity prefabs].
            int metaOffset = DetectRoomMetaLocalOffset(roomRoot);

            // 1. Prefer live Room component on the spawned instance
            var roomComp = roomRoot.GetComponent<Room>();
            if (roomComp != null)
            {
                WallType[] wt = { roomComp.WallNorth, roomComp.WallEast, roomComp.WallSouth, roomComp.WallWest };
                for (int i = 0; i < 4; i++)
                {
                    int phys = (i + metaOffset) & 3;
                    if (wt[i] == WallType.Door) doorSides[phys] = true;
                    if (wt[i] == WallType.Window) windowSides[phys] = true;
                }
            }
            else if (prefabDoors != null && prefabWindows != null)
            {
                for (int i = 0; i < 4; i++)
                {
                    int phys = (i + metaOffset) & 3;
                    if (prefabDoors[i]) doorSides[phys] = true;
                    if (prefabWindows[i]) windowSides[phys] = true;
                }
            }

            // 2. Always verify active _GAMEPLAY/_DOORS by their actual physical local positions
            ReadActiveDoorsFromHierarchy(roomRoot, doorSides);

            // 3. Detect neighboring-room doors / doorway frames at each wall threshold (protects 1-door
            //    dead-end entry doorways like Greenhouse whose own incoming door is disabled/omitted!)
            DetectDoorwaysFromNearbyColliders(roomRoot, doorSides);

            // 4. When triggered upon stepping into a room, protect the doorway threshold the player just crossed
            if (fromRoomEntry)
                ProtectPlayerEntrySide(roomRoot, doorSides);

            // Vanilla WINDOW SWAP (e.g., Veranda / Corridor / Terrace / Patio) can rotate _CULLABLE 180° in local Y
            // after spawning without mutating Room.WallNorth..WallWest; mirror windowSides if the interior flipped!
            if (IsInteriorGeometryFlipped180(roomRoot))
            {
                bool[] flipped = { windowSides[2], windowSides[3], windowSides[0], windowSides[1] };
                for (int i = 0; i < 4; i++)
                    windowSides[i] = flipped[i];
            }

            // 5. Union with live geometry & open-wall detection on known windowed / open-porch rooms
            //    (catches Veranda/Terrace/Patio open railings even if WallType is Wall or WINDOW SWAP swapped visuals!)
            if (!string.IsNullOrEmpty(cleanRoomName) && KnownWindowedRooms.Contains(cleanRoomName))
            {
                DetectWindowSidesFromGeometry(roomRoot, cleanRoomName, doorSides, windowSides);
            }

            int tapedCount = 0;
            Transform tapeContainer = null;
            float lastWallDist = 4.58f;

            for (int physSide = 0; physSide < 4; physSide++)
            {
                if (!windowSides[physSide] || doorSides[physSide]) continue;

                // Resolve exact world cardinal direction directly from roomRoot.TransformDirection (immune to 180° rotSteps mismatches!)
                int worldSide = GetWorldSideFromPhysicalLocal(roomRoot, physSide);
                if (IsFacingExteriorPerimeter(col, rank, worldSide))
                    continue; // Legitimately faces outside the manor — leave window clear!

                if (tapeContainer == null)
                {
                    var holder = new GameObject(TapeRootName);
                    tapeContainer = holder.transform;
                    tapeContainer.SetParent(roomRoot, false);
                    tapeContainer.localPosition = Vector3.zero;
                    tapeContainer.localRotation = Quaternion.identity;
                    tapeContainer.localScale = Vector3.one;
                }

                lastWallDist = BuildTapeWallOnLocalSide(roomRoot, tapeContainer, physSide, cleanRoomName);
                tapedCount++;
            }

            if (tapedCount > 0)
            {
                ExpansionCore.DebugInfo($"[FennAriesWindowTape] Sealed {tapedCount} interior-facing window wall(s) on '{cleanRoomName}' at grid ({col},{rank}) rot={rotSteps * 90}° (metaOff={metaOffset}, wallDist={lastWallDist:F2}m).");
            }
            return tapedCount;
        }

        private static int GetWorldSideFromPhysicalLocal(Transform roomRoot, int physSide)
        {
            Vector3 wd = roomRoot.TransformDirection(PhysLocalDirs[physSide]);
            if (Mathf.Abs(wd.z) >= Mathf.Abs(wd.x))
                return wd.z >= 0f ? 0 : 2; // +Z = World North (0), -Z = World South (2)
            return wd.x >= 0f ? 1 : 3;     // +X = World East (1),  -X = World West (3)
        }

        private static int PhysSideFromLocalPoint(Vector3 lp)
        {
            if (Mathf.Abs(lp.z) >= Mathf.Abs(lp.x))
                return lp.z <= 0f ? 0 : 2; // -Z = 0, +Z = 2
            return lp.x <= 0f ? 1 : 3;     // -X = 1, +X = 3
        }

        /// <summary>
        /// Locates a room's _GAMEPLAY root (or a relative child under it), tolerating vanilla trailing whitespace
        /// or casing variants such as Aquarium's "_GAMEPLAY ".
        /// </summary>
        internal static Transform FindGameplayChild(Transform roomRoot, string subPath = null)
        {
            if (roomRoot == null) return null;
            Transform gp = roomRoot.Find("_GAMEPLAY");
            if (gp == null)
            {
                int cc = roomRoot.childCount;
                for (int i = 0; i < cc; i++)
                {
                    var ch = roomRoot.GetChild(i);
                    if (ch != null && string.Equals((ch.name ?? "").Trim(), "_GAMEPLAY", StringComparison.OrdinalIgnoreCase))
                    {
                        gp = ch;
                        break;
                    }
                }
            }
            if (gp == null || string.IsNullOrEmpty(subPath)) return gp;
            return gp.Find(subPath);
        }

        private static bool TryParseDoorOrDeadEndSide(string childName, string suffix, out int sideIdx)
        {
            sideIdx = -1;
            if (string.IsNullOrEmpty(childName)) return false;
            string s = childName.Trim();
            // Matches exact "N Door" / "W DeadEnd" as well as prefixed variants like "L4 W Door"
            string[] tokens = { "N " + suffix, "E " + suffix, "S " + suffix, "W " + suffix };
            for (int i = 0; i < 4; i++)
            {
                string tok = tokens[i];
                if (s.Equals(tok, StringComparison.OrdinalIgnoreCase) ||
                    s.EndsWith(" " + tok, StringComparison.OrdinalIgnoreCase))
                {
                    sideIdx = i;
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Inspects _GAMEPLAY/_DOORS and _GAMEPLAY/DeadEnds (including inactive children and "_GAMEPLAY "
        /// trailing-space variants like Aquarium) to determine whether this room prefab places N/E/S/W at
        /// (-Z,-X,+Z,+X) [offset 0] or (+Z,+X,-Z,-X) [offset 2].
        /// </summary>
        internal static int DetectRoomMetaLocalOffset(Transform roomRoot)
        {
            // Garage has rotated WallEast=Door / WallWest=Window metadata on standard Unity axes (+X=E, -X=W),
            // while its leftover _GAMEPLAY/DeadEnds (N/W) still sit on the unrotated Corridor axes.
            if (FindGameplayChild(roomRoot, "Garage Door L1") != null)
                return 2;

            Transform doors = FindGameplayChild(roomRoot, "_DOORS");
            if (doors != null)
            {
                for (int c = 0; c < doors.childCount; c++)
                {
                    var d = doors.GetChild(c);
                    if (d == null || !TryParseDoorOrDeadEndSide(d.name, "Door", out int dirIdx)) continue;
                    Vector3 lp = roomRoot.InverseTransformPoint(d.position);
                    if (Mathf.Abs(lp.x) < 2.0f && Mathf.Abs(lp.z) < 2.0f) continue;
                    int phys = PhysSideFromLocalPoint(lp);
                    return ((phys - dirIdx) % 4 + 4) % 4;
                }
            }

            Transform deadEnds = FindGameplayChild(roomRoot, "DeadEnds");
            if (deadEnds != null)
            {
                for (int c = 0; c < deadEnds.childCount; c++)
                {
                    var de = deadEnds.GetChild(c);
                    if (de == null || !TryParseDoorOrDeadEndSide(de.name, "DeadEnd", out int dirIdx)) continue;
                    Vector3 lp = roomRoot.InverseTransformPoint(de.position);
                    if (Mathf.Abs(lp.x) < 2.0f && Mathf.Abs(lp.z) < 2.0f) continue;
                    int phys = PhysSideFromLocalPoint(lp);
                    return ((phys - dirIdx) % 4 + 4) % 4;
                }
            }

            return 0;
        }

        private static bool IsFacingExteriorPerimeter(int col, int rank, int worldSide)
        {
            return worldSide switch
            {
                0 => rank >= 8, // North outer wall (Rank 9)
                1 => col >= 4,  // East outer wall (Col E)
                2 => rank <= 0, // South outer wall (Rank 1)
                3 => col <= 0,  // West outer wall (Col A)
                _ => false
            };
        }

        private static void ReadActiveDoorsFromHierarchy(Transform roomRoot, bool[] doorSides)
        {
            var doors = FindGameplayChild(roomRoot, "_DOORS");
            if (doors == null) return;
            for (int i = 0; i < doors.childCount; i++)
            {
                var d = doors.GetChild(i);
                if (d == null || !d.gameObject.activeSelf) continue;
                Vector3 lp = roomRoot.InverseTransformPoint(d.position);
                if (Mathf.Abs(lp.x) < 2.0f && Mathf.Abs(lp.z) < 2.0f) continue;
                doorSides[PhysSideFromLocalPoint(lp)] = true;
            }
        }

        /// <summary>
        /// One-shot physics overlap around each wall's center doorway threshold to detect adjacent rooms'
        /// doors or this room's doorway frame/hinges—guaranteeing an incoming entry doorway is never taped.
        /// </summary>
        private static void DetectDoorwaysFromNearbyColliders(Transform roomRoot, bool[] doorSides)
        {
            Vector3 roomCenter = roomRoot.position;
            Vector3 halfExtents = new Vector3(0.95f, 1.15f, 0.95f);

            for (int physSide = 0; physSide < 4; physSide++)
            {
                if (doorSides[physSide]) continue;

                Vector3 worldDir = roomRoot.TransformDirection(PhysLocalDirs[physSide]).normalized;
                Vector3 probeCenter = roomCenter + worldDir * 4.75f + new Vector3(0f, 1.35f, 0f);
                var hits = Physics.OverlapBox(probeCenter, halfExtents, Quaternion.identity, ~0, QueryTriggerInteraction.Collide);
                if (hits == null) continue;

                for (int i = 0; i < hits.Length; i++)
                {
                    var col = hits[i];
                    if (col == null) continue;
                    if (HasDoorAncestorName(col.transform))
                    {
                        doorSides[physSide] = true;
                        break;
                    }
                }
            }
        }

        private static bool HasDoorAncestorName(Transform t)
        {
            for (int depth = 0; depth < 4 && t != null; depth++, t = t.parent)
            {
                string n = t.name;
                if (string.IsNullOrEmpty(n)) continue;
                if (n.IndexOf("DeadEnd", StringComparison.OrdinalIgnoreCase) >= 0) return false;
                // Exclude non-doorway helpers like Morning Room's "door click blocker" and Garage's exterior roll-up "Garage Door"
                if (n.IndexOf("Blocker", StringComparison.OrdinalIgnoreCase) >= 0) return false;
                if (n.IndexOf("Garage", StringComparison.OrdinalIgnoreCase) >= 0) return false;
                if (n.IndexOf("Window", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (n.IndexOf("Door", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private static void ProtectPlayerEntrySide(Transform roomRoot, bool[] doorSides)
        {
            var playerTf = ExpansionSceneCache.GetPlayerTransform();
            if (playerTf == null) return;

            Vector3 rel = playerTf.position - roomRoot.position;
            if (Mathf.Abs(rel.x) > 5.4f || Mathf.Abs(rel.z) > 5.4f || Mathf.Abs(rel.y) > 3.2f)
                return;

            Vector3 relFlat = new Vector3(rel.x, 0f, rel.z);
            for (int physSide = 0; physSide < 4; physSide++)
            {
                if (doorSides[physSide]) continue;
                Vector3 worldDir = roomRoot.TransformDirection(PhysLocalDirs[physSide]).normalized;
                Vector3 worldRight = roomRoot.TransformDirection(PhysLocalRight[physSide]).normalized;
                float along = Vector3.Dot(relFlat, worldDir);
                float lateral = Mathf.Abs(Vector3.Dot(relFlat, worldRight));
                if (along >= 2.2f && lateral <= 1.55f)
                {
                    doorSides[physSide] = true;
                }
            }
        }

        private static readonly string[] WindowSwapPaths =
        {
            "_CULLABLE/_NON STATIC/WINDOW SWAP",
            "_CULLABLE/_NON STATIC/Window Swap",
            "_CULLABLE/_NON STATIC/Windows Swap",
            "_CULLABLE/_NON STATIC/WindowSwap",
            "_CULLABLE/_NON STATIC/WINDOWSWAP",
            "_CULLABLE/_Non Static/Window Swap",
            "_NON STATIC/WINDOW SWAP",
            "_NON_STATIC/Window Swap",
            "_NONSTATIC/WINDOW SWAP"
        };

        private static bool IsInteriorGeometryFlipped180(Transform roomRoot)
        {
            // Only flip windowSides when the room actually carries a vanilla WINDOW SWAP FSM that rotated
            // _CULLABLE or _CULLABLE/_NON STATIC 180° in world yaw relative to _GAMEPLAY without mutating
            // Room.WallNorth..WallWest. Comparing world eulerAngles.y avoids false positives when _NON STATIC
            // has localEulerAngles.y=0 inside a 180°-rotated _CULLABLE (Morning Room) or on rooms without
            // WINDOW SWAP (Garage).
            bool hasWindowSwap = false;
            for (int i = 0; i < WindowSwapPaths.Length; i++)
            {
                if (roomRoot.Find(WindowSwapPaths[i]) != null)
                {
                    hasWindowSwap = true;
                    break;
                }
            }
            if (!hasWindowSwap)
                return false;

            var gameplay = FindGameplayChild(roomRoot);
            float gameplayWorldYaw = gameplay != null ? gameplay.eulerAngles.y : roomRoot.eulerAngles.y;

            var cullable = roomRoot.Find("_CULLABLE");
            if (cullable != null && Mathf.Abs(Mathf.DeltaAngle(cullable.eulerAngles.y, gameplayWorldYaw)) > 150f)
                return true;
            var nonStatic = roomRoot.Find("_CULLABLE/_NON STATIC")
                ?? roomRoot.Find("_CULLABLE/_Non Static")
                ?? roomRoot.Find("_NON STATIC")
                ?? roomRoot.Find("_NON_STATIC")
                ?? roomRoot.Find("_NONSTATIC");
            if (nonStatic != null && Mathf.Abs(Mathf.DeltaAngle(nonStatic.eulerAngles.y, gameplayWorldYaw)) > 150f)
                return true;
            return false;
        }

        private static bool IsSolidNoWindowName(string n)
        {
            return n.IndexOf("no window", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("no_window", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("nowindow", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("window off", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("windows off", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("shadow only", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("spotlight", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void DetectWindowSidesFromGeometry(Transform roomRoot, string cleanRoomName, bool[] doorSides, bool[] windowSides)
        {
            var renderers = roomRoot.GetComponentsInChildren<Renderer>(false);
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null) continue;
                // Ignore tiny interior props (bottles, lamps, frames) so they never falsely flag a solid wall
                if (r.bounds.size.sqrMagnitude < 0.55f) continue;
                string n = r.gameObject.name;
                // CRITICAL: Vanilla WINDOW SWAP names solid opaque walls "NO WINDOWS" / "N_Wall_NO_WINDOW" / "Windows OFF"!
                // Never mistake a solid no-window wall mesh (or shadow-only/spotlight helper) for an open window.
                if (IsSolidNoWindowName(n)) continue;
                bool isArchitecturalWindow =
                    n.IndexOf("window", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("blind", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("shutter", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("railing", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("fence", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("balcon", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("balust", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("porch", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("veranda", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("lattice", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isGlass = !isArchitecturalWindow && n.IndexOf("glass", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!isArchitecturalWindow && !isGlass) continue;

                Vector3 lp = roomRoot.InverseTransformPoint(r.bounds.center);
                // Narrow hallways / porches (East/West Wing Hall ±1.58m, Corridor ±1.89m, Veranda ±2.57m) sit well inside ±3.0m,
                // while generic "glass" props (tables/cases) keep the stricter 3.0m perimeter cutoff to avoid false wall flags.
                float minDist = (isArchitecturalWindow && (r.bounds.size.y >= 1.0f || r.bounds.size.sqrMagnitude >= 1.5f)) ? 1.25f : 3.0f;
                if (Mathf.Abs(lp.x) < minDist && Mathf.Abs(lp.z) < minDist) continue;

                int physSide = PhysSideFromLocalPoint(lp);
                if (!doorSides[physSide])
                    windowSides[physSide] = true;
            }

            // On strictly open-sided / edge-only rooms (Veranda, Terrace, Patio, Greenhouse, Conservatory, Morning Room),
            // also probe each non-door wall at eye level (Y=2.15m) so wide-open porch bays whose railings sit in a combined mesh
            // are ALWAYS caught regardless of renderer naming or WINDOW SWAP state.
            // Exception: Patio has exactly one open fence side (Room.WallNorth = Window) and a solid 2-story exterior house facade
            // on Room.WallEast = Closed whose Wall Collider stops below eye level — once Patio's Room metadata has already marked
            // its open fence side, do NOT run eye-level open-wall raycasts that falsely tape the solid house wall.
            if (IsStrictlyEdgeWindowRoom(cleanRoomName))
            {
                bool hasAnyWindow = windowSides[0] || windowSides[1] || windowSides[2] || windowSides[3];
                bool skipPatioClosedHouseWall = hasAnyWindow &&
                    string.Equals(cleanRoomName, "PATIO", StringComparison.OrdinalIgnoreCase);

                if (!skipPatioClosedHouseWall)
                    DetectOpenWallsByRaycast(roomRoot, doorSides, windowSides);

                if (!windowSides[0] && !windowSides[1] && !windowSides[2] && !windowSides[3])
                {
                    for (int i = 0; i < 4; i++)
                        if (!doorSides[i]) windowSides[i] = true;
                }
            }
        }

        private static void DetectOpenWallsByRaycast(Transform roomRoot, bool[] doorSides, bool[] windowSides)
        {
            // Wide lateral offsets (±2.2m + 0m) ensure a narrow ~1.3m doorway never triggers openRays >= 2 on its own,
            // while a full open porch/balcony bay (5–8m wide) opens all 3 rays!
            float[] lateralOffsets = { -2.2f, 0f, 2.2f };

            for (int physSide = 0; physSide < 4; physSide++)
            {
                if (doorSides[physSide] || windowSides[physSide]) continue;

                Vector3 worldDir = roomRoot.TransformDirection(PhysLocalDirs[physSide]).normalized;
                int openRays = 0;
                for (int k = 0; k < lateralOffsets.Length; k++)
                {
                    Vector3 originLocal = PhysLocalRight[physSide] * lateralOffsets[k] + new Vector3(0f, 2.15f, 0f);
                    Vector3 originWorld = roomRoot.TransformPoint(originLocal);

                    bool hitOwnWall = false;
                    if (Physics.Raycast(originWorld, worldDir, out var hit, 5.4f, ~0, QueryTriggerInteraction.Ignore))
                    {
                        // Accept solid narrow-room walls starting at 1.35m (e.g. Terrace's solid side walls at 2.56m)
                        // so narrow rooms' solid walls aren't falsely flagged as open balconies!
                        if (hit.transform != null && (hit.transform == roomRoot || hit.transform.IsChildOf(roomRoot)) && hit.distance >= 1.35f)
                            hitOwnWall = true;
                    }
                    if (!hitOwnWall)
                        openRays++;
                }

                // If >= 2 of 3 wide eye-level rays pass straight out past the tile edge with no wall collider, this side is an open balcony/bay!
                if (openRays >= 2)
                    windowSides[physSide] = true;
            }
        }

        /// <summary>
        /// Measures the actual local distance from room center to the window/wall plane on <paramref name="physSide"/>
        /// so narrow rooms (e.g., East/West Wing Hall at ~1.58m, Corridor at ~1.89m, Veranda railing at ~2.57m) place
        /// the evidence tape and blackout backing flush behind their windows instead of floating ~3m out in the void.
        /// </summary>
        private static float MeasureWindowWallDistance(Transform roomRoot, int physSide)
        {
            const float defaultWallDist = 4.58f;
            if (roomRoot == null) return defaultWallDist;

            Vector3 localDir = PhysLocalDirs[physSide];
            Vector3 localRight = PhysLocalRight[physSide];
            Vector3 worldDir = roomRoot.TransformDirection(localDir).normalized;

            float[] lateralOffsets = { -3.0f, -2.0f, -1.0f, 0f, 1.0f, 2.0f, 3.0f };
            float[] eyeHeights = { 1.65f, 2.15f };

            // 1. Primary: one-shot outward raycasts at window/eye level against this room's wall/window colliders
            var wallHits = CollectWallColliderDistances(roomRoot, worldDir, localRight, lateralOffsets, eyeHeights);
            if (wallHits.Count >= 2)
                return Mathf.Clamp(ComputePercentile75(wallHits) + 0.26f, 1.45f, 4.60f);

            // 2. Secondary: waist-high railing raycasts for open-porch rooms (Veranda / Terrace / Patio)
            float[] railingHeights = { 0.72f };
            var railHits = CollectWallColliderDistances(roomRoot, worldDir, localRight, lateralOffsets, railingHeights);
            if (railHits.Count >= 2)
                return Mathf.Clamp(ComputePercentile75(railHits) + 0.26f, 1.45f, 4.60f);

            // 3. Fallback: architectural window / railing renderer bounds on physSide
            var rendHits = new List<float>();
            var renderers = roomRoot.GetComponentsInChildren<Renderer>(false);
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null || r.bounds.size.sqrMagnitude < 0.55f) continue;
                if (IsTapeRootDescendant(r.transform)) continue;

                string n = r.gameObject.name;
                if (IsSolidNoWindowName(n)) continue;
                bool isArchWindowOrRail =
                    n.IndexOf("window", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("railing", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("fence", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("balcon", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("balust", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("porch", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("veranda", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("shutter", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("blind", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("lattice", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!isArchWindowOrRail) continue;

                Vector3 lp = roomRoot.InverseTransformPoint(r.bounds.center);
                float along = Vector3.Dot(lp, localDir);
                if (along < 1.25f || along > 4.85f) continue;

                float latAbs = Mathf.Abs(Vector3.Dot(lp, localRight));
                Vector3 localSize = roomRoot.InverseTransformVector(r.bounds.size);
                float sizeAlong = Mathf.Abs(Vector3.Dot(localSize, localDir));
                float sizeLat = Mathf.Abs(Vector3.Dot(localSize, localRight));
                bool orientedOnSide = (along >= latAbs) || (sizeAlong < sizeLat * 0.65f);
                if (!orientedOnSide) continue;

                rendHits.Add(along);
            }

            if (rendHits.Count > 0)
                return Mathf.Clamp(ComputePercentile75(rendHits) + 0.24f, 1.45f, 4.60f);

            if (wallHits.Count == 1)
                return Mathf.Clamp(wallHits[0] + 0.26f, 1.45f, 4.60f);
            if (railHits.Count == 1)
                return Mathf.Clamp(railHits[0] + 0.26f, 1.45f, 4.60f);

            return defaultWallDist;
        }

        private static List<float> CollectWallColliderDistances(
            Transform roomRoot,
            Vector3 worldDir,
            Vector3 localRight,
            float[] lateralOffsets,
            float[] heights)
        {
            var hitsList = new List<float>();
            for (int hi = 0; hi < heights.Length; hi++)
            {
                float y = heights[hi];
                for (int k = 0; k < lateralOffsets.Length; k++)
                {
                    Vector3 originLocal = localRight * lateralOffsets[k] + new Vector3(0f, y, 0f);
                    Vector3 originWorld = roomRoot.TransformPoint(originLocal);

                    var hits = Physics.RaycastAll(originWorld, worldDir, 4.95f, ~0, QueryTriggerInteraction.Ignore);
                    if (hits == null || hits.Length == 0) continue;

                    float bestDist = float.MaxValue;
                    for (int i = 0; i < hits.Length; i++)
                    {
                        var hit = hits[i];
                        var tf = hit.transform;
                        if (tf == null || (tf != roomRoot && !tf.IsChildOf(roomRoot))) continue;
                        if (IsTapeRootDescendant(tf)) continue;
                        if (hit.distance < 1.15f || hit.distance > 4.88f) continue;
                        if (!IsWallOrWindowCollider(tf)) continue;

                        if (hit.distance < bestDist)
                            bestDist = hit.distance;
                    }

                    if (bestDist < float.MaxValue)
                        hitsList.Add(bestDist);
                }
            }
            return hitsList;
        }

        private static float ComputePercentile75(List<float> values)
        {
            values.Sort();
            int idx = Mathf.Clamp(Mathf.FloorToInt((values.Count - 1) * 0.75f), 0, values.Count - 1);
            return values[idx];
        }

        private static bool IsTapeRootDescendant(Transform t)
        {
            for (int depth = 0; depth < 4 && t != null; depth++, t = t.parent)
            {
                if (string.Equals(t.name, TapeRootName, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        private static bool IsWallOrWindowCollider(Transform t)
        {
            bool matchedWall = false;
            for (int depth = 0; depth < 3 && t != null; depth++, t = t.parent)
            {
                string n = t.name;
                if (string.IsNullOrEmpty(n)) continue;

                // Explicitly exclude interior furniture/props and doorway colliders
                if (n.IndexOf("Chair", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Table", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Desk", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Cart", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Luggage", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Lamp", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Clock", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Frame", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Painting", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Shelf", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Cabinet", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Bed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Couch", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Sofa", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Door", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("DeadEnd", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return false;
                }

                if (n.IndexOf("Wall", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Window", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Glass", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Railing", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Fence", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Balcon", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Balust", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Porch", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Shutter", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Blind", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    matchedWall = true;
                }
            }
            return matchedWall;
        }

        private static float MeasureRoomFloorLocalY(Transform roomRoot, int physSide)
        {
            if (roomRoot == null) return 0f;
            float[] probes = { 0f, 1.8f, 3.0f };
            float maxFloorY = 0f;
            for (int i = 0; i < probes.Length; i++)
            {
                Vector3 localStart = PhysLocalDirs[physSide] * probes[i] + new Vector3(0f, 3.6f, 0f);
                Vector3 worldStart = roomRoot.TransformPoint(localStart);
                var hits = Physics.RaycastAll(worldStart, Vector3.down, 4.2f, ~0, QueryTriggerInteraction.Ignore);
                if (hits == null) continue;
                for (int h = 0; h < hits.Length; h++)
                {
                    var tf = hits[h].transform;
                    if (tf == null || (tf != roomRoot && !tf.IsChildOf(roomRoot))) continue;
                    string n = tf.name ?? "";
                    if (n.IndexOf("Floor", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    float ly = roomRoot.InverseTransformPoint(hits[h].point).y;
                    if (ly > maxFloorY && ly <= 1.9f)
                        maxFloorY = ly;
                }
            }
            return Mathf.Clamp(maxFloorY, 0f, 1.75f);
        }

        private static float BuildTapeWallOnLocalSide(Transform roomRoot, Transform parent, int physSide, string cleanRoomName)
        {
            EnsureBarricadeAssets(roomRoot);

            float wallDist = MeasureWindowWallDistance(roomRoot, physSide);
            float floorLocalY = MeasureRoomFloorLocalY(roomRoot, physSide);
            float pivotY = floorLocalY + 1.65f;

            // Open-sky balconies (Terrace/Patio) use a tidy eave-height blackout sheet instead of a 6.4m monolith jutting into the sky
            bool isOpenSkyBalcony =
                string.Equals(cleanRoomName, "TERRACE", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cleanRoomName, "PATIO", StringComparison.OrdinalIgnoreCase);

            // Physical local wall anchor inside the 10x10m tile:
            // physSide: 0=-Z, 1=-X, 2=+Z, 3=+X.
            // +Z of wallPivot points OUTWARD away from room center; -Z faces INWARD toward player!
            Vector3 wallCenter;
            Quaternion wallRot;
            switch (physSide)
            {
                case 0: // -Z wall -> +Z outward = -Z -> rot 180° (front faces +Z inward)
                    wallCenter = new Vector3(0f, pivotY, -wallDist);
                    wallRot = Quaternion.Euler(0f, 180f, 0f);
                    break;
                case 1: // -X wall -> +Z outward = -X -> rot 270° (front faces +X inward)
                    wallCenter = new Vector3(-wallDist, pivotY, 0f);
                    wallRot = Quaternion.Euler(0f, 270f, 0f);
                    break;
                case 2: // +Z wall -> +Z outward = +Z -> rot 0° (front faces -Z inward)
                    wallCenter = new Vector3(0f, pivotY, wallDist);
                    wallRot = Quaternion.Euler(0f, 0f, 0f);
                    break;
                default: // +X wall -> +Z outward = +X -> rot 90° (front faces -X inward)
                    wallCenter = new Vector3(wallDist, pivotY, 0f);
                    wallRot = Quaternion.Euler(0f, 90f, 0f);
                    break;
            }

            var wallPivot = new GameObject($"TapeWall_{physSide}");
            wallPivot.transform.SetParent(parent, false);
            wallPivot.transform.localPosition = wallCenter;
            wallPivot.transform.localRotation = wallRot;

            // 1. Double-sided deep charcoal blackout backing sheet behind the 3D barricade (+0.17m toward exterior)
            //    Ensures tall vaulted/conservatory glass openings never leak sky above the 3.66m barricade frame.
            float backHeight = isOpenSkyBalcony ? 3.8f : 6.4f;
            float backCenterY = isOpenSkyBalcony ? 0.10f : 0.45f;

            var back = GameObject.CreatePrimitive(PrimitiveType.Quad);
            back.name = "BlackoutBacking";
            back.transform.SetParent(wallPivot.transform, false);
            back.transform.localPosition = new Vector3(0f, backCenterY, 0.17f);
            back.transform.localRotation = Quaternion.identity;
            back.transform.localScale = new Vector3(9.6f, backHeight, 1f);
            var backCol = back.GetComponent<Collider>();
            if (backCol != null) Object.Destroy(backCol);
            var backMr = back.GetComponent<MeshRenderer>();
            if (backMr != null)
            {
                backMr.sharedMaterial = _backingMat;
                backMr.shadowCastingMode = ShadowCastingMode.Off;
            }

            var backOuter = GameObject.CreatePrimitive(PrimitiveType.Quad);
            backOuter.name = "BlackoutBackingOuter";
            backOuter.transform.SetParent(wallPivot.transform, false);
            backOuter.transform.localPosition = new Vector3(0f, backCenterY, 0.19f);
            backOuter.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
            backOuter.transform.localScale = new Vector3(9.6f, backHeight, 1f);
            var backOuterCol = backOuter.GetComponent<Collider>();
            if (backOuterCol != null) Object.Destroy(backOuterCol);
            var backOuterMr = backOuter.GetComponent<MeshRenderer>();
            if (backOuterMr != null)
            {
                backOuterMr.sharedMaterial = _backingMat;
                backOuterMr.shadowCastingMode = ShadowCastingMode.Off;
            }

            // 2. Solid safety collider across the window opening (prevents walking out Veranda/Patio edges into void)
            var blocker = new GameObject("WindowTapeCollider");
            blocker.transform.SetParent(wallPivot.transform, false);
            blocker.transform.localPosition = new Vector3(0f, 0.20f, 0.08f);
            var bc = blocker.AddComponent<BoxCollider>();
            bc.size = new Vector3(8.6f, 3.8f, 0.25f);

            // 3. Variant 1A Cold War "Iconic Ministry Barricade" 3D mesh + crisp inverted-hull ink outlines
            if (_barricadeMesh != null && _barricadeMats != null && _barricadeMats.Length > 0)
            {
                var barGo = new GameObject("MinistryBarricade1A");
                barGo.transform.SetParent(wallPivot.transform, false);
                barGo.transform.localPosition = Vector3.zero;
                barGo.transform.localRotation = Quaternion.identity;
                barGo.transform.localScale = Vector3.one;

                var mf = barGo.AddComponent<MeshFilter>();
                mf.sharedMesh = _barricadeMesh;

                var mr = barGo.AddComponent<MeshRenderer>();
                mr.sharedMaterials = _barricadeMats;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = true;

                if (_barricadeHullMesh != null && _outlineMat != null)
                {
                    var outGo = new GameObject("MinistryBarricade1A_Outline");
                    outGo.transform.SetParent(barGo.transform, false);
                    outGo.transform.localPosition = Vector3.zero;
                    outGo.transform.localRotation = Quaternion.identity;
                    outGo.transform.localScale = Vector3.one;

                    var omf = outGo.AddComponent<MeshFilter>();
                    omf.sharedMesh = _barricadeHullMesh;

                    var omr = outGo.AddComponent<MeshRenderer>();
                    omr.sharedMaterial = _outlineMat;
                    omr.shadowCastingMode = ShadowCastingMode.Off;
                    omr.receiveShadows = false;
                }
            }

            return wallDist;
        }

        private static void EnsureBarricadeAssets(Transform roomRoot)
        {
            if (_backingMat == null)
            {
                Shader unlit = Shader.Find("Unlit/Color") ?? Shader.Find("Sprites/Default");
                _backingMat = new Material(unlit)
                {
                    name = "CotR_FennAriesWindowBackingMat",
                    color = new Color(0.038f, 0.040f, 0.048f, 1f),
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
            }

            if (_barricadeMesh == null)
                LoadEmbeddedBarricadeMesh();

            if (_barricadeTex == null)
                _barricadeTex = LoadEmbeddedTexture(BarricadeTexResource);

            if (_outlineMat == null)
            {
                var nativeOutline = World.TravelMementoDisplay.FindNativeMaterial(roomRoot, "Outline");
                if (nativeOutline != null)
                {
                    _outlineMat = nativeOutline;
                }
                else
                {
                    Shader inkShader = Shader.Find("Unlit/Color") ?? Shader.Find("Sprites/Default");
                    _outlineMat = new Material(inkShader)
                    {
                        name = "CotR_BarricadeOutlineFallback",
                        color = new Color(0.03f, 0.028f, 0.032f, 1f),
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                }
            }

            // Upgrade fallback materials to native Bequest__MasterMaterial as soon as it is available in scene
            if (_barricadeMats != null && _barricadeUsesBequest)
                return;

            var master = World.TravelMementoDisplay.FindNativeMaterial(roomRoot, "Bequest__MasterMaterial");
            if (_barricadeMats != null && master == null)
                return;

            if (_barricadeGroups == null || _barricadeGroups.Count == 0)
                return;

            var mats = new Material[_barricadeGroups.Count];
            for (int i = 0; i < _barricadeGroups.Count; i++)
            {
                string g = _barricadeGroups[i];
                if (master != null)
                {
                    var m = new Material(master)
                    {
                        name = "CotR_FennBarricade1A_" + g,
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                    if (_barricadeTex != null && m.HasProperty("_ColorTex"))
                        m.SetTexture("_ColorTex", _barricadeTex);
                    if (m.HasProperty("_Color"))
                        m.SetColor("_Color", new Color(0.96f, 0.96f, 0.96f, 1f));

                    // Lift toon shadow floor so inward-facing barricades keep rich crimson/cardboard/beige color in shadow
                    if (m.HasProperty("_RampColor1"))
                        m.SetColor("_RampColor1", new Color(0.58f, 0.57f, 0.60f, 1f));

                    float dirt = 0.28f;
                    float hashes = 0.36f;
                    float spec = 0.03f;
                    if (string.Equals(g, "mat_notice", StringComparison.OrdinalIgnoreCase))
                    {
                        dirt = 0.14f;
                        hashes = 0.18f;
                        spec = 0.005f;
                    }
                    else if (string.Equals(g, "mat_crimson", StringComparison.OrdinalIgnoreCase))
                    {
                        dirt = 0.24f;
                        hashes = 0.30f;
                        spec = 0.0f;
                    }
                    else if (string.Equals(g, "mat_cardboard", StringComparison.OrdinalIgnoreCase))
                    {
                        dirt = 0.34f;
                        hashes = 0.44f;
                        spec = 0.0f;
                    }
                    else if (string.Equals(g, "mat_iron", StringComparison.OrdinalIgnoreCase))
                    {
                        dirt = 0.40f;
                        hashes = 0.50f;
                        spec = 0.025f;
                    }

                    if (m.HasProperty("_OpacityDirt")) m.SetFloat("_OpacityDirt", dirt);
                    if (m.HasProperty("_OpacityHashes")) m.SetFloat("_OpacityHashes", hashes);
                    if (m.HasProperty("_SpecularOpacity")) m.SetFloat("_SpecularOpacity", spec);
                    mats[i] = m;
                }
                else
                {
                    Shader fallbackShader = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Texture");
                    var m = new Material(fallbackShader)
                    {
                        name = "CotR_FennBarricade1A_Fallback_" + g,
                        mainTexture = _barricadeTex,
                        color = new Color(0.86f, 0.85f, 0.84f, 1f),
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                    mats[i] = m;
                }
            }

            _barricadeMats = mats;
            _barricadeUsesBequest = master != null;
        }

        private static Texture2D LoadEmbeddedTexture(string resourceName) =>
            EmbeddedAssetLoader.LoadTexture(Assembly.GetExecutingAssembly(), resourceName, mipChain: true, filterMode: FilterMode.Bilinear, wrapMode: TextureWrapMode.Clamp, anisoLevel: 4);

        private static void LoadEmbeddedBarricadeMesh()
        {
            try
            {
                byte[] rawBytes = EmbeddedAssetLoader.ReadBytes(Assembly.GetExecutingAssembly(), BarricadeObjResource);
                if (rawBytes == null || rawBytes.Length == 0)
                {
                    ExpansionCore.Log.Warning($"[FennAriesWindowTape] Embedded mesh not found: '{BarricadeObjResource}'.");
                    return;
                }

                var raw = MeshAssetService.ParseObjPureBcl(rawBytes, new ObjParseOptions
                {
                    Name = "CotR_FennBarricade1A",
                    Axis = ObjAxisConvention.None,
                    DefaultMaterial = "default",
                    UseFileUvs = true,
                    PlanarUvScale = 0f,
                    PlanarUvOffset = 0f,
                    HullThickness = BarricadeOutlineThickness,
                    HullQuantScale = 2000f,
                    SkipOutlineGroup = g => string.Equals(g, "mat_charcoal", StringComparison.OrdinalIgnoreCase),
                    SkipEmptyGroups = false
                });
                var uploaded = MeshAssetService.UploadToUnity("CotR_FennBarricade1A", raw);
                if (uploaded == null || uploaded.MainMesh == null) return;

                var vArr = uploaded.MainMesh.vertices;
                var nArr = uploaded.MainMesh.normals;
                var vertMats = new string[vArr.Length];
                for (int s = 0; s < raw.SubTris.Length; s++)
                {
                    string g = raw.Groups[s];
                    var tris = raw.SubTris[s];
                    for (int t = 0; t < tris.Length; t++) vertMats[tris[t]] = g;
                }
                // Box-project UV2 into Blue Prince's native 4096^2 hand-drawn brushwork atlas
                uploaded.MainMesh.uv2 = ComputeBarricadeUv2(vArr, nArr, vertMats);

                _barricadeMesh = uploaded.MainMesh;
                _barricadeGroups = uploaded.Groups;
                _barricadeHullMesh = uploaded.HullMesh;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[FennAriesWindowTape] Failed loading embedded barricade mesh: {ex.Message}");
            }
        }

        private static Vector2[] ComputeBarricadeUv2(Vector3[] verts, Vector3[] normals, string[] vertMats)
        {
            // Canonical Blue Prince Bequest 4096^2 brushwork atlas swatches
            Rect plainUv2 = Rect.MinMaxRect(0.35f, 0.27f, 0.48f, 0.48f);
            Rect woodUv2  = Rect.MinMaxRect(0.52f, 0.27f, 0.73f, 0.48f);
            Rect roughUv2 = Rect.MinMaxRect(0.77f, 0.27f, 0.98f, 0.48f);

            var uv2 = new Vector2[verts.Length];
            for (int i = 0; i < verts.Length; i++)
            {
                string mat = vertMats[i] ?? "default";
                Rect r = plainUv2;
                if (string.Equals(mat, "mat_cardboard", StringComparison.OrdinalIgnoreCase))
                    r = woodUv2;
                else if (string.Equals(mat, "mat_iron", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(mat, "mat_charcoal", StringComparison.OrdinalIgnoreCase))
                    r = roughUv2;

                Vector3 p = verts[i];
                Vector3 n = normals[i];
                float ax = Mathf.Abs(n.x), ay = Mathf.Abs(n.y), az = Mathf.Abs(n.z);
                Vector2 box = ay >= ax && ay >= az ? new Vector2(p.x, p.z)
                            : ax >= az ? new Vector2(p.z, p.y)
                            : new Vector2(p.x, p.y);

                // Tile gently at ~2.2m period inside swatch interior so brushstrokes never bleed across atlas borders
                float tx = Mathf.Repeat(box.x * 0.45f, 1.0f);
                float ty = Mathf.Repeat(box.y * 0.45f, 1.0f);
                float pad = 0.015f;
                float u = Mathf.Lerp(r.xMin + pad, r.xMax - pad, tx);
                float v = Mathf.Lerp(r.yMin + pad, r.yMax - pad, ty);
                uv2[i] = new Vector2(u, v);
            }
            return uv2;
        }
    }
}
