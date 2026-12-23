using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using UnityEngine;
using UnityEngine.Audio;
using Object = UnityEngine.Object;

namespace BluePrinceRooms
{
    /// <summary>
    /// A registered custom room: its package, cloned Corridor template dressed with OBJ meshes & lights,
    /// its data-only PlayMaker FSM under __SYSTEM/The Room Engines, and its upgrade variants.
    /// </summary>
    public sealed class CustomRoom
    {
        public const string TemplatePrefix = "BPR ";
        private static readonly string[] KnownTemplatePrefixes = { "CotR ", "CotR_", "BPR ", "BPX " };
        private static readonly string[] CardSlots = { "NORTH", "EAST", "SOUTH", "WEST" };

        public RoomPackage Package { get; }
        public GameObject Template { get; private set; }
        public GameObject Definition { get; private set; }
        public int Level { get; internal set; }
        public int TimesPlaced { get; internal set; }

        private readonly List<Texture[]> _cards = new List<Texture[]>();

        internal CustomRoom(RoomPackage package) { Package = package; }

        public string EffectivePrefix => string.IsNullOrWhiteSpace(Package?.Prefix) ? TemplatePrefix : Package.Prefix;
        public string TemplateName => EffectivePrefix + Package.EngineName;

        /// <summary>Strips "(Clone)" and any known mod room template prefix ("CotR ", "BPR ", legacy "BPX ") from a GameObject room name.</summary>
        public static string StripTemplatePrefix(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = raw.Trim();
            int cloneIdx = s.IndexOf("(Clone)", StringComparison.OrdinalIgnoreCase);
            if (cloneIdx >= 0) s = s.Substring(0, cloneIdx).Trim();
            for (int i = 0; i < KnownTemplatePrefixes.Length; i++)
            {
                string p = KnownTemplatePrefixes[i];
                if (s.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                {
                    s = s.Substring(p.Length).Trim();
                    break;
                }
            }
            return s;
        }
        public bool HasUpgrades => Package.Upgrades != null && Package.Upgrades.Count == 3;
        public List<EffectSpec> ActiveEffects => Level == 0 ? Package.Effects : (Package.Upgrades[Level - 1].Effects ?? Package.Effects);
        public Texture Card(int level) => level < _cards.Count ? _cards[level][0] : null;

        internal void Build(Transform engines, Transform corridor, Transform holder)
        {
            var srcVars = corridor.GetComponent<PlayMakerFSM>().FsmVariables;
            var corridorPrefab = srcVars.GetFsmGameObject("Room Prefab").Value;

            // 1. Clone Corridor prefab under inactive holder so each custom room owns its own template
            Template = Object.Instantiate(corridorPrefab, holder);
            Template.name = TemplateName;
            bool hasPaintings = Package.Model?.Paintings != null && Package.Model.Paintings.Count > 0;
            DoorBuilder.Configure(Template.transform, ShapeUtil.OpenSides(Package.Shape), Package.Windows);
            StripCorridorGeometry(Template.transform, keepPaintings: hasPaintings);
            DisableCorridorWindowSwap(Template.transform);
            DisableCorridorDefaultLoot(Template.transform);
            ConfigureLootAnchors(Template.transform);
            if (hasPaintings) ConfigurePaintings(Template.transform, engines);
            DressModelAndLights(Template.transform, engines);
            ConfigureAudio(Template.transform);

            // 2. Clone Corridor engine definition under __SYSTEM/The Room Engines
            Definition = Object.Instantiate(corridor.gameObject, engines);
            Definition.name = Package.EngineName;

            var v = Definition.GetComponent<PlayMakerFSM>().FsmVariables;
            v.GetFsmString("ROOM NAME").Value = Package.Name;
            v.GetFsmString("RARITY").Value = Package.Rarity.ToString();
            v.GetFsmString("RoomPrefabRef").Value = "";
            v.GetFsmInt("GEM COST").Value = Package.GemCost;
            v.GetFsmInt("RARITY OVERRIDE").Value = 0;
            v.GetFsmBool("RARITY OVERRIDE IGNORE").Value = false;
            v.GetFsmBool("POOL REMOVAL").Value = false;
            v.GetFsmGameObject("Room Prefab").Value = Template;
            var rotator = GameBridge.FindSceneObject(ShapeUtil.RotatorName(Package.Shape));
            if (rotator != null) v.GetFsmGameObject("RotatorTarget").Value = rotator;

            // 3. Load cards for base room & 3 upgrade variants
            _cards.Add(LoadCardSet(Package.Card, Package.Cards));
            if (Package.Upgrades != null)
            {
                foreach (var upg in Package.Upgrades)
                    _cards.Add(LoadVariantCards(upg, _cards[0]));
            }

            ApplyLevel();
        }

        internal void ApplyLevel()
        {
            if (Definition == null) return;
            var u = (Level > 0 && HasUpgrades) ? Package.Upgrades[Level - 1] : null;
            var v = Definition.GetComponent<PlayMakerFSM>().FsmVariables;

            v.GetFsmString("HEADLINE").Value = u?.Headline ?? Package.Headline ?? Package.Name;
            v.GetFsmString("DESCRIPTION").Value = u?.Description ?? Package.Description ?? "";
            v.GetFsmString("TYPE").Value = FormatTypeLine(Package.AllTags(u), u != null);

            var cards = _cards[Mathf.Clamp(Level, 0, _cards.Count - 1)];
            for (int i = 0; i < 4; i++)
            {
                if (cards[i] == null) continue;
                v.GetFsmTexture(CardSlots[i]).Value = cards[i];
                v.GetFsmTexture(CardSlots[i] + "_textless").Value = cards[i];
            }
        }

        private static string FormatTypeLine(List<string> tags, bool isUpgrade)
        {
            var names = new List<string>();
            foreach (var t in tags)
            {
                string label = t switch
                {
                    "Blue" => "<color=#0093EC>Blueprint</color>",
                    "Green" => "<color=#52B74F>Green Room</color>",
                    "Red" => "<color=#D64545>Red Room</color>",
                    "Black" => "<color=#9CA3AF>Blackprint</color>",
                    "Shop" => "<color=#D9C359>Shop</color>",
                    "Bedroom" => "<color=#9A6FCF>Bedroom</color>",
                    "Hallway" => "<color=#D4884A>Hallway</color>",
                    "Pink" => "<color=#E57BB2>Pink Room</color>",
                    "Gear" => "Mechanical",
                    "Time" => "Tomorrow",
                    "DeadEnds" => "Dead End",
                    _ => null
                };
                if (label != null && !names.Contains(label)) names.Add(label);
            }
            if (isUpgrade) names.Add("Upgrade");
            names.Add("<color=#E0569B>Expansion</color>");
            return string.Join(", ", names);
        }

        private static void StripCorridorGeometry(Transform t, bool keepPaintings = false)
        {
            var doors = t.Find("_GAMEPLAY/_DOORS");
            var art = keepPaintings ? t.Find("_GAMEPLAY/ART") : null;
            var rs = t.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < rs.Length; i++)
            {
                var tr = rs[i].transform;
                bool keep = (doors != null && tr.IsChildOf(doors)) || (art != null && tr.IsChildOf(art));
                if (!keep) rs[i].enabled = false;
            }
            var cols = t.Find("_COLLIDERS");
            if (cols != null)
                for (int i = 0; i < cols.childCount; i++) cols.GetChild(i).gameObject.SetActive(false);
        }

