using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BluePrinceFramework.Assets;
using UnityEngine;

namespace BluePrinceRooms
{
    public sealed class RoomPackage
    {
        public static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        [JsonIgnore] public string Folder { get; set; }
        [JsonIgnore] public string PakRootPrefix { get; set; }
        [JsonIgnore] public bool IsFromPak => !string.IsNullOrEmpty(PakRootPrefix);
        [JsonIgnore] public string EngineName => (IsVanillaTarget ? Target : Name)?.Trim().ToUpperInvariant();
        [JsonIgnore] public bool IsVanillaTarget => !string.IsNullOrWhiteSpace(Target);

        public int Format { get; set; } = 1;
        public string Name { get; set; }
        /// <summary>Optional GameObject template prefix (e.g. "CotR "). Defaults to <see cref="CustomRoom.TemplatePrefix"/> ("BPR ").</summary>
        public string Prefix { get; set; }
        public string Target { get; set; }
        public string Headline { get; set; }
        public string Description { get; set; } = "";
        public int Rarity { get; set; } = 1;
        public int GemCost { get; set; } = 0;
        public string Shape { get; set; } = "deadend";
        /// <summary>Optional exterior window sides (e.g. "N", "EW") so Room.WallNorth/East/South/West is set to WallType.Window.</summary>
        public string Windows { get; set; } = "";
        public List<string> Tags { get; set; } = new List<string>();
        public string Card { get; set; }
        public CardSet Cards { get; set; }

        /// <summary>"default" (in draft pool from Day 1) or "locked" (requires UnlockCondition or RoomLogicApi.UnlockRoom).</summary>
        public string InitialAvailability { get; set; } = "default";
        public UnlockSpec UnlockCondition { get; set; }

        public PlacementSpec Placement { get; set; }
        public ModelSpec Model { get; set; } = new ModelSpec();
        public AudioSpec Audio { get; set; }
        public LootSpec Loot { get; set; }
        public List<EffectSpec> Effects { get; set; } = new List<EffectSpec>();
        public List<UpgradeSpec> Upgrades { get; set; } = new List<UpgradeSpec>();
        public Dictionary<string, JsonElement> Ext { get; set; }

        public List<string> AllTags(UpgradeSpec activeUpgrade = null)
        {
            var result = new List<string>();
            void AddUnique(string t) { if (!string.IsNullOrWhiteSpace(t) && !result.Contains(t)) result.Add(t); }
            if (Tags != null) foreach (var t in Tags) AddUnique(t);
            if (activeUpgrade?.Tags != null) foreach (var t in activeUpgrade.Tags) AddUnique(t);
            if (!IsVanillaTarget)
            {
                if (string.Equals(Shape, "deadend", StringComparison.OrdinalIgnoreCase)) AddUnique("DeadEnds");
                if (string.Equals(Shape, "fourway", StringComparison.OrdinalIgnoreCase)) AddUnique("FourWays");
            }
            return result;
        }

        public byte[] ReadAssetBytes(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath)) return null;
            if (Path.IsPathRooted(relativePath)) return null;

            string normRel = PakAssetStore.NormalizeKey(relativePath);
            if (ContainsParentSegment(normRel)) return null;

            if (!string.IsNullOrEmpty(Folder))
            {
                try
                {
                    string rootFull = Path.GetFullPath(Folder);
                    string rootWithSep = rootFull.EndsWith(Path.DirectorySeparatorChar)
                        ? rootFull
                        : rootFull + Path.DirectorySeparatorChar;
                    string full = Path.GetFullPath(Path.Combine(rootFull, relativePath));
                    if (full.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
                        return File.ReadAllBytes(full);
                }
                catch
                {
                    return null;
                }
            }
            if (!string.IsNullOrEmpty(PakRootPrefix))
            {
                string key = PakRootPrefix + normRel;
                return PakAssetStore.ReadBytes(key);
            }
            return null;
        }

