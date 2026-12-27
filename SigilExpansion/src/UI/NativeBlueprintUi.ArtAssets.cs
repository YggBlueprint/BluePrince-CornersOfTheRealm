using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BluePrinceFramework.UI;
using BluePrinceRooms;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion
{
    public static partial class NativeBlueprintUi
    {
        // --------------------------------------------------------------------
        // Procedural Textures (Royal Scepter Buttons, Stationery, & 8 Realm Sigil Emblems!)
        // --------------------------------------------------------------------
        private static void EnsureAssets()
        {
            if (_assetsReady && _texRoyalBtn != null) return;
            _assetsReady = true;

            _texWhite = new Texture2D(4, 4, TextureFormat.RGBA32, false) { hideFlags = HideFlags.DontUnloadUnusedAsset };
            var wp = new Color[16];
            for (int i = 0; i < 16; i++) wp[i] = Color.white;
            _texWhite.SetPixels(wp);
            _texWhite.Apply(false, false);

            // Authentic Royal Scepter `CONFIRM` button style: near-black fill + crisp thin white border!
            _texRoyalBtn = BuildBorderedTex(256, 64, new Color(0.04f, 0.05f, 0.08f, 0.88f), new Color(0.84f, 0.88f, 0.94f, 0.92f), 2);
            _texRoyalBtnHover = BuildBorderedTex(256, 64, new Color(0.12f, 0.17f, 0.26f, 0.95f), Color.white, 3);
            _texRoyalBtnSelected = BuildBorderedTex(256, 64, new Color(0.14f, 0.25f, 0.42f, 0.96f), new Color(0.98f, 0.90f, 0.56f, 1.0f), 3);
            _texRoyalBtnDisabled = BuildBorderedTex(256, 64, new Color(0.04f, 0.05f, 0.07f, 0.55f), new Color(0.55f, 0.58f, 0.65f, 0.38f), 1);

            _texCircleSdf = BuildCircleSdfTexture(128);
            _texUpArrowSdf = BuildUpArrowSdfTexture(64, 48);
            _texDomeGlowSdf = BuildRadialGlowTexture(128, power: 2.2f);
            _texDomeSkySheenSdf = BuildSnowglobeSkySheenTexture(128);
            _texFolderEmpty = LoadEmbeddedMementoPng("fenn_folder_impound.png") ?? BuildEvidenceFolderIcon(sealedState: false);
            _texFolderSealed = LoadEmbeddedMementoPng("fenn_folder_sealed.png") ?? BuildEvidenceFolderIcon(sealedState: true);
            _texFolderSealedBack = LoadEmbeddedMementoPng("fenn_folder_sealed_back.png");
            _texFolderSealedFront = LoadEmbeddedMementoPng("fenn_folder_sealed_front.png");
            _texAriesBack = LoadEmbeddedMementoPng("fenn_aries_back.png");
            _texAriesFront = LoadEmbeddedMementoPng("fenn_aries_front.png");
        }

        private static Texture2D BuildEvidenceFolderIcon(bool sealedState)
        {
            const int S = 128;
            var tex = new Texture2D(S, S, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontUnloadUnusedAsset };
            var px = new Color[S * S];

            Color ink = new Color(0.05f, 0.05f, 0.07f, 1f);
            Color crimson = sealedState ? new Color(0.74f, 0.17f, 0.20f, 1f) : new Color(0.58f, 0.16f, 0.19f, 1f);
            Color crimsonDark = new Color(0.40f, 0.10f, 0.13f, 1f);
            Color blueprintSlip = new Color(0.32f, 0.62f, 0.92f, 1f);
            Color brass = new Color(0.95f, 0.84f, 0.48f, 1f);
            Color badgeBg = new Color(0.06f, 0.09f, 0.14f, 0.84f);
            Color badgeRim = sealedState ? brass : new Color(0.92f, 0.95f, 1.0f, 0.90f);

            for (int y = 0; y < S; y++)
            {
                float ny = (y / (float)(S - 1)) * 2f - 1f;
                for (int x = 0; x < S; x++)
                {
                    float nx = (x / (float)(S - 1)) * 2f - 1f;
                    float r = Mathf.Sqrt(nx * nx + ny * ny);
                    if (r > 0.98f) { px[y * S + x] = Color.clear; continue; }

                    // Clean circular dark badge with crisp white/gold rim (just like Dovecote's neat floating icon!)
                    Color c = badgeBg;
                    if (r > 0.90f) c = badgeRim;
                    else if (r > 0.85f) c = ink;

                    // Folder silhouette inside circle
                    bool inBody = nx >= -0.52f && nx <= 0.52f && ny >= -0.44f && ny <= 0.28f;
                    bool inTab = nx >= -0.52f && nx <= -0.04f && ny >= 0.24f && ny <= 0.42f;
                    bool inSlip = sealedState && nx >= -0.42f && nx <= 0.42f && ny >= 0.22f && ny <= 0.36f;

                    if (inTab || inBody)
                    {
                        bool border =
                            Mathf.Abs(nx + 0.52f) < 0.06f ||
                            (inBody && (Mathf.Abs(nx - 0.52f) < 0.06f || Mathf.Abs(ny + 0.44f) < 0.06f || (Mathf.Abs(ny - 0.28f) < 0.055f && nx > -0.06f))) ||
                            (inTab && (Mathf.Abs(ny - 0.42f) < 0.055f || Mathf.Abs(nx + 0.04f) < 0.055f));
                        c = border ? ink : (inTab ? crimsonDark : crimson);
                    }
                    if (inSlip) c = blueprintSlip;

                    // Brass clasp / wax seal dot on front of folder
                    float dSeal = Mathf.Sqrt(nx * nx + (ny + 0.08f) * (ny + 0.08f));
                    if (sealedState && dSeal < 0.16f)
                        c = dSeal > 0.12f ? ink : brass;
                    else if (!sealedState && dSeal < 0.09f)
                        c = dSeal > 0.06f ? ink : brass;

                    px[y * S + x] = c;
                }
            }
            tex.SetPixels(px);
            tex.Apply(false, false);
            return tex;
        }

        private static Texture2D BuildBorderedTex(int w, int h, Color fill, Color border, int borderPx)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontUnloadUnusedAsset };
            var px = new Color[w * h];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    bool isB = x < borderPx || x >= w - borderPx || y < borderPx || y >= h - borderPx;
                    px[y * w + x] = isB ? border : fill;
                }
            }
            tex.SetPixels(px);
            tex.Apply(false, false);
            return tex;
        }

        private static Texture2D BuildCircleSdfTexture(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "CotR_CircleSdf",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            var px = new Color[size * size];
            float inv = 1f / (size - 1);
            const float radius = 0.90f;
            float aa = 3.0f / size;
            for (int y = 0; y < size; y++)
            {
                float ny = y * inv * 2f - 1f;
                int row = y * size;
                for (int x = 0; x < size; x++)
                {
                    float nx = x * inv * 2f - 1f;
                    float d = Mathf.Sqrt(nx * nx + ny * ny);
                    float a = Mathf.Clamp01((radius - d) / aa);
                    px[row + x] = new Color(1f, 1f, 1f, a);
                }
            }
            tex.SetPixels(px);
            tex.Apply(false, false);
            return tex;
        }

        private static Texture2D BuildUpArrowSdfTexture(int w, int h)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                name = "CotR_RoyalUpArrow",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            var px = new Color[w * h];
            float invW = 1f / (w - 1);
            float invH = 1f / (h - 1);
            float aa = 2.6f / Mathf.Min(w, h);
            for (int y = 0; y < h; y++)
            {
                // ny = 0 at bottom base, 1 at top apex
                float ny = y * invH;
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    float nx = Mathf.Abs(x * invW * 2f - 1f); // 0 at center, 1 at outer edge
                    // Clean isosceles upward triangle (apex at ny=0.88, base at ny=0.14, half-width 0.78)
                    float t = (ny - 0.14f) / 0.74f;
                    float maxHalfW = (1f - t) * 0.78f;
                    float dEdge = maxHalfW - nx;
                    float dBase = ny - 0.14f;
                    float dTop = 0.88f - ny;
                    float signed = Mathf.Min(dEdge, Mathf.Min(dBase, dTop));
                    float a = Mathf.Clamp01(signed / aa + 0.5f);
                    px[row + x] = new Color(1f, 1f, 1f, a);
                }
            }
            tex.SetPixels(px);
            tex.Apply(false, false);
            return tex;
        }

        private static Texture2D BuildRadialGlowTexture(int size, float power)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "CotR_DomeGlowSdf",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            var px = new Color[size * size];
            float inv = 1f / (size - 1);
            for (int y = 0; y < size; y++)
            {
                float ny = y * inv * 2f - 1f;
                int row = y * size;
                for (int x = 0; x < size; x++)
                {
                    float nx = x * inv * 2f - 1f;
                    float r = Mathf.Sqrt(nx * nx + ny * ny);
                    float falloff = Mathf.Clamp01(1f - r);
                    float a = falloff > 0f ? Mathf.Pow(falloff, power) : 0f;
                    px[row + x] = new Color(1f, 1f, 1f, a);
                }
            }
            tex.SetPixels(px);
            tex.Apply(false, false);
            return tex;
        }

        private static Texture2D BuildSnowglobeSkySheenTexture(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "CotR_DomeSkySheenSdf",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            var px = new Color[size * size];
            float inv = 1f / (size - 1);
            float aa = 4.5f / size;
            for (int y = 0; y < size; y++)
            {
                float ny = y * inv * 2f - 1f; // -1 bottom .. +1 top
                int row = y * size;
                // Weight tint smoothly toward upper sky region so miniature snow & manor stay crisp
                float skyWeight = Mathf.Clamp01((ny + 0.35f) / 1.15f);
                skyWeight = skyWeight * skyWeight * (3f - 2f * skyWeight);
                for (int x = 0; x < size; x++)
                {
                    float nx = x * inv * 2f - 1f;
                    float r = Mathf.Sqrt(nx * nx + ny * ny);
                    float inside = Mathf.Clamp01((0.94f - r) / aa);
                    float rimSoft = Mathf.Clamp01(1f - r * r * 0.25f);
                    px[row + x] = new Color(1f, 1f, 1f, inside * skyWeight * rimSoft);
                }
            }
            tex.SetPixels(px);
            tex.Apply(false, false);
            return tex;
        }

        // --------------------------------------------------------------------
        // Embedded 512x512 Travel Memento Artworks + Dynamic Arch Aries Punches & Mora-Jai 3x3 Corners
        // --------------------------------------------------------------------
        private static readonly Dictionary<string, Texture2D> _embeddedTexCache = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<int, Texture2D> _archAriesPunchCache = new Dictionary<int, Texture2D>();
        private static Texture2D _moraJaiDynamicTex;
        private static string _moraJaiDynamicKey;
        private static int _moraJaiMaskW;
        private static int _moraJaiMaskH;
        private static byte[] _moraJaiCornerRawMap;
        private static byte[] _moraJaiCornerEdgeMap;
        private static byte[] _moraJaiCornerHitMap;
        private static readonly Vector2[] _moraJaiCornerUvCenters = new Vector2[4];
        private static readonly float[] _moraJaiCornerUvTopY = new float[4];
        private static Color32[] _moraJaiBasePxCache;
        private static Color32[] _moraJaiOutPxScratch;
        private static Texture2D _moraJaiLidDynamicTex;
        private static string _moraJaiLidDynamicKey;
        private static Color32[] _moraJaiLidBasePxCache;
        private static Color32[] _moraJaiLidOutPxScratch;

        private static Texture2D GetRealmMementoTexture(RealmId realm, Color accent, MoraJaiColor[] optionalMoraJaiCorners)
        {
            if (realm == RealmId.ArchAries)
            {
                int punches = Mathf.Clamp(ExpansionSaveState.Current.ArchAriesPunches, 0, 7);
                var dynamicCard = GetArchAriesMementoTexture(punches);
                if (dynamicCard != null) return dynamicCard;
            }
            else if (realm == RealmId.MoraJai)
            {
                var dynamicBox = GetMoraJaiMementoTexture(optionalMoraJaiCorners);
                if (dynamicBox != null) return dynamicBox;
                if (optionalMoraJaiCorners != null && optionalMoraJaiCorners.Length == 4)
                    return BuildMoraJaiCharmEmblem(optionalMoraJaiCorners);
            }

            string fileName = realm switch
            {
                RealmId.ArchAries => "arch_aries.png",
                RealmId.Eraja => "eraja.png",
                RealmId.Corarica => "corarica.png",
                RealmId.Verra => "verra.png",
                RealmId.FennAries => "fenn_aries.png",
                RealmId.OrindaAries => (ExpansionSaveState.Current.OrindianRailExpressUnlocked ||
                                        ExpansionSaveState.Current.B2RailSwitchTokenUnlocked)
                    ? "orinda_aries_b2.png"
                    : "orinda_aries.png",
                RealmId.Nuance => "nuance.png",
                RealmId.MoraJai => "mora_jai.png",
                _ => null
            };

            if (!string.IsNullOrEmpty(fileName))
            {
                var embedded = LoadEmbeddedMementoPng(fileName);
                if (embedded != null) return embedded;
            }

            return GetOrBuildRealmEmblem(realm, accent);
        }

        private static Texture2D LoadEmbeddedMementoPng(string fileName) =>
            BluePrinceFramework.Assets.EmbeddedAssetLoader.LoadTexture(
                Assembly.GetExecutingAssembly(), "BluePrinceExpansion.Mementos." + fileName, mipChain: false, FilterMode.Bilinear, TextureWrapMode.Clamp);

        /// <summary>
        /// Renders the Arch Aries Loyalty Card with `punches` (0..7) punched cleanly from top to bottom
        /// using the exact pixel mask in `arch_aries_holes.png` (unpunched holes remain recessed brass targets).
        /// </summary>
        private static Texture2D GetArchAriesMementoTexture(int punches)
        {
            punches = Mathf.Clamp(punches, 0, 7);
            if (_archAriesPunchCache.TryGetValue(punches, out var cached) && cached != null)
                return cached;

            var baseTex = LoadEmbeddedMementoPng("arch_aries.png");
            if (baseTex == null) return null;
            if (punches == 0)
            {
                _archAriesPunchCache[0] = baseTex;
                return baseTex;
            }

            var maskTex = LoadEmbeddedMementoPng("arch_aries_holes.png");
            if (maskTex == null || maskTex.width != baseTex.width || maskTex.height != baseTex.height)
                return baseTex;

            try
            {
                var basePx = baseTex.GetPixels32();
                var maskPx = maskTex.GetPixels32();
                var outPx = new Color32[basePx.Length];

                for (int i = 0; i < basePx.Length; i++)
                {
                    byte code = maskPx[i].r;
                    if (code > 16)
                    {
                        int holeIdx = ((code + 16) / 32) - 1; // 0 (top) .. 6 (bottom)
                        if (holeIdx >= 0 && holeIdx < punches)
                        {
                            outPx[i] = new Color32(0, 0, 0, 0);
                            continue;
                        }
                    }
                    outPx[i] = basePx[i];
                }

                var tex = new Texture2D(baseTex.width, baseTex.height, TextureFormat.RGBA32, false)
                {
                    name = $"CotR_ArchAries_{punches}Punches",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                tex.SetPixels32(outPx);
                tex.Apply(false, false);

                _archAriesPunchCache[punches] = tex;
                return tex;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[NativeBlueprintUi] Arch Aries dynamic punch render error: {ex.Message}");
                return baseTex;
            }
        }

        private static bool EnsureMoraJaiCornerMaskMaps(Texture2D maskTex)
        {
            if (_moraJaiCornerRawMap != null && _moraJaiCornerHitMap != null &&
                maskTex != null && _moraJaiMaskW == maskTex.width && _moraJaiMaskH == maskTex.height)
                return true;

            if (maskTex == null)
                maskTex = LoadEmbeddedMementoPng("mora_jai_corners.png");
            if (maskTex == null) return false;

            int w = maskTex.width;
            int h = maskTex.height;
            int total = w * h;
            var maskPx = maskTex.GetPixels32();
            var raw = new byte[total];
            var edge = new byte[total];
            var hitTmp = new byte[total];
            var hit = new byte[total];

            double[] sumX = new double[4];
            double[] sumY = new double[4];
            int[] counts = new int[4];
            int[] maxY = { -1, -1, -1, -1 };

            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    var m = maskPx[row + x];
                    byte c = 255;
                    if (m.r > 128 && m.g < 128 && m.b < 128) c = 0;      // A9 (Top-Left)
                    else if (m.r < 128 && m.g > 128 && m.b < 128) c = 1; // E9 (Top-Right)
                    else if (m.r < 128 && m.g < 128 && m.b > 128) c = 2; // A1 (Bottom-Left)
                    else if (m.r > 128 && m.g > 128 && m.b < 128) c = 3; // E1 (Bottom-Right)
                    raw[row + x] = c;
                    if (c < 4)
                    {
                        sumX[c] += x;
                        sumY[c] += y;
                        counts[c]++;
                        if (y > maxY[c]) maxY[c] = y;
                    }
                }
            }

            // Inner 2px rim inside each pane for crisp hover highlight
            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    byte c = raw[row + x];
                    if (c >= 4) continue;
                    bool isRim = false;
                    for (int dy = -2; dy <= 2 && !isRim; dy++)
                    {
                        int ny = y + dy;
                        if (ny < 0 || ny >= h) { isRim = true; break; }
                        int nRow = ny * w;
                        for (int dx = -2; dx <= 2; dx++)
                        {
                            int nx = x + dx;
                            if (nx < 0 || nx >= w || raw[nRow + nx] != c)
                            {
                                isRim = true;
                                break;
                            }
                        }
                    }
                    if (isRim) edge[row + x] = 1;
                }
            }

            // Separable dilation (radius 9px) so clicking the brass bezel around a corner tile also registers cleanly
            const int dilateRadius = 9;
            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    byte found = raw[row + x];
                    if (found >= 4)
                    {
                        int x0 = Math.Max(0, x - dilateRadius);
                        int x1 = Math.Min(w - 1, x + dilateRadius);
                        for (int nx = x0; nx <= x1; nx++)
                        {
                            byte v = raw[row + nx];
                            if (v < 4) { found = v; break; }
                        }
                    }
                    hitTmp[row + x] = found;
                }
            }
            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                int y0 = Math.Max(0, y - dilateRadius);
                int y1 = Math.Min(h - 1, y + dilateRadius);
                for (int x = 0; x < w; x++)
                {
                    byte found = hitTmp[row + x];
                    if (found >= 4)
                    {
                        for (int ny = y0; ny <= y1; ny++)
                        {
                            byte v = hitTmp[ny * w + x];
                            if (v < 4) { found = v; break; }
                        }
                    }
                    hit[row + x] = found;
                }
            }

            for (int c = 0; c < 4; c++)
            {
                if (counts[c] > 0)
                {
                    _moraJaiCornerUvCenters[c] = new Vector2((float)(sumX[c] / counts[c]) / w, (float)(sumY[c] / counts[c]) / h);
                    _moraJaiCornerUvTopY[c] = maxY[c] >= 0 ? (maxY[c] + 1f) / h : (_moraJaiCornerUvCenters[c].y + 0.06f);
                }
                else
                {
                    _moraJaiCornerUvCenters[c] = new Vector2(0.5f, 0.5f);
                    _moraJaiCornerUvTopY[c] = 0.56f;
                }
            }

            _moraJaiMaskW = w;
            _moraJaiMaskH = h;
            _moraJaiCornerRawMap = raw;
            _moraJaiCornerEdgeMap = edge;
            _moraJaiCornerHitMap = hit;
            return true;
        }

        private static int HitTestMoraJaiCorner(RectTransform emblemRect, Vector2 screenPos)
        {
            if (emblemRect == null || !emblemRect.gameObject.activeInHierarchy) return -1;
            if (!EnsureMoraJaiCornerMaskMaps(null)) return -1;

            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(emblemRect, screenPos, null, out Vector2 localPt))
                return -1;

            Rect r = emblemRect.rect;
            if (r.width <= 0.01f || r.height <= 0.01f) return -1;

            float u = (localPt.x - r.x) / r.width;
            float v = (localPt.y - r.y) / r.height;
            if (u < 0f || u >= 1f || v < 0f || v >= 1f) return -1;

            int px = Mathf.Clamp((int)(u * _moraJaiMaskW), 0, _moraJaiMaskW - 1);
            int py = Mathf.Clamp((int)(v * _moraJaiMaskH), 0, _moraJaiMaskH - 1);
            byte hit = _moraJaiCornerHitMap[py * _moraJaiMaskW + px];
            return hit < 4 ? hit : -1;
        }

        /// <summary>
        /// Renders the 3x3 Mora-Jai Charm with ONLY the 4 corner panes (A9, E9, A1, E1) dynamically tinted
        /// while preserving the 5 interior ivory tiles and pearlescent glass specular shading.
        /// Optionally highlights a hovered multi-colored corner pane with a crisp glass sheen & ivory inner rim.
        /// </summary>
        private static Texture2D GetMoraJaiMementoTexture(MoraJaiColor[] corners, int hoveredCornerIdx = -1)
        {
            var baseTex = LoadEmbeddedMementoPng("mora_jai.png");
            if (baseTex == null) return null;
            if (corners == null || corners.Length != 4) return baseTex;

            if (hoveredCornerIdx < 0 || hoveredCornerIdx > 3 || corners[hoveredCornerIdx] == MoraJaiColor.None)
                hoveredCornerIdx = -1;

            string key = $"{corners[0]}|{corners[1]}|{corners[2]}|{corners[3]}|h={hoveredCornerIdx}";
            if (_moraJaiDynamicTex != null && _moraJaiDynamicKey == key)
                return _moraJaiDynamicTex;

            if (corners[0] == MoraJaiColor.None && corners[1] == MoraJaiColor.None &&
                corners[2] == MoraJaiColor.None && corners[3] == MoraJaiColor.None)
                return baseTex;

            var maskTex = LoadEmbeddedMementoPng("mora_jai_corners.png");
            if (maskTex == null || maskTex.width != baseTex.width || maskTex.height != baseTex.height)
                return baseTex;
            if (!EnsureMoraJaiCornerMaskMaps(maskTex))
                return baseTex;

            try
            {
                if (_moraJaiBasePxCache == null || _moraJaiBasePxCache.Length != baseTex.width * baseTex.height)
                    _moraJaiBasePxCache = baseTex.GetPixels32();
                if (_moraJaiOutPxScratch == null || _moraJaiOutPxScratch.Length != _moraJaiBasePxCache.Length)
                    _moraJaiOutPxScratch = new Color32[_moraJaiBasePxCache.Length];

                var basePx = _moraJaiBasePxCache;
                var rawMap = _moraJaiCornerRawMap;
                var edgeMap = _moraJaiCornerEdgeMap;
                var outPx = _moraJaiOutPxScratch;

                Color[] targetColors = new Color[4];
                for (int c = 0; c < 4; c++)
                {
                    if (corners[c] == MoraJaiColor.None)
                    {
                        targetColors[c] = Color.clear;
                    }
                    else
                    {
                        var col = MoraJaiColorToUnity(corners[c]);
                        if (c == hoveredCornerIdx)
                            col = Color.Lerp(col, Color.white, 0.24f);
                        targetColors[c] = col;
                    }
                }

                for (int i = 0; i < basePx.Length; i++)
                {
                    byte cornerIdx = rawMap[i];
                    if (cornerIdx < 4 && corners[cornerIdx] != MoraJaiColor.None)
                    {
                        var sp = basePx[i];
                        var tc = targetColors[cornerIdx];
                        bool isHovered = cornerIdx == hoveredCornerIdx;
                        float lum = Mathf.Clamp((sp.r + sp.g + sp.b) / (3f * 245f), isHovered ? 0.78f : 0.65f, isHovered ? 1.14f : 1.08f);
                        float r = tc.r * 255f * lum;
                        float g = tc.g * 255f * lum;
                        float b = tc.b * 255f * lum;
                        if (isHovered && edgeMap[i] != 0)
                        {
                            r = Mathf.Lerp(r, 250f, 0.58f);
                            g = Mathf.Lerp(g, 248f, 0.58f);
                            b = Mathf.Lerp(b, 236f, 0.58f);
                        }
                        byte rr = (byte)Mathf.Clamp(Mathf.RoundToInt(r), 0, 255);
                        byte gg = (byte)Mathf.Clamp(Mathf.RoundToInt(g), 0, 255);
                        byte bb = (byte)Mathf.Clamp(Mathf.RoundToInt(b), 0, 255);
                        outPx[i] = new Color32(rr, gg, bb, sp.a);
                    }
                    else
                    {
                        outPx[i] = basePx[i];
                    }
                }

                if (_moraJaiDynamicTex == null || _moraJaiDynamicTex.width != baseTex.width || _moraJaiDynamicTex.height != baseTex.height)
                {
                    if (_moraJaiDynamicTex != null) Object.Destroy(_moraJaiDynamicTex);
                    _moraJaiDynamicTex = new Texture2D(baseTex.width, baseTex.height, TextureFormat.RGBA32, false)
                    {
                        name = "CotR_MoraJai_Live3x3",
                        wrapMode = TextureWrapMode.Clamp,
                        filterMode = FilterMode.Bilinear,
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                }
                _moraJaiDynamicTex.SetPixels32(outPx);
                _moraJaiDynamicTex.Apply(false, false);
                _moraJaiDynamicKey = key;
                return _moraJaiDynamicTex;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[NativeBlueprintUi] Mora-Jai 3x3 tint render error: {ex.Message}");
                return baseTex;
            }
        }

        /// <summary>
        /// Renders the separated front lid (`mora_jai_lid.png`) with all 4 solved corner panes tinted
        /// and softly illuminated for the Mora-Jai box opening sequence.
        /// </summary>
        private static Texture2D GetMoraJaiLidTexture(MoraJaiColor solvedColor, float paneGlowBoost = 0.24f)
        {
            var lidBase = LoadEmbeddedMementoPng("mora_jai_lid.png");
            if (lidBase == null) return null;
            if (solvedColor == MoraJaiColor.None) return lidBase;

            string key = $"{solvedColor}|b={Mathf.RoundToInt(paneGlowBoost * 100f)}";
            if (_moraJaiLidDynamicTex != null && _moraJaiLidDynamicKey == key)
                return _moraJaiLidDynamicTex;

            var maskTex = LoadEmbeddedMementoPng("mora_jai_corners.png");
            if (maskTex == null || maskTex.width != lidBase.width || maskTex.height != lidBase.height)
                return lidBase;
            if (!EnsureMoraJaiCornerMaskMaps(maskTex))
                return lidBase;

            try
            {
                int total = lidBase.width * lidBase.height;
                if (_moraJaiLidBasePxCache == null || _moraJaiLidBasePxCache.Length != total)
                    _moraJaiLidBasePxCache = lidBase.GetPixels32();
                if (_moraJaiLidOutPxScratch == null || _moraJaiLidOutPxScratch.Length != total)
                    _moraJaiLidOutPxScratch = new Color32[total];

                var basePx = _moraJaiLidBasePxCache;
                var rawMap = _moraJaiCornerRawMap;
                var outPx = _moraJaiLidOutPxScratch;

                Color tc = MoraJaiColorToUnity(solvedColor);
                float boost = Mathf.Clamp01(paneGlowBoost);

                for (int i = 0; i < total; i++)
                {
                    var sp = basePx[i];
                    if (sp.a > 0 && rawMap[i] < 4)
                    {
                        float lum = Mathf.Clamp((sp.r + sp.g + sp.b) / (3f * 245f), 0.65f, 1.08f);
                        float r = tc.r * 255f * lum;
                        float g = tc.g * 255f * lum;
                        float b = tc.b * 255f * lum;
                        if (boost > 0.001f)
                        {
                            r = Mathf.Lerp(r, 255f, boost);
                            g = Mathf.Lerp(g, 255f, boost);
                            b = Mathf.Lerp(b, 255f, boost);
                        }
                        outPx[i] = new Color32(
                            (byte)Mathf.Clamp(Mathf.RoundToInt(r), 0, 255),
                            (byte)Mathf.Clamp(Mathf.RoundToInt(g), 0, 255),
                            (byte)Mathf.Clamp(Mathf.RoundToInt(b), 0, 255),
                            sp.a);
                    }
                    else
                    {
                        outPx[i] = sp;
                    }
                }

                if (_moraJaiLidDynamicTex == null || _moraJaiLidDynamicTex.width != lidBase.width || _moraJaiLidDynamicTex.height != lidBase.height)
                {
                    if (_moraJaiLidDynamicTex != null) Object.Destroy(_moraJaiLidDynamicTex);
                    _moraJaiLidDynamicTex = new Texture2D(lidBase.width, lidBase.height, TextureFormat.RGBA32, false)
                    {
                        name = "CotR_MoraJai_OpenLid",
                        wrapMode = TextureWrapMode.Clamp,
                        filterMode = FilterMode.Bilinear,
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                }
                _moraJaiLidDynamicTex.SetPixels32(outPx);
                _moraJaiLidDynamicTex.Apply(false, false);
                _moraJaiLidDynamicKey = key;
                return _moraJaiLidDynamicTex;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[NativeBlueprintUi] Mora-Jai open lid tint error: {ex.Message}");
                return lidBase;
            }
        }

        private static void GetMoraJaiGlowPalette(MoraJaiColor color, out Color outerGlow, out Color innerCore)
        {
            switch (color)
            {
                case MoraJaiColor.Blue:
                    outerGlow = new Color(0.29f, 0.67f, 1.00f, 1f);
                    innerCore = new Color(0.84f, 0.95f, 1.00f, 1f);
                    break;
                case MoraJaiColor.Red:
                    outerGlow = new Color(1.00f, 0.30f, 0.27f, 1f);
                    innerCore = new Color(1.00f, 0.84f, 0.81f, 1f);
                    break;
                case MoraJaiColor.Purple:
                    outerGlow = new Color(0.73f, 0.45f, 1.00f, 1f);
                    innerCore = new Color(0.93f, 0.85f, 1.00f, 1f);
                    break;
                case MoraJaiColor.Yellow:
                    outerGlow = new Color(1.00f, 0.85f, 0.34f, 1f);
                    innerCore = new Color(1.00f, 0.97f, 0.80f, 1f);
                    break;
                case MoraJaiColor.Green:
                    outerGlow = new Color(0.32f, 0.90f, 0.49f, 1f);
                    innerCore = new Color(0.84f, 1.00f, 0.89f, 1f);
                    break;
                case MoraJaiColor.Pink:
                    outerGlow = new Color(1.00f, 0.53f, 0.81f, 1f);
                    innerCore = new Color(1.00f, 0.88f, 0.96f, 1f);
                    break;
                case MoraJaiColor.Orange:
                    outerGlow = new Color(1.00f, 0.60f, 0.23f, 1f);
                    innerCore = new Color(1.00f, 0.92f, 0.78f, 1f);
                    break;
                case MoraJaiColor.Black:
                    // Eerie Orindian eclipse radiance so Black symmetry shines unmistakably against the dark inspect scrim
                    outerGlow = new Color(0.38f, 0.41f, 0.64f, 1f);
                    innerCore = new Color(0.82f, 0.84f, 0.96f, 1f);
                    break;
                default:
                    outerGlow = new Color(0.86f, 0.90f, 0.98f, 1f);
                    innerCore = Color.white;
                    break;
            }
        }

        // --------------------------------------------------------------------
        // Procedural Fallback Medallions (Used only if an embedded memento PNG is missing)
        // --------------------------------------------------------------------
        private static Texture2D GetOrBuildRealmEmblem(RealmId realm, Color accent)
        {
            if (_realmEmblemCache.TryGetValue(realm, out var cached) && cached != null)
                return cached;

            var tex = BuildRealmSigilMedallion(realm, accent);
            _realmEmblemCache[realm] = tex;
            return tex;
        }

        private static Texture2D BuildRealmSigilMedallion(RealmId realm, Color accent)
        {
            const int S = 384;
            var tex = new Texture2D(S, S, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontUnloadUnusedAsset };
            var px = new Color[S * S];
            float cx = S * 0.5f;
            float cy = S * 0.5f;

            Color discBg = Color.Lerp(new Color(0.08f, 0.10f, 0.15f, 1f), accent, 0.24f);
            Color inkBright = Color.Lerp(Color.white, accent, 0.28f);
            Color ringGold = Color.Lerp(new Color(0.95f, 0.90f, 0.72f, 1f), accent, 0.35f);
            Color darkInk = new Color(0.02f, 0.03f, 0.05f, 1f);

            int rayCount = realm switch
            {
                RealmId.OrindaAries => 3,
                RealmId.ArchAries => 3,
                RealmId.Eraja => 3,
                RealmId.FennAries => 4,
                RealmId.Corarica => 4,
                RealmId.Nuance => 5,
                RealmId.Verra => 6,
                _ => 4
            };

            for (int y = 0; y < S; y++)
            {
                for (int x = 0; x < S; x++)
                {
                    float dx = (x - cx) / (S * 0.48f);
                    float dy = (y - cy) / (S * 0.48f);
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    if (r > 1.0f) { px[y * S + x] = Color.clear; continue; }

                    Color col = discBg;
                    if (r > 0.96f) col = darkInk;
                    else if (r > 0.925f) col = ringGold;
                    else if (r > 0.895f) col = darkInk;
                    else if (r > 0.76f)
                    {
                        col = Color.Lerp(discBg, darkInk, 0.45f);
                        // Outer border dots (Orinda Aries canonical 32 alternating big/small dots, or realm ring motifs!)
                        float ang = Mathf.Atan2(dy, dx);
                        if (ang < 0f) ang += Mathf.PI * 2f;
                        int segs = realm == RealmId.OrindaAries ? 32 : 24;
                        float step = (Mathf.PI * 2f) / segs;
                        int idx = Mathf.RoundToInt(ang / step) % segs;
                        float targetAng = idx * step;
                        float dAng = Mathf.Abs(Mathf.DeltaAngle(ang * Mathf.Rad2Deg, targetAng * Mathf.Rad2Deg) * Mathf.Deg2Rad);
                        float dotDist = Mathf.Sqrt((r - 0.828f) * (r - 0.828f) + (dAng * 0.828f) * (dAng * 0.828f));
                        float dotRad = (idx % 2 == 0) ? 0.034f : 0.017f;
                        if (dotDist < dotRad) col = ringGold;
                    }
                    else if (r > 0.735f) col = ringGold;
                    else if (r > 0.715f) col = darkInk;
                    else
                    {
                        // Inner wheel: subtle 8-sector lines
                        float ang = Mathf.Atan2(dy, dx);
                        float deg = (ang * Mathf.Rad2Deg + 360f) % 360f;
                        float sectorDist = Mathf.Min(deg % 45f, 45f - (deg % 45f));
                        if (r > 0.25f && sectorDist < 1.1f) col = Color.Lerp(discBg, darkInk, 0.55f);

                        // Canonical Orinda Aries Y-rays (45°, 135°, 270°) with triple crossbars!
                        if (realm == RealmId.OrindaAries)
                        {
                            float[] rayAngles = { 45f, 135f, 270f };
                            for (int k = 0; k < rayAngles.Length; k++)
                            {
                                float rad = rayAngles[k] * Mathf.Deg2Rad;
                                float ux = Mathf.Cos(rad), uy = Mathf.Sin(rad);
                                float along = dx * ux + dy * uy;
                                float perp = Mathf.Abs(-dx * uy + dy * ux);
                                if (along > 0.20f && along < 0.67f && perp < 0.014f) col = ringGold;
                                // Triple crossbars near outer end
                                if (perp < 0.085f && (Mathf.Abs(along - 0.50f) < 0.011f || Mathf.Abs(along - 0.555f) < 0.011f || Mathf.Abs(along - 0.61f) < 0.011f))
                                    col = ringGold;
                            }
                            // Stepped vertical tablet/mirror core (1:1 Orinda Aries Inner Sanctum silhouette!)
                            float ax = Mathf.Abs(dx), ay = Mathf.Abs(dy);
                            bool inCore = (ax < 0.145f && ay < 0.23f) || (ax < 0.085f && ay < 0.305f);
                            bool inCoreOutline = (ax < 0.175f && ay < 0.255f) || (ax < 0.115f && ay < 0.335f);
                            if (inCore) col = inkBright;
                            else if (inCoreOutline) col = darkInk;
                        }
                        else
                        {
                            // Distinct stylized radiating sigil geometry per Realm
                            float stepDeg = 360f / rayCount;
                            for (int k = 0; k < rayCount; k++)
                            {
                                float rad = (90f + k * stepDeg) * Mathf.Deg2Rad;
                                float ux = Mathf.Cos(rad), uy = Mathf.Sin(rad);
                                float along = dx * ux + dy * uy;
                                float perp = Mathf.Abs(-dx * uy + dy * ux);
                                if (along > 0.18f && along < 0.66f && perp < 0.016f) col = ringGold;
                                if (perp < 0.07f && Mathf.Abs(along - 0.54f) < 0.012f) col = ringGold;
                            }
                            // Realm core emblem (diamond / octagon / shield silhouette)
                            float manh = Mathf.Abs(dx) + Mathf.Abs(dy);
                            float cheb = Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dy));
                            float coreD = realm == RealmId.Verra ? r : (realm == RealmId.FennAries ? manh * 0.78f : Mathf.Lerp(r, cheb, 0.5f));
                            if (coreD < 0.22f) col = inkBright;
                            else if (coreD < 0.255f) col = darkInk;
                        }
                    }

                    px[y * S + x] = col;
                }
            }
            tex.SetPixels(px);
            tex.Apply(false, false);
            return tex;
        }

        private static Texture2D BuildMoraJaiCharmEmblem(MoraJaiColor[] corners)
        {
            const int S = 384;
            var tex = new Texture2D(S, S, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontUnloadUnusedAsset };
            var px = new Color[S * S];
            Color ivory = new Color(0.92f, 0.91f, 0.86f, 1f);
            Color darkInk = new Color(0.05f, 0.06f, 0.09f, 1f);
            Color shadow = new Color(0.70f, 0.69f, 0.64f, 1f);

            Color cNW = MoraJaiColorToUnity(corners[0]);
            Color cNE = MoraJaiColorToUnity(corners[1]);
            Color cSW = MoraJaiColorToUnity(corners[2]);
            Color cSE = MoraJaiColorToUnity(corners[3]);

            for (int y = 0; y < S; y++)
            {
                float ny = (y / (float)(S - 1)) * 2f - 1f;
                for (int x = 0; x < S; x++)
                {
                    float nx = (x / (float)(S - 1)) * 2f - 1f;
                    float ax = Mathf.Abs(nx), ay = Mathf.Abs(ny);
                    if (ax > 0.84f || ay > 0.84f) { px[y * S + x] = Color.clear; continue; }

                    Color col = ivory;
                    if (ax > 0.80f || ay > 0.80f) col = darkInk;
                    else if (ax > 0.74f || ay > 0.74f) col = shadow;
                    else if (ax < 0.05f || ay < 0.05f) col = ivory;
                    else if (ax > 0.08f && ax < 0.66f && ay > 0.08f && ay < 0.66f)
                    {
                        bool paneBorder = ax < 0.11f || ax > 0.63f || ay < 0.11f || ay > 0.63f;
                        if (paneBorder) col = darkInk;
                        else if (nx < 0f && ny > 0f) col = cNW;
                        else if (nx > 0f && ny > 0f) col = cNE;
                        else if (nx < 0f && ny < 0f) col = cSW;
                        else col = cSE;
                    }
                    px[y * S + x] = col;
                }
            }
            tex.SetPixels(px);
            tex.Apply(false, false);
            return tex;
        }
    }
}