        private void ConfigurePaintings(Transform t, Transform engines)
        {
            var art = t.Find("_GAMEPLAY/ART");
            var specs = Package.Model?.Paintings;
            if (art == null || specs == null || specs.Count == 0) return;

            art.gameObject.SetActive(true);
            string[] slotNames = { "Art-Left-Big", "Art-Right-Big" };
            int lightLayer1 = LayerMask.NameToLayer("Light Layer 1");

            // Load canonical full-bleed Painting Puzzle quad meshes (Art - Left Big / Art - Right Big) directly
            // onto the template so paintings render immediately even when AddressablesManager leaves Corridor.asset
            // unloaded (e.g., viewing through an open doorway, ALL_OFF culling, or before Floor Collider entry).
            Mesh leftMesh = GameBridge.LoadVanillaMesh(engines, "Den", "Art - Left Big").Main
                ?? GameBridge.LoadVanillaMesh(engines, "Corridor", "Art - Left Big").Main
                ?? CreateFallbackPaintingQuad(isRight: false);
            Mesh rightMesh = GameBridge.LoadVanillaMesh(engines, "Den", "Art - Right Big").Main
                ?? GameBridge.LoadVanillaMesh(engines, "Billiard Room", "Art - Right Big").Main
                ?? GameBridge.LoadVanillaMesh(engines, "Corridor", "Art - Right Middle").Main
                ?? CreateFallbackPaintingQuad(isRight: true);

            var meshRefs = t.GetComponent<AddressablesMeshReferences>();
            var meshFilters = meshRefs != null ? meshRefs.MeshFilters : null;
            MeshFilter dummyFilter = null;

            for (int i = 0; i < slotNames.Length; i++)
            {
                var slot = art.Find(slotNames[i]);
                if (slot == null) continue;
                if (i >= specs.Count)
                {
                    slot.gameObject.SetActive(false);
                    continue;
                }
                var spec = specs[i];
                slot.gameObject.SetActive(true);
                slot.position = t.TransformPoint(ToVec3(spec.Position));
                slot.rotation = t.rotation * Quaternion.Euler(0f, spec.Yaw, 0f);
                float sc = spec.Scale > 0f ? spec.Scale : 2.0f;
                slot.localScale = Vector3.one * sc;
                if (lightLayer1 >= 0) slot.gameObject.layer = lightLayer1;

                var mf = slot.GetComponent<MeshFilter>();
                Mesh targetMesh = i == 0 ? leftMesh : rightMesh;
                if (mf != null && targetMesh != null)
                {
                    mf.sharedMesh = targetMesh;
                    if (meshFilters != null)
                    {
                        for (int mIdx = 0; mIdx < meshFilters.Count; mIdx++)
                        {
                            if (meshFilters[mIdx] != mf) continue;
                            if (dummyFilter == null)
                            {
                                var dummyGo = new GameObject("_BPR_DummyArtSlot");
                                dummyGo.transform.SetParent(t, false);
                                dummyGo.SetActive(false);
                                dummyFilter = dummyGo.AddComponent<MeshFilter>();
                            }
                            meshFilters[mIdx] = dummyFilter;
                        }
                    }
                }

                var mr = slot.GetComponent<Renderer>();
                if (mr != null) mr.enabled = true;
            }
        }