        private static bool ContainsParentSegment(string normalizedPath)
        {
            int start = 0;
            int len = normalizedPath.Length;
            while (start < len)
            {
                int slash = normalizedPath.IndexOf('/', start);
                int end = slash < 0 ? len : slash;
                if (end - start == 2 && normalizedPath[start] == '.' && normalizedPath[start + 1] == '.')
                    return true;
                start = end + 1;
            }
            return false;
        }

        public string ReadAssetText(string relativePath)
        {
            byte[] bytes = ReadAssetBytes(relativePath);
            return bytes != null ? Encoding.UTF8.GetString(bytes) : null;
        }

        public string DescribeAsset(string relativePath)
        {
            if (!string.IsNullOrEmpty(Folder))
                return Path.Combine(Folder, relativePath ?? "");
            return (PakRootPrefix ?? "") + PakAssetStore.NormalizeKey(relativePath ?? "");
        }

        public static RoomPackage Load(string folder, List<string> errors)
        {
            string path = Path.Combine(folder, "room.json");
            if (!File.Exists(path)) { errors.Add("Missing room.json"); return null; }
            try
            {
                return ParseAndValidate(File.ReadAllText(path), folder, null, errors);
            }
            catch (Exception ex)
            {
                errors.Add($"Failed to parse room.json: {ex.Message}");
                return null;
            }
        }

        public static RoomPackage LoadFromPak(string pakRootPrefix, List<string> errors)
        {
            string normPrefix = PakAssetStore.NormalizeKey(pakRootPrefix ?? "");
            if (normPrefix.Length > 0 && !normPrefix.EndsWith("/", StringComparison.Ordinal))
                normPrefix += "/";

            string json = PakAssetStore.ReadAllText(normPrefix + "room.json");
            if (json == null) { errors.Add($"Missing {normPrefix}room.json in pak"); return null; }
            try
            {
                return ParseAndValidate(json, null, normPrefix, errors);
            }
            catch (Exception ex)
            {
                errors.Add($"Failed to parse {normPrefix}room.json: {ex.Message}");
                return null;
            }
        }

