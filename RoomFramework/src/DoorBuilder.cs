using Il2Cpp;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BluePrinceRooms
{
    /// <summary>
    /// Configures N/E/S/W doors and DeadEnd markers on a cloned Corridor template, and syncs
    /// streamed meshes & light layers onto cloned East/West doors.
    /// </summary>
    internal static class DoorBuilder
    {
        private const string Sides = "NESW";
        private static readonly Vector3[] DoorAt =
        {
            new Vector3(0f, 0f, -4.33f),
            new Vector3(-4.33f, 0f, 0f),
            new Vector3(0f, 0f, 4.33f),
            new Vector3(4.33f, 0f, 0f)
        };
        private static readonly float[] DoorYaw = { 0f, 90f, 180f, 270f };
        private static readonly Vector3[] DeadEndAt =
        {
            new Vector3(0f, 0f, -5f),
            new Vector3(-5f, 0f, 0f),
            new Vector3(0f, 0f, 5f),
            new Vector3(5f, 0f, 0f)
        };

        public static void Configure(Transform room, string openSides, string windowSides = "")
        {
            var doors = room.Find("_GAMEPLAY/_DOORS");
            var deadEnds = room.Find("_GAMEPLAY/DeadEnds");
            var north = doors.Find("N Door");
            var marker = deadEnds.Find("E DeadEnd");
            windowSides = (windowSides ?? "").ToUpperInvariant();

            for (int i = 0; i < 4; i++)
            {
                char side = Sides[i];
                bool isOpen = openSides.IndexOf(side) >= 0;

                var door = doors.Find(side + " Door");
                if (isOpen && door == null && north != null)
                {
                    door = Object.Instantiate(north.gameObject, doors).transform;
                    door.name = side + " Door";
                    door.localPosition = DoorAt[i];
                    door.localRotation = Quaternion.Euler(0f, DoorYaw[i], 0f);
                }
                if (door != null) door.gameObject.SetActive(isOpen);

                var de = deadEnds.Find(side + " DeadEnd");
                if (!isOpen && de == null && marker != null)
                {
                    de = Object.Instantiate(marker.gameObject, deadEnds).transform;
                    de.name = side + " DeadEnd";
                    de.localPosition = DeadEndAt[i];
                }
                if (de != null) de.gameObject.SetActive(!isOpen);
            }

            WallType SideWall(char side)
            {
                if (openSides.IndexOf(side) >= 0) return WallType.Door;
                if (windowSides.IndexOf(side) >= 0) return WallType.Window;
                return WallType.Closed;
            }

            var comp = room.GetComponent<Room>();
            if (comp != null)
            {
                comp.WallNorth = SideWall('N');
                comp.WallEast = SideWall('E');
                comp.WallSouth = SideWall('S');
                comp.WallWest = SideWall('W');
            }
        }

        private static readonly string[] SideDoors = { "E Door", "W Door" };

        public static bool Sync(Transform room)
        {
            var doors = room.Find("_GAMEPLAY/_DOORS");
            var src = doors != null ? doors.Find("N Door") : null;
            if (src == null) return false;
            var from = src.GetComponentsInChildren<MeshFilter>(true);
            bool hasLoadedMesh = false;
            for (int i = 0; i < from.Length; i++)
            {
                if (from[i] != null && from[i].sharedMesh != null) { hasLoadedMesh = true; break; }
            }
            if (!hasLoadedMesh) return false;

            for (int d = 0; d < SideDoors.Length; d++)
            {
                var dst = doors.Find(SideDoors[d]);
                if (dst == null) continue;
                var to = dst.GetComponentsInChildren<MeshFilter>(true);
                for (int i = 0; i < to.Length && i < from.Length; i++)
                {
                    if (to[i].sharedMesh != from[i].sharedMesh) to[i].sharedMesh = from[i].sharedMesh;
                    if (to[i].gameObject.layer != from[i].gameObject.layer) to[i].gameObject.layer = from[i].gameObject.layer;
                }
            }
            return true;
        }
    }

    /// <summary>Moves custom parts & lights into the tile's active Light Layer group (1, 5, 9, or 13).</summary>
    internal static class LightGroupHelper
    {
        internal const int Clickable = 10;
        internal const int LightLayer1 = 11;

        public static int Offset(Transform room)
        {
            var fsm = room.Find("_CULLABLE/LIGHTS FSM")?.GetComponent<PlayMakerFSM>();
            return fsm?.ActiveStateName switch
            {
                "Layer 1 to 4" => 0,
                "Layer 5 to 8" => 4,
                "Layer 9 to 12" => 8,
                "Layer 13 to 16" => 12,
                _ => -1
            };
        }

        public static bool Apply(Transform room)
        {
            int offset = Offset(room);
            if (offset < 0) return false;
            int layer = LightLayer1 + offset;
            var cullable = room.Find("_CULLABLE");
            if (cullable == null) return true;

            var all = cullable.GetComponentsInChildren<Transform>(true);
            bool hasCustomLights = false;
            for (int i = 0; i < all.Length; i++)
                if (all[i].name.StartsWith(ObjModelLoader.CustomPrefix) && all[i].GetComponent<Light>() != null)
                { hasCustomLights = true; break; }

            for (int i = 0; i < all.Length; i++)
            {
                var t = all[i];
                var light = t.GetComponent<Light>();
                if (!t.name.StartsWith(ObjModelLoader.CustomPrefix))
                {
                    // Ensure Corridor template lights stay off even if LIGHTS FSM activated a light-group container
                    if (hasCustomLights && light != null)
                    {
                        light.enabled = false;
                        light.intensity = 0f;
                    }
                    continue;
                }
                if (light != null)
                {
                    light.cullingMask = (1 << Clickable)
                        | ((light.cullingMask & (1 << LightLayer1)) != 0 ? 1 << layer : 0)
                        | ((light.cullingMask & (1 << (LightLayer1 + 1))) != 0 ? 1 << (layer + 1) : 0);
                }
                else
                {
                    t.gameObject.layer = t.gameObject.layer == LightLayer1 + 1 ? layer + 1 : layer;
                }
            }

            // Also sync Painting Puzzle canvases under _GAMEPLAY/ART into this tile's active light layer
            var art = room.Find("_GAMEPLAY/ART");
            if (art != null)
            {
                var artRenderers = art.GetComponentsInChildren<Renderer>(true);
                for (int i = 0; i < artRenderers.Length; i++)
                    if (artRenderers[i] != null && artRenderers[i].enabled)
                        artRenderers[i].gameObject.layer = layer;
            }
            return true;
        }
    }
}