        private static Mesh _fallbackArtLeftMesh;
        private static Mesh _fallbackArtRightMesh;

        private static Mesh CreateFallbackPaintingQuad(bool isRight)
        {
            ref Mesh cached = ref (isRight ? ref _fallbackArtRightMesh : ref _fallbackArtLeftMesh);
            if (cached != null) return cached;
            float u0 = isRight ? 0.5f : 0.0f;
            float u1 = isRight ? 1.0f : 0.5f;
            const float hw = 0.1816825f;
            const float hh = 0.2570980f;
            var mesh = new Mesh { name = isRight ? "BPR_Art_Right_Big" : "BPR_Art_Left_Big" };
            mesh.vertices = new[]
            {
                new Vector3(-hw, -hh, 0f),
                new Vector3(-hw,  hh, 0f),
                new Vector3( hw,  hh, 0f),
                new Vector3( hw, -hh, 0f)
            };
            mesh.normals = new[] { Vector3.forward, Vector3.forward, Vector3.forward, Vector3.forward };
            mesh.uv = new[]
            {
                new Vector2(u0, 0f),
                new Vector2(u0, 1f),
                new Vector2(u1, 1f),
                new Vector2(u1, 0f)
            };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            mesh.RecalculateBounds();
            mesh.hideFlags = HideFlags.DontUnloadUnusedAsset;
            cached = mesh;
            return mesh;
        }

        private static void DisableCorridorWindowSwap(Transform t)
        {
            var swap = t.Find("_CULLABLE/_NON STATIC/WINDOW SWAP");
            GameBridge.Reroute(swap?.GetComponent<PlayMakerFSM>()?.Fsm, "State 3", "Begin", "State 1");
        }

