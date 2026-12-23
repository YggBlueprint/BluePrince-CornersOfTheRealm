using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using BluePrinceExpansion.World;
using BluePrinceRooms;
using HarmonyLib;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppHutongGames.PlayMaker.Actions;
using Il2CppPathologicalGames;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion
{
    public sealed partial class YellowShopUpgrades
    {
        // ============================================================================================
        // 5. UNIFIED PLAYMAKER INTCOMPARE HARMONY PREFIX (DISCOUNTS + SHOWROOM HEIST)
        // ============================================================================================

        private static void ShopPrice_IntCompare_Prefix(IntCompare __instance)
        {
            if (!_priceInterceptArmed) return;

            try
            {
                if (__instance == null) return;
                var owner = __instance.Owner;
                if (owner == null) return;

                var ptrs = _armedFsmOwnerPtrs;
                if (ptrs == null || !ptrs.Contains(owner.Pointer)) return;

                var int1 = __instance.integer1;
                var int2 = __instance.integer2;
                if (int1 == null || int2 == null) return;

                if (!string.Equals(int1.Name, "Gold", StringComparison.OrdinalIgnoreCase)) return;
                if (!string.Equals(int2.Name, "charge amount", StringComparison.OrdinalIgnoreCase)) return;

                int orig = int2.Value;
                if (orig <= 0) return; // Respect ArchAriesLoyaltyCard if already made FREE!

                string key = _armedShopKey;
                int variant = _armedShopVariant;
                int param = _armedParamValue;

                if (key == "COMMISSARY" && variant == 1)
                {
                    int slotIdx = 0;
                    _armedOwnerToSlot?.TryGetValue(owner.Pointer, out slotIdx);
                    if (slotIdx == param)
                        int2.Value = Math.Max(1, orig / 2);
                }
                else if (key == "SHOWROOM" && variant == 1)
                {
                    int2.Value = Math.Max(1, (int)Math.Round(orig * 0.80));
                }
                else if (key == "SHOWROOM" && variant == 3)
                {
                    int2.Value = 0;
                    _priceInterceptArmed = false;
                    _instance?.QueueShowroomHeistClose();
                }
                else if (key == "ARMORY" && variant == 2 && param > 0)
                {
                    int2.Value = Math.Max(1, orig - param);
                }
                else if (key == "GIFTSHOP" && variant == 3 && param > 0)
                {
                    int2.Value = Math.Max(1, (int)Math.Round(orig * (100 - param) / 100.0));
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[YellowShopUpgrades] ShopPrice_IntCompare_Prefix error: {ex.Message}");
            }
        }

        private void QueueShowroomHeistClose()
        {
            if (_showroomHeistLockedToday || _showroomHeistPendingClose) return;

            _showroomHeistPendingClose = true;
            _showroomHeistExitSent = false;
            _showroomHeistTriggerTime = Time.unscaledTime;
            _showroomHeistExitSentAt = 0f;
            _showroomHeistMenuGo = null;

            for (int i = 0; i < _menuStates.Count; i++)
            {
                if (_menuStates[i].Shop.Key == "SHOWROOM" && _menuStates[i].MenuGo != null)
                {
                    _showroomHeistMenuGo = _menuStates[i].MenuGo;
                    break;
                }
            }

            // Immediately block clicking a 2nd item during the brief handoff while the stolen item grant completes
            DisableHeistMenuItemColliders(_showroomHeistMenuGo);
        }

        private void DisableHeistMenuItemColliders(GameObject menuGo)
        {
            RestoreDisabledHeistMenuColliders();
            if (menuGo == null) return;

            Transform colsRoot = menuGo.transform.Find("Colliders");
            if (colsRoot != null)
            {
                for (int i = 1; i <= 5; i++)
                {
                    var tf = colsRoot.Find("Collider " + i);
                    var col = tf != null ? tf.GetComponent<Collider>() : null;
                    if (col != null && col.enabled)
                    {
                        col.enabled = false;
                        _disabledHeistMenuColliders.Add(col);
                    }
                }
            }

            var item5ColTf = menuGo.transform.Find("Prices and Item Names/Item 5 Name/Collider 5");
            var item5Col = item5ColTf != null ? item5ColTf.GetComponent<Collider>() : null;
            if (item5Col != null && item5Col.enabled)
            {
                item5Col.enabled = false;
                _disabledHeistMenuColliders.Add(item5Col);
            }
        }

        private void RestoreDisabledHeistMenuColliders()
        {
            for (int i = 0; i < _disabledHeistMenuColliders.Count; i++)
            {
                var c = _disabledHeistMenuColliders[i];
                if (c != null) c.enabled = true;
            }
            _disabledHeistMenuColliders.Clear();
        }

        private void TickShowroomHeistClose(float now)
        {
            // Step 1: Wait ~0.35s so Showroom Menu's purchase FSM finishes granting the stolen item cleanly
            if (!_showroomHeistExitSent)
            {
                if (now < _showroomHeistTriggerTime + 0.35f) return;

                if (_activePriceCache != null)
                    RestoreShopPriceOverrides(_activePriceCache);

                if (_showroomHeistMenuGo != null && _showroomHeistMenuGo.activeInHierarchy)
                    CloseShopMenuCleanly(_showroomHeistMenuGo);

                _showroomHeistExitSent = true;
                _showroomHeistExitSentAt = now;
                return;
            }

            // Step 2: Wait for Showroom Menu's native Exit Sign to finish CutBacktoCamera + UnFreeze!
            bool menuStillOpen = _showroomHeistMenuGo != null && _showroomHeistMenuGo.activeInHierarchy;
            if (!menuStillOpen)
            {
                CompleteShowroomHeistLockdown();
                return;
            }

            // Step 3: Failsafe recovery if Exit Sign didn't close the menu within 1.1s (never allow a soft-lock!)
            if (now >= _showroomHeistExitSentAt + 1.1f)
            {
                ForceRestorePlayerFromShowroomMenu(_showroomHeistMenuGo);
                CompleteShowroomHeistLockdown();
            }
        }

        private void CompleteShowroomHeistLockdown()
        {
            _showroomHeistPendingClose = false;
            _showroomHeistExitSent = false;
            _showroomHeistLockedToday = true;
            RestoreDisabledHeistMenuColliders();

            // Lock both doors, disable Showroom counter collider, and pop up Closed Exhibit fake guards!
            var gm = GridManager.Instance;
            var roomGo = _lastShowroomRoomGo ?? (gm != null && gm.LastRoom != null ? gm.LastRoom.gameObject : null);
            if (roomGo != null && roomGo.name.IndexOf("Showroom", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                LockAllDoorsInRoom(roomGo.transform);
                DisableShopCounterColliders(roomGo.transform);
                SpawnShowroomHeistFakeGuards(roomGo.transform, animate: true);
            }

            ExpansionAudioService.PlayOneShot2D("Security_Door_Triple_Beep", 0.55f, 1.0f, MixerBus.Gameplay);
            ExpansionAudioService.PlayOneShot2D("Lock_Door_Turn", 0.78f, 0.92f, MixerBus.Gameplay);
            ExpansionCore.DebugInfo("[YellowShopUpgrades] Showroom Heist complete: menu closed & player restored, shop/doors locked, Closed Exhibit fake guards deployed.");
        }

        private static bool CloseShopMenuCleanly(GameObject menuGo)
        {
            if (menuGo == null || !menuGo.activeInHierarchy) return true;
            var exitSign = menuGo.transform.Find("Colliders/Exit Sign");
            if (exitSign != null)
            {
                var fsms = exitSign.GetComponents<PlayMakerFSM>();
                for (int i = 0; i < fsms.Length; i++)
                {
                    var f = fsms[i];
                    if (f == null) continue;
                    // Verified in level2: Exit Sign uses lowercase "click" (preceded by "hov") to run
                    // CutBacktoCamera + UnFreeze on FPSController - Prince and deactivate Showroom Menu.
                    if (f.Fsm.HasEvent("click"))
                    {
                        if (f.Fsm.HasEvent("hov")) f.SendEvent("hov");
                        f.SendEvent("click");
                        return true;
                    }
                    if (f.Fsm.HasEvent("Click"))
                    {
                        if (f.Fsm.HasEvent("hov")) f.SendEvent("hov");
                        f.SendEvent("Click");
                        return true;
                    }
                    if (f.Fsm.HasEvent("MOUSE DOWN"))
                    {
                        f.SendEvent("MOUSE DOWN");
                        return true;
                    }
                }
            }
            return false;
        }

        private void ForceRestorePlayerFromShowroomMenu(GameObject menuGo)
        {
            if (menuGo != null && menuGo.activeInHierarchy)
                menuGo.SetActive(false);

            // Disable Showroom Camera inside Showroom room if still active
            var gm = GridManager.Instance;
            var roomGo = _lastShowroomRoomGo ?? (gm != null && gm.LastRoom != null ? gm.LastRoom.gameObject : null);
            if (roomGo != null)
            {
                var showCamTf = roomGo.transform.Find("_GAMEPLAY/Showroom Menu/Showroom Camera");
                if (showCamTf != null && showCamTf.gameObject.activeSelf)
                    showCamTf.gameObject.SetActive(false);
            }

            // Re-enable player FPS camera & unfreeze FPSController - Prince
            var sys = GameObject.Find("/__SYSTEM");
            if (sys != null)
            {
                var fpsTf = sys.transform.Find("FPS Home/FPSController - Prince");
                if (fpsTf != null)
                {
                    var camTf = fpsTf.Find("FirstPersonCharacter");
                    var cam = camTf != null ? camTf.GetComponent<Camera>() : null;
                    if (cam != null) cam.enabled = true;

                    var fsms = fpsTf.GetComponents<PlayMakerFSM>();
                    for (int i = 0; i < fsms.Length; i++)
                    {
                        if (fsms[i] != null && fsms[i].Fsm.HasEvent("UnFreeze"))
                            fsms[i].SendEvent("UnFreeze");
                    }
                }
            }

            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
            var gmObj = GameObject.Find("/Global Manager");
            var gmFsm = gmObj != null ? gmObj.GetComponent<PlayMakerFSM>() : null;
            var cursorVar = gmFsm?.FsmVariables?.FindFsmInt("NewCursor");
            if (cursorVar != null) cursorVar.Value = 2; // 2-CURSOR_FAINT (exploration reticle)
        }

        // ============================================================================================
        // 5b. CLOSED EXHIBIT CARDBOARD FAKE GUARDS (SHOWROOM HEIST FLAVOR)
        // ============================================================================================

        private static readonly (Vector3 LocalPos, float LocalYaw)[] ShowroomFakeGuardPlacements =
        {
            // Flanking East displays facing the center aisle (where the player stands after exiting Showroom Menu)
            (new Vector3(1.55f, 0f, -2.10f), -138f),
            (new Vector3(1.55f, 0f,  2.10f),  -42f),
            // Standing sentinel beside the locked North & South doors (offset from door thresholds so player is never trapped!)
            (new Vector3(-1.18f, 0f, -3.55f),  22f),
            (new Vector3(-1.18f, 0f,  3.55f), 158f),
        };

        private void SpawnShowroomHeistFakeGuards(Transform roomRoot, bool animate)
        {
            if (roomRoot == null) return;
            if (roomRoot.Find(FakeGuardsContainerName) != null) return;

            var mesh = LoadClosedExhibitFakeGuardMesh();
            var mat = GetFakeGuardMaterial();
            if (mesh == null || mat == null) return;

            var container = new GameObject(FakeGuardsContainerName);
            container.transform.SetParent(roomRoot, false);
            container.transform.localPosition = Vector3.zero;
            container.transform.localRotation = Quaternion.identity;
            container.transform.localScale = Vector3.one;

            int layer1 = LayerMask.NameToLayer("Light Layer 1");
            if (layer1 < 0) layer1 = 11;

            Vector3 playerPos = Vector3.zero;
            bool hasPlayer = false;
            var mainCam = Camera.main;
            if (mainCam != null)
            {
                playerPos = mainCam.transform.position;
                hasPlayer = true;
            }

            float now = Time.unscaledTime;
            for (int i = 0; i < ShowroomFakeGuardPlacements.Length; i++)
            {
                var (localPos, localYaw) = ShowroomFakeGuardPlacements[i];
                Vector3 worldPos = roomRoot.TransformPoint(localPos);

                // Never spawn a guard directly inside the player's body capsule
                if (hasPlayer)
                {
                    float dx = worldPos.x - playerPos.x;
                    float dz = worldPos.z - playerPos.z;
                    if (dx * dx + dz * dz < 0.85f * 0.85f)
                        continue;
                }

                var guardGo = new GameObject("FakeGuard_" + (i + 1));
                guardGo.layer = layer1;
                guardGo.transform.SetParent(container.transform, false);
                guardGo.transform.localPosition = localPos;
                guardGo.transform.localRotation = Quaternion.Euler(animate ? 86f : 0f, localYaw, 0f);
                guardGo.transform.localScale = Vector3.one;

                var mf = guardGo.AddComponent<MeshFilter>();
                mf.sharedMesh = mesh;

                var mr = guardGo.AddComponent<MeshRenderer>();
                mr.sharedMaterial = mat;
                mr.shadowCastingMode = ShadowCastingMode.On;
                mr.receiveShadows = true;

                var col = guardGo.AddComponent<BoxCollider>();
                col.center = new Vector3(0f, 1.15f, -0.02f);
                col.size = new Vector3(0.68f, 2.30f, 0.34f);

                if (animate)
                    _poppingFakeGuards.Add((guardGo.transform, localYaw, now + i * 0.055f));
            }
        }

        private void TickShowroomFakeGuardPopups(float now)
        {
            const float duration = 0.26f;
            for (int i = _poppingFakeGuards.Count - 1; i >= 0; i--)
            {
                var (tf, targetYaw, startTime) = _poppingFakeGuards[i];
                if (tf == null)
                {
                    _poppingFakeGuards.RemoveAt(i);
                    continue;
                }
                if (now < startTime) continue;

                float t = (now - startTime) / duration;
                if (t >= 1f)
                {
                    tf.localRotation = Quaternion.Euler(0f, targetYaw, 0f);
                    _poppingFakeGuards.RemoveAt(i);
                }
                else
                {
                    // Springy cardboard cutout snap upright (86° -> slight -5° overshoot -> 0°)
                    float ease = 1f - (1f - t) * (1f - t);
                    float overshoot = Mathf.Sin(t * Mathf.PI) * -5.5f * (1f - t * 0.5f);
                    float pitch = Mathf.Lerp(86f, 0f, ease) + overshoot;
                    tf.localRotation = Quaternion.Euler(pitch, targetYaw, 0f);
                }
            }
        }

        private static Material GetFakeGuardMaterial()
        {
            if (_cachedFakeGuardMat != null) return _cachedFakeGuardMat;

            var all = Resources.FindObjectsOfTypeAll<Material>(); // perf-ok: one-shot on Showroom Heist only
            Material fallback = null;
            for (int i = 0; i < all.Length; i++)
            {
                var m = all[i];
                if (m == null) continue;
                if (string.Equals(m.name, "Bequest__MasterMaterial", StringComparison.Ordinal))
                {
                    _cachedFakeGuardMat = m;
                    return m;
                }
                if (fallback == null && string.Equals(m.name, "Bequest_NoRamp", StringComparison.Ordinal))
                    fallback = m;
            }
            _cachedFakeGuardMat = fallback;
            return _cachedFakeGuardMat;
        }

        private static Mesh LoadClosedExhibitFakeGuardMesh()
        {
            if (_cachedFakeGuardMesh != null) return _cachedFakeGuardMesh;

            try
            {
                var provider = BluePrinceFramework.Assets.VanillaMeshProvider.Instance;
                provider.RequestAsset(FakeGuardAddressablesKey);
                if (!provider.TryGetAddressablesData(FakeGuardAddressablesKey, out var ceData) || ceData?.Meshes == null)
                    return null;

                Mesh srcMesh = null;
                for (int i = 0; i < ceData.Meshes.Count; i++)
                {
                    var cand = ceData.Meshes[i];
                    if (cand == null || !cand.isReadable || cand.subMeshCount != 3) continue;
                    var sub2 = cand.GetTriangles(2);
                    if (sub2 != null && sub2.Length == 238 * 3)
                    {
                        srcMesh = cand;
                        break;
                    }
                }
                if (srcMesh == null)
                {
                    ExpansionCore.Log.Warning("[YellowShopUpgrades] Could not locate Closed Exhibit guard submesh at runtime.");
                    return null;
                }

                var mg = provider.GetManagedMesh(srcMesh);
                if (mg == null || mg.SubTris == null || mg.SubTris.Length < 3) return null;

                var tris = mg.SubTris[2];
                var remap = new Dictionary<int, int>(420);
                var ordered = new List<int>(420);
                var outTris = new int[tris.Length];
                for (int i = 0; i < tris.Length; i++)
                {
                    int vi = tris[i];
                    if (!remap.TryGetValue(vi, out int idx))
                    {
                        idx = ordered.Count;
                        remap[vi] = idx;
                        ordered.Add(vi);
                    }
                    outTris[i] = idx;
                }

                int vc = ordered.Count;
                float cx0 = 0f, cz0 = 0f;
                for (int i = 0; i < vc; i++)
                {
                    var v = mg.Verts[ordered[i]];
                    cx0 += v.x;
                    cz0 += v.z;
                }
                cx0 /= vc;
                cz0 /= vc;

                // Straighten slight Closed Exhibit room yaw (~5 deg) via horizontal principal axis
                float sxx = 0f, szz = 0f, sxz = 0f;
                for (int i = 0; i < vc; i++)
                {
                    var v = mg.Verts[ordered[i]];
                    float dx = v.x - cx0;
                    float dz = v.z - cz0;
                    sxx += dx * dx;
                    szz += dz * dz;
                    sxz += dx * dz;
                }
                float yaw = 0.5f * Mathf.Atan2(2f * sxz, sxx - szz);
                float ca = Mathf.Cos(yaw);
                float sa = Mathf.Sin(yaw);

                var rotVerts = new Vector3[vc];
                var rotNrms = new Vector3[vc];
                var uvs = new Vector2[vc];
                float minX = float.MaxValue, maxX = float.MinValue;
                float minY = float.MaxValue;
                float minZ = float.MaxValue, maxZ = float.MinValue;

                for (int i = 0; i < vc; i++)
                {
                    int srcIdx = ordered[i];
                    var v = mg.Verts[srcIdx];
                    float dx = v.x - cx0;
                    float dz = v.z - cz0;
                    float rx = dx * ca + dz * sa;
                    float rz = -dx * sa + dz * ca;
                    rotVerts[i] = new Vector3(rx, v.y, rz);
                    if (rx < minX) minX = rx;
                    if (rx > maxX) maxX = rx;
                    if (v.y < minY) minY = v.y;
                    if (rz < minZ) minZ = rz;
                    if (rz > maxZ) maxZ = rz;

                    var n = mg.Normals[srcIdx];
                    var rn = new Vector3(n.x * ca + n.z * sa, n.y, -n.x * sa + n.z * ca);
                    rotNrms[i] = rn.sqrMagnitude > 1e-6f ? rn.normalized : Vector3.forward;
                    uvs[i] = mg.Uv0[srcIdx];
                }

                float offX = 0.5f * (minX + maxX);
                float offZ = 0.5f * (minZ + maxZ);
                for (int i = 0; i < vc; i++)
                {
                    var p = rotVerts[i];
                    rotVerts[i] = new Vector3(p.x - offX, p.y - minY, p.z - offZ);
                }

                var mesh = new Mesh
                {
                    name = "CotR_ClosedExhibitFakeGuard",
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                mesh.SetVertices(rotVerts);
                mesh.SetUVs(0, uvs);
                mesh.SetNormals(rotNrms);
                mesh.SetTriangles(outTris, 0);
                mesh.RecalculateBounds();

                _cachedFakeGuardMesh = mesh;
                return mesh;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[YellowShopUpgrades] Failed loading Closed Exhibit fake guard mesh: {ex.Message}");
                return null;
            }
        }

        private static void DisarmShopPriceIntercepts()
        {
            _priceInterceptArmed = false;
            _armedShopKey = null;
            _armedShopVariant = 0;
            _armedParamValue = 0;
            _armedFsmOwnerPtrs = null;
            _armedOwnerToSlot = null;
        }

        // ============================================================================================
        // 6. DYNAMIC MENU PRICE TMP CACHE & STYLING
        // ============================================================================================

        private ShopPriceCache GetOrBuildShopPriceCache(GameObject menuGo, string shopKey)
        {
            IntPtr ptr = menuGo.Pointer;
            if (_priceCaches.TryGetValue(ptr, out var existing))
                return existing;

            var cache = new ShopPriceCache { MenuGo = menuGo, ShopKey = shopKey };
            cache.FsmOwnerPtrs.Add(ptr);

            var fsms = menuGo.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
            {
                var f = fsms[i];
                if (f == null || f.gameObject == null) continue;
                IntPtr ownerPtr = f.gameObject.Pointer;
                cache.FsmOwnerPtrs.Add(ownerPtr);

                int slotIdx = ExtractSlotNumber(f.gameObject.name);
                if (slotIdx > 0 && !cache.OwnerToSlotIndex.ContainsKey(ownerPtr))
                    cache.OwnerToSlotIndex[ownerPtr] = slotIdx;
            }

            bool isArmory = shopKey == "ARMORY";
            var tmps = menuGo.GetComponentsInChildren<TMP_Text>(true);
            for (int i = 0; i < tmps.Length; i++)
            {
                var tmp = tmps[i];
                if (tmp == null || tmp.gameObject == null) continue;
                string n = tmp.gameObject.name ?? "";
                if (n.IndexOf("ShopUpgradeDisk", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("CotR_YellowShop", StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;

                bool isPriceByName = n.IndexOf("Price", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isArmoryPrice = isArmory &&
                    (string.Equals(n, "8", StringComparison.Ordinal) ||
                     (tmp.transform.parent != null &&
                      string.Equals(tmp.transform.parent.name, "Default", StringComparison.OrdinalIgnoreCase) &&
                      TryParsePlainPositiveInt(tmp.text, out _)));

                if (!isPriceByName && !isArmoryPrice) continue;

                cache.PriceSlots.Add(new DiscountPriceSlot
                {
                    Tmp = tmp,
                    SlotIndex = ExtractSlotNumber(n)
                });
            }

            _priceCaches[ptr] = cache;
            return cache;
        }

        private static int ExtractSlotNumber(string name)
        {
            if (string.IsNullOrEmpty(name)) return 0;
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (c >= '1' && c <= '7')
                {
                    bool prevIsDigit = i > 0 && char.IsDigit(name[i - 1]);
                    bool nextIsDigit = i + 1 < name.Length && char.IsDigit(name[i + 1]);
                    if (!prevIsDigit && !nextIsDigit)
                        return c - '0';
                }
            }
            return 0;
        }

        private static void ApplyShopPriceVisuals(ShopPriceCache cache, string key, int variant, int param)
        {
            if (cache == null) return;
            for (int i = 0; i < cache.PriceSlots.Count; i++)
            {
                var slot = cache.PriceSlots[i];
                var tmp = slot.Tmp;
                if (tmp == null || !tmp.gameObject.activeInHierarchy) continue;

                string cur = tmp.text ?? "";
                // Do not fight ArchAriesLoyaltyCard's "FREE" override
                if (!slot.Overridden && cur.IndexOf("FREE", StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;

                if (key == "COMMISSARY" && variant == 1 && slot.SlotIndex != param)
                {
                    if (slot.Overridden) RestoreSinglePriceSlot(slot);
                    continue;
                }

                if (slot.Overridden && string.Equals(cur, slot.LastAppliedText, StringComparison.Ordinal))
                    continue;

                int basePrice;
                if (slot.Overridden)
                {
                    if (!TryParsePlainPositiveInt(slot.OriginalText, out basePrice)) continue;
                }
                else
                {
                    if (!TryParsePlainPositiveInt(cur, out basePrice)) continue;
                    slot.OriginalText = cur;
                }

                int newPrice = basePrice;
                bool isHeistFree = false;
                if (key == "COMMISSARY" && variant == 1)
                    newPrice = Math.Max(1, basePrice / 2);
                else if (key == "SHOWROOM" && variant == 1)
                    newPrice = Math.Max(1, (int)Math.Round(basePrice * 0.80));
                else if (key == "SHOWROOM" && variant == 3)
                {
                    newPrice = 0;
                    isHeistFree = true;
                }
                else if (key == "ARMORY" && variant == 2)
                    newPrice = Math.Max(1, basePrice - param);
                else if (key == "GIFTSHOP" && variant == 3)
                    newPrice = Math.Max(1, (int)Math.Round(basePrice * (100 - param) / 100.0));

                if (!isHeistFree && newPrice == basePrice)
                {
                    if (slot.Overridden) RestoreSinglePriceSlot(slot);
                    continue;
                }

                if (!slot.SavedWrap)
                {
                    slot.OriginalWrap = tmp.enableWordWrapping;
                    slot.OriginalOverflow = tmp.overflowMode;
                    slot.SavedWrap = true;
                }

                string formatted = isHeistFree
                    ? $"<size=64%><color=#D64545>HEIST</color></size>"
                    : $"<color=#F7DC76>{newPrice}</color>";

                tmp.enableWordWrapping = false;
                tmp.overflowMode = TextOverflowModes.Overflow;
                tmp.text = formatted;
                slot.LastAppliedText = formatted;
                slot.Overridden = true;
                cache.HasAnyOverridden = true;
            }
        }

        private static void RestoreSinglePriceSlot(DiscountPriceSlot slot)
        {
            if (slot == null || !slot.Overridden) return;
            var tmp = slot.Tmp;
            if (tmp != null)
            {
                if (string.Equals(tmp.text, slot.LastAppliedText, StringComparison.Ordinal))
                    tmp.text = slot.OriginalText ?? "";
                if (slot.SavedWrap)
                {
                    tmp.enableWordWrapping = slot.OriginalWrap;
                    tmp.overflowMode = slot.OriginalOverflow;
                }
            }
            slot.Overridden = false;
            slot.LastAppliedText = null;
        }

        private static void RestoreShopPriceOverrides(ShopPriceCache cache)
        {
            if (cache == null || !cache.HasAnyOverridden) return;
            for (int i = 0; i < cache.PriceSlots.Count; i++)
                RestoreSinglePriceSlot(cache.PriceSlots[i]);
            cache.HasAnyOverridden = false;
        }

        private void RestoreAllShopPriceOverrides()
        {
            foreach (var kv in _priceCaches)
                RestoreShopPriceOverrides(kv.Value);
        }

        private static bool TryParsePlainPositiveInt(string raw, out int value)
        {
            value = 0;
            if (string.IsNullOrEmpty(raw)) return false;
            int digits = 0;
            bool inTag = false;
            for (int i = 0; i < raw.Length; i++)
            {
                char ch = raw[i];
                if (ch == '<') { inTag = true; continue; }
                if (ch == '>') { inTag = false; continue; }
                if (inTag || char.IsWhiteSpace(ch)) continue;
                if (ch < '0' || ch > '9') return false;
                value = value * 10 + (ch - '0');
                digits++;
                if (digits > 4) return false;
            }
            return digits > 0 && value > 0;
        }

    }
}