        private static RoomPackage ParseAndValidate(string json, string folder, string pakRootPrefix, List<string> errors)
        {
            var pkg = JsonSerializer.Deserialize<RoomPackage>(json, JsonOptions);
            if (pkg == null) { errors.Add("Empty room.json"); return null; }
            pkg.Folder = folder;
            pkg.PakRootPrefix = pakRootPrefix;
            if (!pkg.IsVanillaTarget && string.IsNullOrWhiteSpace(pkg.Name))
                errors.Add("Missing 'name'");
            if (pkg.Upgrades != null && pkg.Upgrades.Count > 0 && pkg.Upgrades.Count != 3)
                errors.Add($"Upgrades must have exactly 3 variants (got {pkg.Upgrades.Count})");
            if (string.IsNullOrWhiteSpace(pkg.Headline) && !string.IsNullOrWhiteSpace(pkg.Name))
                pkg.Headline = pkg.Name;
            return pkg;
        }
    }

    public sealed class CardSet
    {
        public string North { get; set; }
        public string East { get; set; }
        public string South { get; set; }
        public string West { get; set; }
    }

    public sealed class UnlockSpec
    {
        /// <summary>"day", "foundFloorplan", "fsmBool", or "custom".</summary>
        public string Type { get; set; } = "foundFloorplan";
        public int MinDay { get; set; } = 1;
        public string Id { get; set; }
        public string Object { get; set; }
        public string Variable { get; set; }
        public string Rule { get; set; }
    }

    public sealed class PlacementSpec
    {
        public List<string> Lists { get; set; } = new List<string>();
        public int Copies { get; set; } = 1;
        public string Rule { get; set; }
        public Dictionary<string, string> Args { get; set; } = new Dictionary<string, string>();
    }

    public sealed class ModelSpec
    {
        public Dictionary<string, string> Colors { get; set; } = new Dictionary<string, string>();
        public Dictionary<string, string> Surfaces { get; set; } = new Dictionary<string, string>();
        public Dictionary<string, TextureSpec> Textures { get; set; } = new Dictionary<string, TextureSpec>();
        public Dictionary<string, string> Shader { get; set; }
        public List<string> Glow { get; set; } = new List<string>();
        public LineSpec Lines { get; set; }
        public List<PartSpec> Parts { get; set; } = new List<PartSpec>();
        public List<VanillaPropSpec> VanillaProps { get; set; } = new List<VanillaPropSpec>();
        /// <summary>Optional 2-slot placement for Blue Prince's native Painting Puzzle canvases (Art-Left-Big, Art-Right-Big).</summary>
        public List<PaintingSpec> Paintings { get; set; } = new List<PaintingSpec>();
        public List<LightSpec> Lights { get; set; } = new List<LightSpec>();
        public float[] PickupSpot { get; set; } = { 0f, 0.05f, 0f };
    }

    public sealed class PaintingSpec
    {
        /// <summary>Room-local [x, y, z] center position of the painting canvas.</summary>
        public float[] Position { get; set; } = { 0f, 1.95f, 0f };
        /// <summary>Room-local Y rotation in degrees (0=+Z North, 90=+X East from West wall, 180=-Z South, -90=-X West).</summary>
        public float Yaw { get; set; }
        /// <summary>Uniform scale applied to Art-Left-Big / Art-Right-Big (base mesh is 0.363m x 0.514m; 2.0 => 0.73m x 1.03m).</summary>
        public float Scale { get; set; } = 2.0f;
    }

    public sealed class VanillaPropSpec
    {
        /// <summary>Vanilla room engine name (e.g. "Attic", "Nursery", "Library", "Master Bedroom").</summary>
        public string Room { get; set; }
        /// <summary>Exact standalone mesh name from asset-knowledge-base.md/.json (e.g. "Toy Airplane", "SWIM BIRD").</summary>
        public string Mesh { get; set; }
        public float[] Position { get; set; } = { 0f, 0f, 0f };
        public float Yaw { get; set; }
        public float Pitch { get; set; }
        public float Scale { get; set; } = 1f;
        /// <summary>Optional color key from model.colors or hex "#RRGGBB" to tint the prop.</summary>
        public string Color { get; set; }
        public bool Collider { get; set; } = true;
    }

    public sealed class TextureSpec
    {
        public string Image { get; set; }
        public float Metres { get; set; } = 1f;
    }

    public sealed class LineSpec
    {
        public float Angle { get; set; } = 30f;
        public float Width { get; set; } = 0.006f;
        public float Outline { get; set; } = 0.012f;
    }

    public sealed class PartSpec
    {
        public string Obj { get; set; }
        public float[] Position { get; set; }
        public float Yaw { get; set; }
        public bool Ceiling { get; set; }
        public bool Lines { get; set; } = true;
        public string Outside { get; set; }
        public string Inside { get; set; }
        public bool Window { get; set; }
        public string Behavior { get; set; }
        public Dictionary<string, string> Args { get; set; } = new Dictionary<string, string>();
    }

    public sealed class LightSpec
    {
        public float[] Position { get; set; }
        public float Range { get; set; } = 9f;
        public float Intensity { get; set; } = 2.5f;
        public string Color { get; set; }
        public float Spot { get; set; }
        public float[] Aim { get; set; }
        public bool Shadows { get; set; } = true;
        public string Reach { get; set; } = "room";
    }

    public sealed class AudioSpec
    {
        /// <summary>Vanilla room-tone AudioClip name applied to the room's native _AUDIO AudioSource (e.g. "draftyV", "stonebassy", "Pool Ambience").</summary>
        public string AmbienceClip { get; set; }
        /// <summary>Optional initial volume override (-1 keeps vanilla Corridor AudioManager fade behavior).</summary>
        public float AmbienceVolume { get; set; } = -1f;
        /// <summary>Unity AudioReverbPreset name (e.g. "Room", "StoneCorridor", "Stoneroom", "Cave", "City", "Concerthall", "Bathroom", "User").</summary>
        public string ReverbPreset { get; set; }
        public float ReverbMinDistance { get; set; } = 6.2f;
        public float ReverbMaxDistance { get; set; } = 7.2f;
        /// <summary>Optional vanilla Cosimo.Music TrackGroup ID to play on room entry.</summary>
        public string MusicTrackGroup { get; set; }
        public float MusicVolume { get; set; } = -1f;
        public float MusicFadeIn { get; set; } = -1f;
        public bool MusicOncePerDay { get; set; }
        /// <summary>Optional volume level (0..1) to duck currently playing music down to while inside this room (-1 = no duck).</summary>
        public float DuckActiveMusicTo { get; set; } = -1f;
        /// <summary>Optional dynamic drafting pool: "blueprints", "doorways", "exposure", or "none".</summary>
        public string DynamicMusicPool { get; set; }
        public List<SpatialLoopSpec> SpatialLoops { get; set; } = new List<SpatialLoopSpec>();
    }

    public sealed class SpatialLoopSpec
    {
        public string Name { get; set; }
        public string Clip { get; set; }
        public float[] Position { get; set; } = { 0f, 1.5f, 0f };
        public float Volume { get; set; } = 0.16f;
        public float Pitch { get; set; } = 1.0f;
        public float MinDistance { get; set; } = 1.2f;
        public float MaxDistance { get; set; } = 8.0f;
        public string MixerGroup { get; set; } = "Background Fx";
    }

    public sealed class LootSpec
    {
        /// <summary>Room-specific adjustment added to Luck Calculator's DropTarget (e.g. 0 standard, +1 generous, -1 sparse).</summary>
        public int DropModifier { get; set; } = 0;
        /// <summary>Lower bound on total random drops after DropModifier (default 0).</summary>
        public int MinDrops { get; set; } = 0;
        /// <summary>Upper bound on total random drops after DropModifier (default 4, matching vanilla Go Items Random).</summary>
        public int MaxDrops { get; set; } = 4;
        /// <summary>Unique estate items intersected against /__SYSTEM/Inventory/Inventory (PreSpawn) and moved to EstateItems when spawned.</summary>
        public List<LootItemSpec> SpecialItems { get; set; } = new List<LootItemSpec>();
        /// <summary>Repeatable basic consumables/pickups (coins, keys, gems, fruit, trunks) always eligible in this room's random pool.</summary>
        public List<LootItemSpec> BasicItems { get; set; } = new List<LootItemSpec>();
        /// <summary>Optional native Servant Spread anchor coordinates (GOLD SPRD, KEY SPRD, FRUIT SPRD, GEM SPRD).</summary>
        public SpreadSpotsSpec SpreadSpots { get; set; }
        /// <summary>Optional native Metal Detector bonus drop anchors (GOLD MTL, KEY MTL).</summary>
        public MetalSpotsSpec MetalSpots { get; set; }
    }

    public sealed class LootItemSpec
    {
        /// <summary>Exact vanilla Pickup SpawnPool / PreSpawn prefab name (e.g. "SLEEPING MASK", "COMPASS", "3 COINS", "GEM SAPHIRE").</summary>
        public string Item { get; set; }
        /// <summary>Room-local [x, y, z] resting surface coordinates (same coordinate space as model.vanillaProps and model.lights).</summary>
        public float[] Position { get; set; } = { 0f, 0.8f, 0f };
        /// <summary>Room-local Y rotation in degrees.</summary>
        public float Yaw { get; set; }
        /// <summary>Optional room-local X rotation in degrees (e.g. 90 for flat keys/rabbit's foot/broken lever).</summary>
        public float Pitch { get; set; }
        /// <summary>Optional room-local Z rotation in degrees.</summary>
        public float Roll { get; set; }
        /// <summary>When true (default), auto-seats the spawned prefab's bottom MeshRenderer bound flush onto Position[1] + SurfaceOffset.</summary>
        public bool AutoSeat { get; set; } = true;
        /// <summary>Small vertical clearance above Position[1] when AutoSeat is enabled (default 0.002m).</summary>
        public float SurfaceOffset { get; set; } = 0.002f;
    }

    public sealed class LootSpotSpec
    {
        public float[] Position { get; set; } = { 0f, 0.8f, 0f };
        public float Yaw { get; set; }
        public float Pitch { get; set; }
        public float Roll { get; set; }
    }

    public sealed class SpreadSpotsSpec
    {
        public LootSpotSpec Gold { get; set; }
        public LootSpotSpec Key { get; set; }
        public LootSpotSpec Fruit { get; set; }
        public LootSpotSpec Gem { get; set; }
    }

    public sealed class MetalSpotsSpec
    {
        public LootSpotSpec Gold { get; set; }
        public LootSpotSpec Key { get; set; }
    }

    public sealed class UpgradeSpec
    {
        public string Headline { get; set; }
        public string Description { get; set; }
        public List<string> Tags { get; set; } = new List<string>();
        public string Card { get; set; }
        public CardSet Cards { get; set; }
        public string Tint { get; set; }
        public List<EffectSpec> Effects { get; set; } = new List<EffectSpec>();
        public Dictionary<string, JsonElement> Ext { get; set; }
    }

    public sealed class EffectSpec
    {
        public string On { get; set; }
        public string Object { get; set; }
        public string Give { get; set; }
        public int Amount { get; set; } = 1;
        public string Per { get; set; }
        public List<string> Rooms { get; set; }
        public List<string> Halve { get; set; }
        public List<string> Empty { get; set; }
        public string Spawn { get; set; }
        public List<string> SpawnOneOf { get; set; }
        public string At { get; set; }
        public float[] Position { get; set; }
        public float Yaw { get; set; }
        public bool UnlockDoors { get; set; }
        public string Send { get; set; }
        public string To { get; set; }
        public string Run { get; set; }
        public string Cursor { get; set; }
        public bool Once { get; set; }
        public List<string> HasAny { get; set; }
        public List<string> If { get; set; }
        public Dictionary<string, int> Pay { get; set; }
        public Dictionary<string, string> Args { get; set; } = new Dictionary<string, string>();

        public string Counter => CounterOf(Give);

        public static string CounterOf(string resource)
        {
            if (string.IsNullOrEmpty(resource)) return resource;
            return resource.Equals("Dice", StringComparison.OrdinalIgnoreCase) ? "Bones" : resource;
        }
    }

    internal static class ColorUtil
    {
        public static bool TryParseHex(string hex, out Color color)
        {
            color = Color.white;
            if (string.IsNullOrWhiteSpace(hex)) return false;
            var s = hex.Trim().TrimStart('#');
            if (s.Length != 6 && s.Length != 8) return false;
            if (!byte.TryParse(s.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r)) return false;
            if (!byte.TryParse(s.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g)) return false;
            if (!byte.TryParse(s.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b)) return false;
            byte a = 255;
            if (s.Length == 8 && !byte.TryParse(s.Substring(6, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out a)) return false;
            color = new Color(r / 255f, g / 255f, b / 255f, a / 255f);
            return true;
        }
    }

    internal static class ShapeUtil
    {
        public static string OpenSides(string shape) => (shape ?? "deadend").ToLowerInvariant() switch
        {
            "deadend" => "S",
            "corner" => "SW",
            "straight" => "NS",
            "t" => "ESW",
            "fourway" => "NESW",
            _ => "S"
        };

        public static string RotatorName(string shape) => (shape ?? "deadend").ToLowerInvariant() switch
        {
            "deadend" => "Dead End Rotator",
            "corner" => "Corner Rotator",
            "straight" => "Straight Rotator",
            "t" => "T Rotator",
            "fourway" => "4way Rotator",
            _ => "Dead End Rotator"
        };
    }
}