        private static void DisableCorridorDefaultLoot(Transform t)
        {
            var pickups = t.Find("_GAMEPLAY/_Pickup Items");
            if (pickups == null) return;
            var fsms = pickups.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < fsms.Length; i++)
                GameBridge.Reroute(fsms[i].Fsm, "State 1", "Begin", "Complete!");
        }

        private void ConfigureLootAnchors(Transform t)
        {
            var loot = Package.Loot;
            if (loot == null) return;

            var pickups = t.Find("_GAMEPLAY/_Pickup Items");
            if (pickups == null) return;

            // Reposition native Servant Spread anchors so vanilla Spread Engine drops land on real furniture
            var spread = loot.SpreadSpots;
            if (spread != null)
            {
                var spreadRoot = pickups.Find("Servant Spread");
                if (spreadRoot != null)
                {
                    PlaceLootAnchor(t, spreadRoot, "GOLD SPRD", spread.Gold, createIfMissing: false);
                    PlaceLootAnchor(t, spreadRoot, "KEY SPRD", spread.Key, createIfMissing: false, defaultPitch: 90f);
                    PlaceLootAnchor(t, spreadRoot, "FRUIT SPRD", spread.Fruit, createIfMissing: false);
                    PlaceLootAnchor(t, spreadRoot, "GEM SPRD", spread.Gem, createIfMissing: true);
                }
            }

            // Reposition native Metal Drops anchors to clean room floor spots
            var metal = loot.MetalSpots;
            if (metal != null)
            {
                var metalRoot = pickups.Find("Metal Drops");
                if (metalRoot != null)
                {
                    PlaceLootAnchor(t, metalRoot, "GOLD MTL", metal.Gold, createIfMissing: false);
                    PlaceLootAnchor(t, metalRoot, "KEY MTL", metal.Key, createIfMissing: false, defaultPitch: 90f);
                }
            }
        }

        private static void PlaceLootAnchor(
            Transform roomRoot,
            Transform parent,
            string childName,
            LootSpotSpec spot,
            bool createIfMissing,
            float defaultPitch = 0f)
        {
            if (spot == null || spot.Position == null || spot.Position.Length < 3) return;
            var child = parent.Find(childName);
            if (child == null)
            {
                if (!createIfMissing) return;
                var go = new GameObject(childName);
                go.transform.SetParent(parent, false);
                child = go.transform;
            }

            float pitch = Math.Abs(spot.Pitch) > 0.01f ? spot.Pitch : defaultPitch;
            child.position = roomRoot.TransformPoint(ToVec3(spot.Position));
            child.rotation = roomRoot.rotation * Quaternion.Euler(pitch, spot.Yaw, spot.Roll);
            child.localScale = Vector3.one;
        }

        private void DressModelAndLights(Transform t, Transform engines)
        {
            var m = Package.Model;
            if (m == null) return;

            var colors = new Dictionary<string, Color>();
            if (m.Colors != null)
                foreach (var kv in m.Colors)
                    if (ColorUtil.TryParseHex(kv.Value, out var c)) colors[kv.Key] = c;

            var textures = new Dictionary<string, (Texture2D, float)>();
            if (m.Textures != null)
            {
                foreach (var kv in m.Textures)
                {
                    var img = LoadTexture(kv.Value.Image, repeat: true);
                    if (img != null) textures[kv.Key] = (img, kv.Value.Metres);
                }
            }

            if (m.Parts != null)
            {
                foreach (var p in m.Parts)
                {
                    ObjModelLoader.Attach(
                        t,
                        Package,
                        p.Obj,
                        ToVec3(p.Position),
                        p.Yaw,
                        colors,
                        m.Surfaces,
                        textures,
                        p.Lines ? m.Lines : null,
                        p.Ceiling,
                        m.Glow,
                        m.Shader);
                }
            }

            // Attach reused vanilla Blue Prince props directly from AddressablesMeshData (zero duplicate asset cost!)
            if (m.VanillaProps != null && m.VanillaProps.Count > 0)
            {
                var cullableRoot = t.Find("_CULLABLE") ?? t;
                var colRoot = t.Find("_COLLIDERS") ?? t;
                var masterMat = FindSharedMaterial(t, "Bequest__MasterMaterial");
                var outlineMat = FindSharedMaterial(t, "Outline");
                int lightLayer1 = LayerMask.NameToLayer("Light Layer 1");
                int noLightLayer = LayerMask.NameToLayer("NO LIGHT");

                foreach (var vp in m.VanillaProps)
                {
                    var (mainMesh, outMesh, vanillaMats) = GameBridge.LoadVanillaMeshWithMaterials(engines, vp.Room, vp.Mesh);
                    if (mainMesh == null)
                    {
                        Core.Log.Warning($"VanillaProp '{vp.Mesh}' from '{vp.Room}' not found.");
                        continue;
                    }
                    var goName = ObjModelLoader.CustomPrefix + "Vanilla " + vp.Mesh;
                    var go = new GameObject(goName);
                    if (lightLayer1 >= 0) go.layer = lightLayer1;
                    go.transform.SetParent(cullableRoot, false);
                    go.transform.localPosition = ToVec3(vp.Position);
                    go.transform.localRotation = Quaternion.Euler(vp.Pitch, vp.Yaw, 0f);
                    go.transform.localScale = Vector3.one * (vp.Scale > 0f ? vp.Scale : 1f);
                    go.AddComponent<MeshFilter>().sharedMesh = mainMesh;

                    Material propMat = masterMat;
                    bool hasColorOverride = !string.IsNullOrEmpty(vp.Color) && masterMat != null;
                    if (hasColorOverride)
                    {
                        Color tint = Color.white;
                        if (colors.TryGetValue(vp.Color, out var mapped)) tint = mapped;
                        else ColorUtil.TryParseHex(vp.Color, out tint);
                        var tinted = new Material(masterMat) { name = "Custom Vanilla " + vp.Mesh };
                        var tex = new Texture2D(4, 4, TextureFormat.RGBA32, false) { hideFlags = HideFlags.DontUnloadUnusedAsset };
                        var px = new Color[16];
                        for (int k = 0; k < 16; k++) px[k] = tint;
                        tex.SetPixels(px);
                        tex.Apply();
                        tinted.SetTexture("_ColorTex", tex);
                        tinted.SetFloat("_OpacityHashes", 0f);
                        if (tinted.HasProperty("_SpecularOpacity")) tinted.SetFloat("_SpecularOpacity", 0.005f);
                        tinted.hideFlags = HideFlags.DontUnloadUnusedAsset;
                        propMat = tinted;
                    }

                    int subCount = Math.Max(1, mainMesh.subMeshCount);
                    var mr = go.AddComponent<MeshRenderer>();
                    if (subCount == 1)
                    {
                        mr.sharedMaterial = (!hasColorOverride && vanillaMats != null && vanillaMats.Length > 0 && vanillaMats[0] != null)
                            ? vanillaMats[0]
                            : propMat;
                    }
                    else
                    {
                        var mats = new Material[subCount];
                        for (int s = 0; s < subCount; s++)
                        {
                            mats[s] = (!hasColorOverride && vanillaMats != null && s < vanillaMats.Length && vanillaMats[s] != null)
                                ? vanillaMats[s]
                                : propMat;
                        }
                        mr.sharedMaterials = mats;
                    }

                    if (outMesh != null && outlineMat != null)
                    {
                        var ogo = new GameObject("OUT_" + goName);
                        if (noLightLayer >= 0) ogo.layer = noLightLayer;
                        ogo.transform.SetParent(cullableRoot, false);
                        ogo.transform.localPosition = go.transform.localPosition;
                        ogo.transform.localRotation = go.transform.localRotation;
                        ogo.transform.localScale = go.transform.localScale;
                        ogo.AddComponent<MeshFilter>().sharedMesh = outMesh;
                        ogo.AddComponent<MeshRenderer>().sharedMaterial = outlineMat;
                    }
                    if (vp.Collider)
                    {
                        var cgo = new GameObject(goName + " Collider");
                        // Match go's exact room-space transform before reparenting under _COLLIDERS
                        // (Corridor's _COLLIDERS has localEulerAngles=(-180,0,-180), i.e. 180 deg Y rotation!)
                        cgo.transform.SetParent(cullableRoot, false);
                        cgo.transform.localPosition = go.transform.localPosition;
                        cgo.transform.localRotation = go.transform.localRotation;
                        cgo.transform.localScale = go.transform.localScale;
                        cgo.transform.SetParent(colRoot, true);
                        cgo.AddComponent<MeshCollider>().sharedMesh = mainMesh;
                    }
                }
            }

            // Attach custom lights (disabling inherited Corridor lights so they never stack or blow out the room!)
            var existingLights = t.GetComponentsInChildren<Light>(true);
            Color warmDefault = existingLights.Length > 0 ? existingLights[0].color : new Color(0.98f, 0.93f, 0.82f);
            var cullable = t.Find("_CULLABLE") ?? t;

            if (m.Lights != null && m.Lights.Count > 0)
            {
                for (int i = 0; i < existingLights.Length; i++)
                {
                    if (existingLights[i] == null) continue;
                    existingLights[i].enabled = false;
                    existingLights[i].intensity = 0f;
                    existingLights[i].gameObject.SetActive(false);
                }

                for (int i = 0; i < m.Lights.Count; i++)
                {
                    var spec = m.Lights[i];
                    var go = new GameObject(ObjModelLoader.CustomPrefix + "Light " + (i + 1));
                    go.transform.SetParent(cullable, false);
                    go.transform.localPosition = ToVec3(spec.Position);
                    var light = go.AddComponent<Light>();
                    light.type = spec.Spot > 0f ? LightType.Spot : LightType.Point;
                    if (spec.Spot > 0f)
                    {
                        light.spotAngle = spec.Spot;
                        var aim = spec.Aim != null ? ToVec3(spec.Aim) - ToVec3(spec.Position) : Vector3.down;
                        light.transform.localRotation = Quaternion.LookRotation(
                            aim.sqrMagnitude > 1e-6f ? aim : Vector3.down,
                            Mathf.Abs(aim.normalized.y) > 0.99f ? Vector3.forward : Vector3.up);
                    }
                    light.range = spec.Range;
                    light.intensity = spec.Intensity;
                    light.shadows = spec.Shadows ? LightShadows.Soft : LightShadows.None;
                    light.color = (!string.IsNullOrEmpty(spec.Color) && ColorUtil.TryParseHex(spec.Color, out var c)) ? c : warmDefault;
                    light.cullingMask = (1 << LightGroupHelper.Clickable)
                        | (spec.Reach != "ceiling" ? 1 << LightGroupHelper.LightLayer1 : 0)
                        | (spec.Reach != "room" ? 1 << (LightGroupHelper.LightLayer1 + 1) : 0);
                }
            }
        }

        private Texture[] LoadCardSet(string single, CardSet four)
        {
            if (four == null)
            {
                var tex = LoadTexture(single, repeat: false);
                return new Texture[] { tex, tex, tex, tex };
            }
            return new Texture[]
            {
                LoadTexture(four.North ?? single, repeat: false),
                LoadTexture(four.East ?? single, repeat: false),
                LoadTexture(four.South ?? single, repeat: false),
                LoadTexture(four.West ?? single, repeat: false)
            };
        }

        private Texture[] LoadVariantCards(UpgradeSpec upg, Texture[] fallback)
        {
            if (upg.Cards != null) return LoadCardSet(upg.Card, upg.Cards);
            if (!string.IsNullOrEmpty(upg.Card)) return LoadCardSet(upg.Card, null);
            return fallback;
        }

        private Texture2D LoadTexture(string relativePath, bool repeat)
        {
            if (string.IsNullOrEmpty(relativePath)) return null;
            byte[] bytes = Package.ReadAssetBytes(relativePath);
            if (bytes == null || bytes.Length == 0)
            {
                Core.Log.Warning($"Missing texture: {Package.DescribeAsset(relativePath)}");
                return null;
            }
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            ImageConversion.LoadImage(tex, bytes);
            tex.name = Path.GetFileNameWithoutExtension(relativePath);
            tex.wrapMode = repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
            tex.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return tex;
        }

        private static Material FindSharedMaterial(Transform root, string name)
        {
            var rs = root.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < rs.Length; i++)
            {
                var ms = rs[i].sharedMaterials;
                for (int j = 0; j < ms.Length; j++)
                    if (ms[j] != null && ms[j].name == name) return ms[j];
            }
            return null;
        }

        private static Dictionary<string, AudioClip> _clipCache;
        private static Dictionary<string, AudioMixerGroup> _mixerGroupCache;

        private static void EnsureAudioAssetCaches()
        {
            if (_clipCache == null)
            {
                _clipCache = new Dictionary<string, AudioClip>(StringComparer.OrdinalIgnoreCase);
                var clips = Resources.FindObjectsOfTypeAll<AudioClip>();
                for (int i = 0; i < clips.Length; i++)
                {
                    var c = clips[i];
                    if (c == null || string.IsNullOrEmpty(c.name)) continue;
                    if (!_clipCache.ContainsKey(c.name)) _clipCache[c.name] = c;
                }
            }
            if (_mixerGroupCache == null)
            {
                _mixerGroupCache = new Dictionary<string, AudioMixerGroup>(StringComparer.OrdinalIgnoreCase);
                var groups = Resources.FindObjectsOfTypeAll<AudioMixerGroup>();
                for (int i = 0; i < groups.Length; i++)
                {
                    var g = groups[i];
                    if (g == null || string.IsNullOrEmpty(g.name)) continue;
                    if (!_mixerGroupCache.ContainsKey(g.name)) _mixerGroupCache[g.name] = g;
                }
            }
        }

        private void ConfigureAudio(Transform t)
        {
            var spec = Package.Audio;
            if (spec == null) return;

            try
            {
                EnsureAudioAssetCaches();

                var audioRoot = t.Find("_AUDIO");
                if (audioRoot == null)
                {
                    var go = new GameObject("_AUDIO");
                    go.transform.SetParent(t, false);
                    audioRoot = go.transform;
                }

                // 1. Swap Corridor's native _AUDIO room-tone clip so Blue Prince's AudioManager fades our room ambience natively
                if (!string.IsNullOrWhiteSpace(spec.AmbienceClip))
                {
                    if (_clipCache.TryGetValue(spec.AmbienceClip, out var ambClip) && ambClip != null)
                    {
                        var ambSrc = audioRoot.GetComponent<AudioSource>();
                        if (ambSrc == null)
                        {
                            ambSrc = audioRoot.gameObject.AddComponent<AudioSource>();
                            ambSrc.loop = true;
                            ambSrc.playOnAwake = true;
                            ambSrc.spatialBlend = 0f;
                            if (_mixerGroupCache.TryGetValue("Room Ambience", out var roomAmbMg))
                                ambSrc.outputAudioMixerGroup = roomAmbMg;
                        }
                        ambSrc.clip = ambClip;
                        ambSrc.loop = true;
                        if (spec.AmbienceVolume >= 0f) ambSrc.volume = spec.AmbienceVolume;
                    }
                    else
                    {
                        Core.Log.Warning($"[CustomRoom.Audio] '{Package.Name}': ambience clip '{spec.AmbienceClip}' not found.");
                    }
                }

                // 2. Attach native AudioReverbZone matching vanilla room acoustics
                if (!string.IsNullOrWhiteSpace(spec.ReverbPreset) &&
                    Enum.TryParse<AudioReverbPreset>(spec.ReverbPreset, ignoreCase: true, out var preset))
                {
                    var rzTr = audioRoot.Find("Audio Reverb Zone");
                    GameObject rzGo = rzTr != null ? rzTr.gameObject : new GameObject("Audio Reverb Zone");
                    if (rzTr == null)
                    {
                        rzGo.transform.SetParent(audioRoot, false);
                        rzGo.transform.localPosition = Vector3.zero;
                    }
                    var rz = rzGo.GetComponent<AudioReverbZone>() ?? rzGo.AddComponent<AudioReverbZone>();
                    rz.reverbPreset = preset;
                    rz.minDistance = spec.ReverbMinDistance > 0f ? spec.ReverbMinDistance : 6.2f;
                    rz.maxDistance = spec.ReverbMaxDistance >= rz.minDistance ? spec.ReverbMaxDistance : rz.minDistance + 1.0f;
                    rz.enabled = true;
                }

                // 3. Attach 3D spatial loops (e.g., Magnetic Tape, torch loop, neon buzz, Windy Shaft, Water Creek)
                if (spec.SpatialLoops != null && spec.SpatialLoops.Count > 0)
                {
                    for (int i = 0; i < spec.SpatialLoops.Count; i++)
                    {
                        var sl = spec.SpatialLoops[i];
                        if (sl == null || string.IsNullOrWhiteSpace(sl.Clip)) continue;
                        if (!_clipCache.TryGetValue(sl.Clip, out var loopClip) || loopClip == null)
                        {
                            Core.Log.Warning($"[CustomRoom.Audio] '{Package.Name}': spatial loop clip '{sl.Clip}' not found.");
                            continue;
                        }
                        var lgo = new GameObject(string.IsNullOrWhiteSpace(sl.Name) ? $"BPR_SpatialLoop_{i + 1}" : sl.Name);
                        lgo.transform.SetParent(audioRoot, false);
                        lgo.transform.localPosition = ToVec3(sl.Position);
                        var src = lgo.AddComponent<AudioSource>();
                        src.clip = loopClip;
                        src.loop = true;
                        src.playOnAwake = true;
                        src.volume = Mathf.Clamp01(sl.Volume);
                        src.pitch = sl.Pitch > 0.05f ? sl.Pitch : 1.0f;
                        src.spatialBlend = 1.0f;
                        float minDist = sl.MinDistance > 0.1f ? sl.MinDistance : 1.2f;
                        float maxDist = sl.MaxDistance > minDist ? sl.MaxDistance : 8.0f;
                        ApplyZeroTail3DRolloff(src, minDist, maxDist);
                        string busName = string.IsNullOrWhiteSpace(sl.MixerGroup) ? "Background Fx" : sl.MixerGroup;
                        if (_mixerGroupCache.TryGetValue(busName, out var mg) && mg != null)
                            src.outputAudioMixerGroup = mg;
                    }
                }
            }
            catch (Exception ex)
            {
                Core.Log.Warning($"[CustomRoom.Audio] '{Package.Name}' audio setup error: {ex.Message}");
            }
        }

        /// <summary>
        /// Applies a smooth inverse-distance custom rolloff curve normalized to [0..1] (1.0 == maxDistance)
        /// reaching strict 0.0 at maxDistance (Unity's built-in Logarithmic rolloff clamps at minDistance/maxDistance forever).
        /// </summary>
        private static void ApplyZeroTail3DRolloff(AudioSource src, float minDist, float maxDist)
        {
            float minD = Mathf.Max(0.1f, minDist);
            float maxD = Mathf.Max(minD + 0.5f, maxDist);
            src.minDistance = minD;
            src.maxDistance = maxD;
            src.rolloffMode = AudioRolloffMode.Custom;

            try
            {
                float tMin = Mathf.Clamp(minD / maxD, 0.02f, 0.90f);
                float t25 = Mathf.Lerp(tMin, 1.0f, 0.25f);
                float t50 = Mathf.Lerp(tMin, 1.0f, 0.50f);
                float t75 = Mathf.Lerp(tMin, 1.0f, 0.75f);

                var curve = new AnimationCurve();
                curve.AddKey(new Keyframe(0f, 1f));
                curve.AddKey(new Keyframe(tMin, 1f));
                curve.AddKey(new Keyframe(t25, (tMin / t25) * 0.75f));
                curve.AddKey(new Keyframe(t50, (tMin / t50) * 0.50f));
                curve.AddKey(new Keyframe(t75, (tMin / t75) * 0.25f));
                curve.AddKey(new Keyframe(1f, 0f));

                src.SetCustomCurve(AudioSourceCurveType.CustomRolloff, curve);
            }
            catch
            {
                src.rolloffMode = AudioRolloffMode.Linear;
            }
        }

        private static Vector3 ToVec3(float[] a) => (a != null && a.Length >= 3) ? new Vector3(a[0], a[1], a[2]) : Vector3.zero;
    }
}
