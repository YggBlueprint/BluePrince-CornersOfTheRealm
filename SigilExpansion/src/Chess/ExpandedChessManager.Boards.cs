using System;
using System.Collections.Generic;
using BluePrinceExpansion.World;
using BluePrinceFramework.Rooms;
using BluePrinceRooms;
using HarmonyLib;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppTMPro;
using UnityEngine;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.Chess
{
    public sealed partial class ExpandedChessManager : IExpansionModule
    {
        private Il2CppStructArray<RaycastHit> _boardHitBuffer;

        // --------------------------------------------------------------------
        // Permanent Unlock Definitions (Entrance Hall Chess Board — Blue & Red)
        // --------------------------------------------------------------------
        private void RegisterPermanentUnlocks()
        {
            // Unified Blueprint (`Tab`) Menu icon: single Chess Board icon left of the 8 Sigils
            // whenever either Blue or Red chess pieces have been unlocked.
            PermanentUnlockManager.Register(new PermanentUnlockDefinition
            {
                Id = EntranceChessBoardUnlockId,
                Eyebrow = "ENTRANCE HALL",
                Title = "Chess Board",
                UnlockedLine1 = "HAS BEEN <b><size=128%>PERMANENTLY</size></b> UNLOCKED",
                UnlockedLine2 = "AND ADDED TO YOUR ESTATE.",
                ArtResourceName = "entrance_chess_blue_art.png",
                IconResourceName = "entrance_chess_board_icon.png",
                UnlockAudioClipName = "Flames of Blue 3",
                DynamicArtResourceName = () =>
                {
                    bool hasBlue = ExpansionSaveState.Current.EntranceHallChessBoardUnlocked;
                    bool hasRed = HasRedChessBoardUnlocked();
                    if (hasBlue && hasRed) return "entrance_chess_both_art.png";
                    return hasRed ? "entrance_chess_red_art.png" : "entrance_chess_blue_art.png";
                },
                DynamicBenefitDescription = () =>
                {
                    bool hasBlue = ExpansionSaveState.Current.EntranceHallChessBoardUnlocked;
                    bool hasRed = HasRedChessBoardUnlocked();
                    if (hasBlue && hasRed)
                        return "Available before your first draft each morning.\nBlue pieces switch Chess Power.\n Red pieces begin Fenn Aries trials.";
                    if (hasRed)
                        return "Available before your first draft each morning.\nSelect a Red piece to accept a trial of Fenn Aries.";
                    return "\nSelect a Blue piece before your first draft to switch your Chess Power.";
                },
                IsUnlockedOverride = () => ExpansionSaveState.Current.EntranceHallChessBoardUnlocked || HasRedChessBoardUnlocked()
            });

            // Blue Chess Permanent Unlock sequence (triggered after solving Precipice Chess with all 6 pieces glowing Blue)
            PermanentUnlockManager.Register(new PermanentUnlockDefinition
            {
                Id = EntranceChessBlueUnlockId,
                Eyebrow = "ENTRANCE HALL",
                Title = "Chess Board",
                UnlockedLine1 = "HAS BEEN <b><size=128%>PERMANENTLY</size></b> UNLOCKED",
                UnlockedLine2 = "AND ADDED TO YOUR ESTATE.",
                BenefitDescription = "A pedestal chess board now stands in the Entrance Hall.\nSwitch your base Chess Power once each morning before drafting.",
                ArtResourceName = "entrance_chess_blue_art.png",
                IconResourceName = "entrance_chess_board_icon.png",
                UnlockAudioClipName = "Flames of Blue 3",
                HideFromBlueprintStrip = true,
                DynamicEyebrow = () => HasRedChessBoardUnlocked() ? "ENTRANCE HALL CHESS BOARD" : "ENTRANCE HALL",
                DynamicTitle = () => HasRedChessBoardUnlocked() ? "Blue Pieces" : "Chess Board",
                DynamicUnlockedLine1 = () => HasRedChessBoardUnlocked()
                    ? "HAVE BEEN <b><size=128%>PERMANENTLY</size></b> UNLOCKED"
                    : "HAS BEEN <b><size=128%>PERMANENTLY</size></b> UNLOCKED",
                DynamicUnlockedLine2 = () => HasRedChessBoardUnlocked()
                    ? "AND ADDED TO YOUR BOARD."
                    : "AND ADDED TO YOUR ESTATE.",
                DynamicBenefitDescription = () => HasRedChessBoardUnlocked()
                    ? "Six Royal Blue pieces now stand upon the Entrance Hall chess board.\nSwitch your base Chess Power once each morning before drafting."
                    : "A pedestal chess board now stands in the Entrance Hall.\nSwitch your base Chess Power once each morning before drafting.",
                DynamicArtResourceName = () => HasRedChessBoardUnlocked()
                    ? "entrance_chess_both_art.png"
                    : "entrance_chess_blue_art.png",
                IsUnlockedOverride = () => ExpansionSaveState.Current.EntranceHallChessBoardUnlocked,
                OnUnlockedPersisted = () =>
                {
                    ExpansionSaveState.Current.EntranceHallChessBoardUnlocked = true;
                    _instance?.TrySpawnEntranceHallChessBoard();
                    ExpansionCore.DebugInfo("[ExpandedChess] Blue Chess completed -> Blue pieces permanently unlocked on the Entrance Hall Chess Board.");
                }
            });

            // Red Chess Permanent Unlock sequence (triggered after solving Precipice Chess with all 6 pieces glowing Red)
            PermanentUnlockManager.Register(new PermanentUnlockDefinition
            {
                Id = EntranceChessRedUnlockId,
                Eyebrow = "ENTRANCE HALL",
                Title = "Chess Board",
                UnlockedLine1 = "HAS BEEN <b><size=128%>PERMANENTLY</size></b> UNLOCKED",
                UnlockedLine2 = "AND ADDED TO YOUR ESTATE.",
                BenefitDescription = "A pedestal chess board now stands in the Entrance Hall.\nSelect a Crimson piece before drafting to accept a trial of Fenn Aries.",
                ArtResourceName = "entrance_chess_red_art.png",
                IconResourceName = "entrance_chess_board_icon.png",
                UnlockAudioClipName = "Flames of Blue 3",
                HideFromBlueprintStrip = true,
                DynamicEyebrow = () => ExpansionSaveState.Current.EntranceHallChessBoardUnlocked ? "ENTRANCE HALL CHESS BOARD" : "ENTRANCE HALL",
                DynamicTitle = () => ExpansionSaveState.Current.EntranceHallChessBoardUnlocked ? "Red Pieces" : "Chess Board",
                DynamicUnlockedLine1 = () => ExpansionSaveState.Current.EntranceHallChessBoardUnlocked
                    ? "HAVE BEEN <b><size=128%>PERMANENTLY</size></b> UNLOCKED"
                    : "HAS BEEN <b><size=128%>PERMANENTLY</size></b> UNLOCKED",
                DynamicUnlockedLine2 = () => ExpansionSaveState.Current.EntranceHallChessBoardUnlocked
                    ? "AND ADDED TO YOUR BOARD."
                    : "AND ADDED TO YOUR ESTATE.",
                DynamicBenefitDescription = () => ExpansionSaveState.Current.EntranceHallChessBoardUnlocked
                    ? "Six Crimson pieces now stand upon the Entrance Hall chess board.\nSelect a piece before drafting to accept a trial of Fenn Aries."
                    : "A pedestal chess board now stands in the Entrance Hall.\nSelect a Crimson piece before drafting to accept a trial of Fenn Aries.",
                DynamicArtResourceName = () => ExpansionSaveState.Current.EntranceHallChessBoardUnlocked
                    ? "entrance_chess_both_art.png"
                    : "entrance_chess_red_art.png",
                IsUnlockedOverride = () => ExpansionSaveState.Current.RedChessBoardUnlocked,
                OnUnlockedPersisted = () =>
                {
                    ExpansionSaveState.Current.RedChessBoardUnlocked = true;
                    _instance?.TrySpawnEntranceHallChessBoard();
                    ExpansionCore.DebugInfo("[ExpandedChess] Red Chess completed -> Red pieces permanently unlocked on the Entrance Hall Chess Board.");
                }
            });
        }

        // --------------------------------------------------------------------
        // Part 1: Entrance Hall Pedestal Chess Board (Blue + Red Chess Rewards)
        // --------------------------------------------------------------------
        private void TrySpawnEntranceHallChessBoard()
        {
            if (_entranceChessBuilt && _entranceChessGo != null)
            {
                RefreshEntranceBoardPieces();
                return;
            }

            var eh = ExpansionSceneCache.GetEntranceHall();
            if (eh == null) return;

            Transform ehRoot = eh.transform;
            var master = TravelMementoDisplay.FindNativeMaterial(ehRoot, "Bequest__MasterMaterial");
            var outline = TravelMementoDisplay.FindNativeMaterial(ehRoot, "Outline");
            if (master == null) return;

            _cachedBoardMasterMat = master;
            _cachedBoardOutlineMat = outline;

            Transform parent = ehRoot.Find("_CULLABLE") ?? ehRoot;
            Vector3 worldPos = new Vector3(
                ehRoot.position.x + EntranceChessLocalOffset.x,
                ehRoot.position.y,
                ehRoot.position.z + EntranceChessLocalOffset.z);

            // Snap cleanly onto the Entrance Hall floor via downward raycast
            if (Physics.Raycast(worldPos + Vector3.up * 1.2f, Vector3.down, out var hit, 2.4f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                worldPos.y = hit.point.y;

            // Face diagonally toward the center of Entrance Hall (35, 0, 15)
            Vector3 toCenter = new Vector3(ehRoot.position.x - worldPos.x, 0f, ehRoot.position.z - worldPos.z);
            Quaternion rot = toCenter.sqrMagnitude > 0.001f
                ? Quaternion.LookRotation(toCenter.normalized, Vector3.up)
                : Quaternion.identity;

            var go = TravelMementoDisplay.SpawnSculptedProp(
                EntranceChessPropName,
                EntranceChessResource,
                parent,
                worldPos,
                rot,
                master,
                outline,
                outlineThickness: 0.0032f,
                colliderSize: new Vector3(0.74f, 0.840f, 0.74f),
                colliderCenter: new Vector3(0f, 0.420f, 0f),
                skipFacesAboveY: 0.8485f,
                skipMaterial: "blueprint_blue");

            if (go == null) return;

            // Keep pedestal collider non-trigger up to just below rim height (0.840m) so individual pieces above it are cleanly raycasted!
            var col = go.GetComponent<BoxCollider>();
            if (col != null) col.isTrigger = false;

            _entranceChessGo = go;
            _entranceChessWorldPos = worldPos + new Vector3(0f, 0.85f, 0f);
            _entranceChessBuilt = true;

            RefreshEntranceBoardPieces();
            ExpansionCore.DebugInfo($"[ExpandedChess] Spawned Entrance Hall Chess Board at {worldPos} (Blue={ExpansionSaveState.Current.EntranceHallChessBoardUnlocked}, Red={HasRedChessBoardUnlocked()}, piecesOk={_entrancePiecesPopulated}).");
        }

        private void RefreshEntranceBoardPieces()
        {
            if (_entranceChessGo == null) return;

            if (_entrancePiecesRoot != null)
            {
                Object.Destroy(_entrancePiecesRoot);
                _entrancePiecesRoot = null;
            }
            _entranceBluePieceTransforms.Clear();
            _entranceRedPieceTransforms.Clear();
            _animPieceTf = null;
            _entrancePiecesPopulated = false;

            EnsureVanillaPieceTemplatesCached();
            if (_vanillaPieceTemplates.Count == 0)
            {
                ExpansionCore.Log.Warning("[ExpandedChess] Could not resolve vanilla chess piece meshes yet; will retry.");
                return;
            }

            var master = _cachedBoardMasterMat;
            var outline = _cachedBoardOutlineMat;
            if (master == null)
            {
                var eh = ExpansionSceneCache.GetEntranceHall();
                if (eh != null)
                {
                    master = TravelMementoDisplay.FindNativeMaterial(eh.transform, "Bequest__MasterMaterial");
                    outline = TravelMementoDisplay.FindNativeMaterial(eh.transform, "Outline");
                    _cachedBoardMasterMat = master;
                    _cachedBoardOutlineMat = outline;
                }
            }

            EnsureEntrancePieceMaterial(ref _entranceBluePieceMat, "CotR_EntranceChess_Blue", master, RoyalBlueTint, ref _entranceBlueTex);
            EnsureEntrancePieceMaterial(ref _entranceRedPieceMat, "CotR_EntranceChess_Red", master, CrimsonRedTint, ref _entranceRedTex);
            EnsureEntrancePieceMaterial(ref _entranceBoundStoneMat, "CotR_EntranceChess_BoundStone", master, BoundStoneTint, ref _entranceBoundStoneTex);

            int lightLayer = LayerMask.NameToLayer("Light Layer 1");
            int noLightLayer = LayerMask.NameToLayer("NO LIGHT");

            _entrancePiecesRoot = new GameObject("VanillaChessPieces");
            _entrancePiecesRoot.transform.SetParent(_entranceChessGo.transform, false);

            const float sq = 0.060f;
            const float boardTopY = 0.848f;
            const float rimTopY = 0.843f;
            const float pieceScale = 0.72f;

            bool showBlue = ExpansionSaveState.Current.EntranceHallChessBoardUnlocked;
            bool showRed = HasRedChessBoardUnlocked();
            bool kingUnlocked = IsCastleSolved();
            _entranceKingWasUnlocked = kingUnlocked;

            // 1. Royal Blue pieces (unlocked by solving all-Blue Chess) on the front rank (+Z facing center of Entrance Hall).
            //    The King remains weathered Precipice stone until the player has castled underground and opened the door behind the Bishop.
            if (showBlue)
            {
                SpawnBlueEntrancePiece(BasePowerRook, "rook", new Vector3(-2.5f * sq, boardTopY, 2.5f * sq), pieceScale, _entranceBluePieceMat, outline, lightLayer, noLightLayer);
                SpawnBlueEntrancePiece(BasePowerKnight, "knight", new Vector3(-1.5f * sq, boardTopY, 2.5f * sq), pieceScale, _entranceBluePieceMat, outline, lightLayer, noLightLayer);
                SpawnBlueEntrancePiece(BasePowerBishop, "bishop", new Vector3(-0.5f * sq, boardTopY, 2.5f * sq), pieceScale, _entranceBluePieceMat, outline, lightLayer, noLightLayer);
                SpawnBlueEntrancePiece(BasePowerQueen, "queen", new Vector3(0.5f * sq, boardTopY, 2.5f * sq), pieceScale, _entranceBluePieceMat, outline, lightLayer, noLightLayer);
                SpawnBlueEntrancePiece(BasePowerKing, "king", new Vector3(1.5f * sq, boardTopY, 2.5f * sq), pieceScale, kingUnlocked ? _entranceBluePieceMat : _entranceBoundStoneMat, outline, lightLayer, noLightLayer);
                SpawnBlueEntrancePiece(BasePowerPawn, "pawn", new Vector3(2.5f * sq, boardTopY, 1.5f * sq), pieceScale, _entranceBluePieceMat, outline, lightLayer, noLightLayer);
            }

            // 2. Crimson Red pieces (unlocked by solving all-Red Chess):
            //    - Unbeaten: standing upright on the opposite (-Z) rank facing Blue across the board
            //    - Defeated: moved off-board onto the outer mahogany tabletop margin and tipped over (fallen on their side),
            //      while remaining fully clickable so the player can re-run any defeated challenge!
            if (showRed)
            {
                SpawnRedEntrancePiece(TrialRedRook, "rook", new Vector3(2.5f * sq, boardTopY, -2.5f * sq), new Vector3(-0.300f, rimTopY + 0.017f, -0.095f), Quaternion.Euler(86f, -10f, 0f), pieceScale, outline, lightLayer, noLightLayer);
                SpawnRedEntrancePiece(TrialRedKnight, "knight", new Vector3(1.5f * sq, boardTopY, -2.5f * sq), new Vector3(-0.300f, rimTopY + 0.020f, 0.065f), Quaternion.Euler(85f, 8f, 0f), pieceScale, outline, lightLayer, noLightLayer);
                SpawnRedEntrancePiece(TrialRedBishop, "bishop", new Vector3(0.5f * sq, boardTopY, -2.5f * sq), new Vector3(0.300f, rimTopY + 0.016f, -0.230f), Quaternion.Euler(86f, 172f, 0f), pieceScale, outline, lightLayer, noLightLayer);
                SpawnRedEntrancePiece(TrialRedQueen, "queen", new Vector3(-0.5f * sq, boardTopY, -2.5f * sq), new Vector3(0.300f, rimTopY + 0.019f, -0.045f), Quaternion.Euler(86f, -172f, 0f), pieceScale, outline, lightLayer, noLightLayer);
                SpawnRedEntrancePiece(TrialRedKing, "king", new Vector3(-1.5f * sq, boardTopY, -2.5f * sq), new Vector3(0.300f, rimTopY + 0.020f, 0.145f), Quaternion.Euler(85f, 174f, 0f), pieceScale, outline, lightLayer, noLightLayer);
                SpawnRedEntrancePiece(TrialRedPawn, "pawn", new Vector3(-2.5f * sq, boardTopY, -1.5f * sq), new Vector3(-0.300f, rimTopY + 0.018f, -0.255f), Quaternion.Euler(84f, 12f, 0f), pieceScale, outline, lightLayer, noLightLayer);
            }

            _entrancePiecesPopulated = true;
            ExpansionCore.DebugInfo($"[ExpandedChess] Populated Entrance Hall Chess Board pieces (templates={_vanillaPieceTemplates.Count}/6, Blue={showBlue}, Red={showRed}, DefeatedRed={ExpansionSaveState.Current.ShatteredRedChessPieces.Count}/6).");
        }

        private void SpawnBlueEntrancePiece(
            int powerId,
            string kind,
            Vector3 standingLocalPos,
            float pieceScale,
            Material pieceMat,
            Material outline,
            int lightLayer,
            int noLightLayer)
        {
            bool isAdvanced = _advancedEntranceBluePowerId == powerId;
            Vector3 pos = isAdvanced ? GetBlueEntranceAdvancedLocalPos(powerId) : standingLocalPos;
            Quaternion rot = Quaternion.Euler(0f, -90f, 0f);

            var spawned = SpawnVanillaBoardPiece(
                _entrancePiecesRoot.transform,
                kind,
                $"CotR_EH_Blue_{powerId}",
                pos,
                rot,
                pieceScale,
                pieceMat,
                outline,
                lightLayer,
                noLightLayer,
                fallen: false);

            if (spawned != null)
                _entranceBluePieceTransforms[powerId] = spawned.transform;
        }

        private static Vector3 GetBlueEntranceAdvancedLocalPos(int powerId)
        {
            const float sq = 0.060f;
            const float boardTopY = 0.848f;
            return powerId switch
            {
                BasePowerRook => new Vector3(-2.5f * sq, boardTopY, 1.5f * sq),
                BasePowerKnight => new Vector3(-1.5f * sq, boardTopY, 1.5f * sq),
                BasePowerBishop => new Vector3(-0.5f * sq, boardTopY, 1.5f * sq),
                BasePowerQueen => new Vector3(0.5f * sq, boardTopY, 1.5f * sq),
                BasePowerKing => new Vector3(1.5f * sq, boardTopY, 1.5f * sq),
                BasePowerPawn => new Vector3(2.5f * sq, boardTopY, 0.5f * sq),
                _ => new Vector3(0.0f, boardTopY, 1.5f * sq)
            };
        }

        private void StartAdvanceEntranceBluePiece(int powerId)
        {
            if (!_entranceBluePieceTransforms.TryGetValue(powerId, out var tf) || tf == null)
                return;

            FinishCurrentPieceAdvanceAnimation();
            _animPieceTf = tf;
            _animStartPos = tf.localPosition;
            _animEndPos = GetBlueEntranceAdvancedLocalPos(powerId);
            _animStartRot = tf.localRotation;
            _animEndRot = Quaternion.Euler(0f, -90f, 0f);
            _animElapsed = 0f;
        }

        private void FinishCurrentPieceAdvanceAnimation()
        {
            if (_animPieceTf == null) return;
            _animPieceTf.localPosition = _animEndPos;
            _animPieceTf.localRotation = _animEndRot;
            _animPieceTf = null;
        }

        private void SpawnRedEntrancePiece(
            string trialId,
            string kind,
            Vector3 standingLocalPos,
            Vector3 fallenLocalPos,
            Quaternion fallenLocalRot,
            float pieceScale,
            Material outline,
            int lightLayer,
            int noLightLayer)
        {
            bool defeated = IsRedPieceShattered(trialId);
            bool isAdvanced = string.Equals(_advancedEntranceRedTrialId, trialId, StringComparison.OrdinalIgnoreCase);

            Vector3 pos;
            Quaternion rot;
            bool isFallenVisual;
            if (isAdvanced)
            {
                pos = GetRedEntranceAdvancedLocalPos(trialId);
                rot = Quaternion.Euler(0f, 90f, 0f);
                isFallenVisual = false;
            }
            else
            {
                pos = defeated ? fallenLocalPos : standingLocalPos;
                rot = defeated ? fallenLocalRot : Quaternion.Euler(0f, 90f, 0f);
                isFallenVisual = defeated;
            }

            var spawned = SpawnVanillaBoardPiece(
                _entrancePiecesRoot.transform,
                kind,
                "CotR_EH_Red_" + trialId,
                pos,
                rot,
                pieceScale,
                _entranceRedPieceMat,
                outline,
                lightLayer,
                noLightLayer,
                fallen: isFallenVisual);

            if (spawned != null)
                _entranceRedPieceTransforms[trialId] = spawned.transform;
        }

        private static Vector3 GetRedEntranceAdvancedLocalPos(string trialId)
        {
            const float sq = 0.060f;
            const float boardTopY = 0.848f;
            return trialId switch
            {
                TrialRedRook => new Vector3(2.5f * sq, boardTopY, -0.5f * sq),
                TrialRedKnight => new Vector3(1.5f * sq, boardTopY, -0.5f * sq),
                TrialRedBishop => new Vector3(0.5f * sq, boardTopY, -0.5f * sq),
                TrialRedQueen => new Vector3(-0.5f * sq, boardTopY, -0.5f * sq),
                TrialRedKing => new Vector3(-1.5f * sq, boardTopY, -0.5f * sq),
                TrialRedPawn => new Vector3(-2.5f * sq, boardTopY, 0.5f * sq),
                _ => new Vector3(0.0f, boardTopY, -0.5f * sq)
            };
        }

        private void StartAdvanceEntranceRedPiece(string trialId)
        {
            if (string.IsNullOrEmpty(trialId)) return;
            if (!_entranceRedPieceTransforms.TryGetValue(trialId, out var tf) || tf == null)
                return;

            FinishCurrentPieceAdvanceAnimation();
            _animPieceTf = tf;
            _animStartPos = tf.localPosition;
            _animEndPos = GetRedEntranceAdvancedLocalPos(trialId);
            _animStartRot = tf.localRotation;
            _animEndRot = Quaternion.Euler(0f, 90f, 0f);
            _animElapsed = 0f;
        }

        private void TickEntrancePieceAdvanceAnimation(float dt)
        {
            if (_animPieceTf == null) return;
            _animElapsed += Mathf.Min(0.05f, dt);
            float t = Mathf.Clamp01(_animElapsed / PieceAdvanceDuration);
            // Smooth cubic ease-out slide with a tactile upward lift arc
            float ease = 1f - (1f - t) * (1f - t) * (1f - t);
            Vector3 pos = Vector3.Lerp(_animStartPos, _animEndPos, ease);
            pos.y += Mathf.Sin(t * Mathf.PI) * 0.032f;
            _animPieceTf.localPosition = pos;
            _animPieceTf.localRotation = Quaternion.Slerp(_animStartRot, _animEndRot, ease);

            if (t >= 1f)
            {
                _animPieceTf.localPosition = _animEndPos;
                _animPieceTf.localRotation = _animEndRot;
                _animPieceTf = null;
                NativeItemFoundShowcase.PlaySoftClickSound();
            }
        }

        private static string GetPieceKindForRedTrial(string trialId)
        {
            if (string.IsNullOrWhiteSpace(trialId)) return null;
            if (string.Equals(trialId, TrialRedPawn, StringComparison.OrdinalIgnoreCase)) return "pawn";
            if (string.Equals(trialId, TrialRedKnight, StringComparison.OrdinalIgnoreCase)) return "knight";
            if (string.Equals(trialId, TrialRedBishop, StringComparison.OrdinalIgnoreCase)) return "bishop";
            if (string.Equals(trialId, TrialRedRook, StringComparison.OrdinalIgnoreCase)) return "rook";
            if (string.Equals(trialId, TrialRedQueen, StringComparison.OrdinalIgnoreCase)) return "queen";
            if (string.Equals(trialId, TrialRedKing, StringComparison.OrdinalIgnoreCase)) return "king";
            return null;
        }

        /// <summary>
        /// True while any Red Chess challenge is actively underway today (unfailed, uncompleted),
        /// blocking the Belvedere back-door archway into Room 46 with the matching crimson chess sentinel.
        /// </summary>
        public static bool IsRedBackdoorBlockedToday =>
            !string.IsNullOrEmpty(ActiveRedTrialToday) && !RedTrialFailedToday;

        /// <summary>
        /// Vanilla chess piece key ("pawn", "knight", "bishop", "rook", "queen", "king") for the
        /// currently active Red Challenge sentinel, or null when no Red Challenge is blocking Room 46's back door.
        /// </summary>
        public static string ActiveRedBackdoorPieceKind =>
            IsRedBackdoorBlockedToday ? GetPieceKindForRedTrial(ActiveRedTrialToday) : null;

        /// <summary>
        /// Spawns a monumental crimson vanilla chess piece (with its native OUT_* ink hull) centered cleanly
        /// with its base flush at <paramref name="localPos"/>.y, uniformly scaled to fit <paramref name="targetHeightMeters"/>
        /// and <paramref name="maxWidthMeters"/>.
        /// </summary>
        public static GameObject TrySpawnScaledRedChessPiece(
            Transform parent,
            string pieceKind,
            string objectName,
            Vector3 localPos,
            Quaternion localRot,
            float targetHeightMeters,
            float maxWidthMeters,
            Material masterMat,
            Material outlineMat,
            out Vector3 finalFootprintSize)
        {
            finalFootprintSize = Vector3.zero;
            if (parent == null || string.IsNullOrWhiteSpace(pieceKind))
                return null;

            EnsureVanillaPieceTemplatesCached();
            if (!_vanillaPieceTemplates.TryGetValue(pieceKind, out var tpl) || tpl == null || tpl.MainMesh == null)
                return null;

            EnsureEntrancePieceMaterial(ref _entranceRedPieceMat, "CotR_EntranceChess_Red", masterMat, CrimsonRedTint, ref _entranceRedTex);

            Bounds b = tpl.MainMesh.bounds;
            float meshH = Mathf.Max(0.01f, b.size.y);
            float meshMaxXZ = Mathf.Max(0.01f, Mathf.Max(b.size.x, b.size.z));
            float scale = Mathf.Min(targetHeightMeters / meshH, maxWidthMeters / meshMaxXZ);

            int lightLayer = LayerMask.NameToLayer("Light Layer 1");
            int noLightLayer = LayerMask.NameToLayer("NO LIGHT");

            var rootGo = new GameObject(objectName);
            rootGo.transform.SetParent(parent, false);
            rootGo.transform.localPosition = localPos;
            rootGo.transform.localRotation = localRot;
            rootGo.transform.localScale = Vector3.one;

            var meshGo = new GameObject("PieceMesh");
            if (lightLayer >= 0) meshGo.layer = lightLayer;
            meshGo.transform.SetParent(rootGo.transform, false);
            Vector3 pivotOffset = new Vector3(-b.center.x, -b.min.y, -b.center.z);
            meshGo.transform.localPosition = pivotOffset * scale;
            meshGo.transform.localRotation = Quaternion.identity;
            meshGo.transform.localScale = new Vector3(scale, scale, scale);

            meshGo.AddComponent<MeshFilter>().sharedMesh = tpl.MainMesh;
            var mr = meshGo.AddComponent<MeshRenderer>();
            mr.sharedMaterial = _entranceRedPieceMat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            mr.receiveShadows = true;

            if (tpl.OutlineMesh != null && outlineMat != null)
            {
                var outGo = new GameObject("OUT_" + objectName);
                if (noLightLayer >= 0) outGo.layer = noLightLayer;
                outGo.transform.SetParent(meshGo.transform, false);
                outGo.transform.localPosition = tpl.OutlineLocalPos;
                outGo.transform.localRotation = tpl.OutlineLocalRot;
                outGo.transform.localScale = tpl.OutlineLocalScale;
                outGo.AddComponent<MeshFilter>().sharedMesh = tpl.OutlineMesh;
                var omr = outGo.AddComponent<MeshRenderer>();
                omr.sharedMaterial = outlineMat;
                omr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                omr.receiveShadows = false;
            }

            finalFootprintSize = b.size * scale;
            return rootGo;
        }

        private static GameObject SpawnVanillaBoardPiece(
            Transform parent,
            string kind,
            string name,
            Vector3 localPos,
            Quaternion localRot,
            float uniformScale,
            Material pieceMat,
            Material outlineMat,
            int lightLayer,
            int noLightLayer,
            bool fallen)
        {
            if (!_vanillaPieceTemplates.TryGetValue(kind, out var tpl) || tpl == null || tpl.MainMesh == null)
                return null;

            var go = new GameObject(name);
            if (lightLayer >= 0) go.layer = lightLayer;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = localRot;
            go.transform.localScale = new Vector3(uniformScale, uniformScale, uniformScale);

            go.AddComponent<MeshFilter>().sharedMesh = tpl.MainMesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = pieceMat;

            // Dedicated generous clickable trigger collider hugging the piece (works identically whether standing or fallen off-board!)
            var bc = go.AddComponent<BoxCollider>();
            bc.isTrigger = true;
            Bounds b = tpl.MainMesh.bounds;
            Vector3 sz = b.size;
            bc.center = b.center;
            bc.size = new Vector3(
                Mathf.Max(sz.x, 0.072f) * (fallen ? 1.40f : 1.30f),
                Mathf.Max(sz.y, 0.105f) * 1.15f,
                Mathf.Max(sz.z, 0.072f) * (fallen ? 1.40f : 1.30f));

            if (tpl.OutlineMesh != null && outlineMat != null)
            {
                var outGo = new GameObject("OUT_" + name);
                if (noLightLayer >= 0) outGo.layer = noLightLayer;
                outGo.transform.SetParent(go.transform, false);
                outGo.transform.localPosition = tpl.OutlineLocalPos;
                outGo.transform.localRotation = tpl.OutlineLocalRot;
                outGo.transform.localScale = tpl.OutlineLocalScale;
                outGo.AddComponent<MeshFilter>().sharedMesh = tpl.OutlineMesh;
                outGo.AddComponent<MeshRenderer>().sharedMaterial = outlineMat;
            }
            return go;
        }

        private static void EnsureVanillaPieceTemplatesCached()
        {
            if (_vanillaPieceTemplates.Count >= 6) return;

            // 1. Primary O(depth) source: /UI OVERLAY CAM (via active Find OR NativeBlueprintUi.UiCamera)
            Transform uiRoot = NativeBlueprintUi.UiCamera != null ? NativeBlueprintUi.UiCamera.transform : null;
            if (uiRoot == null)
            {
                var uiCam = GameObject.Find("/UI OVERLAY CAM");
                if (uiCam != null) uiRoot = uiCam.transform;
            }
            var candleRoom = ExpansionSceneCache.GetCandleRoom();
            Transform bigPiecesRoot = candleRoom != null
                ? candleRoom.transform.Find("_CULLABLE - candle room/_STATIC/cullabe - PRECiPICE/Chess Room/Big Pieces")
                : null;

            TryCacheVanillaPiece("pawn", uiRoot, "CHESS PIECES/PAWN/Big Pawn", "PAWN MENU/PAWN/Big Pawn", bigPiecesRoot, "Big Pawn");
            TryCacheVanillaPiece("rook", uiRoot, "CHESS PIECES/ROOK/Big Rook", "PAWN MENU/ROOK/Big Rook", bigPiecesRoot, "Big Rook");
            TryCacheVanillaPiece("knight", uiRoot, "CHESS PIECES/KNIGHT/Big Knight", "PAWN MENU/KNIGHT/Big Knight", bigPiecesRoot, "Big Knight");
            TryCacheVanillaPiece("bishop", uiRoot, "CHESS PIECES/BISHOP/Big Bishop (1)", "PAWN MENU/BISHOP/Big Bishop (1)", bigPiecesRoot, "Big Bishop");
            TryCacheVanillaPiece("queen", uiRoot, "CHESS PIECES/QUEEN/Big Queen", "PAWN MENU/QUEEN/Big Queen", bigPiecesRoot, "Big Queen");
            TryCacheVanillaPiece("king", uiRoot, "CHESS PIECES/KING/Big King", "MENU/Blue Print /TEXT/INVENTORY INSPECT/Inventory Descriptions/CHESS KING/King/Big King", bigPiecesRoot, "Big King");

            // 2. Guaranteed one-shot process-cached fallback (matches exact sharedassets2.assets mesh names
            //    so pieces ALWAYS resolve even if /UI OVERLAY CAM was temporarily inactive on Day-0 fade-in!)
            if (_vanillaPieceTemplates.Count < 6)
            {
                var allMeshes = Resources.FindObjectsOfTypeAll<Mesh>();
                var byName = new Dictionary<string, Mesh>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < allMeshes.Length; i++)
                {
                    var m = allMeshes[i];
                    if (m != null && !string.IsNullOrEmpty(m.name) && !byName.ContainsKey(m.name))
                        byName[m.name] = m;
                }

                TryFillFromMeshDict("pawn", byName, "Pawn Blue", "OUT_Pawn", "OUT_Pawn Blue", Vector3.zero);
                TryFillFromMeshDict("rook", byName, "Rook Blue", "OUT_Rook", "OUT_Rook Blue", Vector3.zero);
                TryFillFromMeshDict("knight", byName, "Knight Blue", "OUT_Knight", "OUT_Knight Blue", Vector3.zero);
                TryFillFromMeshDict("bishop", byName, "Bishop Blue", "OUT_Bishop", "OUT_Bishop Blue", Vector3.zero);
                TryFillFromMeshDict("queen", byName, "Queen Chess Piece", "OUT_Queen", "OUT_Queen Chess Piece", new Vector3(0f, -0.0126f, 0f));
                TryFillFromMeshDict("king", byName, "King Chess Piece", "OUT_King", "OUT_King Chess Piece", Vector3.zero);
            }
        }

        private static void TryFillFromMeshDict(string key, Dictionary<string, Mesh> byName, string mainName, string outName1, string outName2, Vector3 outlineLocalPos)
        {
            if (_vanillaPieceTemplates.ContainsKey(key)) return;
            if (!byName.TryGetValue(mainName, out var mainMesh) || mainMesh == null) return;

            byName.TryGetValue(outName1, out var outMesh);
            if (outMesh == null) byName.TryGetValue(outName2, out outMesh);

            _vanillaPieceTemplates[key] = new VanillaPieceTemplate
            {
                MainMesh = mainMesh,
                OutlineMesh = outMesh,
                OutlineLocalPos = outlineLocalPos,
                OutlineLocalRot = Quaternion.identity,
                OutlineLocalScale = Vector3.one
            };
        }

        private static void TryCacheVanillaPiece(
            string key,
            Transform uiRoot,
            string uiRelPath,
            string uiAltRelPath,
            Transform bigPiecesRoot,
            string bigPieceChildName)
        {
            if (_vanillaPieceTemplates.ContainsKey(key)) return;

            Transform srcTf = null;
            if (uiRoot != null)
            {
                srcTf = uiRoot.Find(uiRelPath);
                if (srcTf == null && !string.IsNullOrEmpty(uiAltRelPath))
                    srcTf = uiRoot.Find(uiAltRelPath);
            }

            Mesh mainMesh = srcTf != null ? srcTf.GetComponent<MeshFilter>()?.sharedMesh : null;
            if (mainMesh == null && bigPiecesRoot != null)
            {
                var bp = bigPiecesRoot.Find(bigPieceChildName);
                if (bp != null)
                {
                    srcTf = bp;
                    mainMesh = srcTf.GetComponent<MeshFilter>()?.sharedMesh;
                }
            }
            if (mainMesh == null || srcTf == null) return;

            var tpl = new VanillaPieceTemplate
            {
                MainMesh = mainMesh,
                OutlineLocalPos = Vector3.zero,
                OutlineLocalRot = Quaternion.identity,
                OutlineLocalScale = Vector3.one
            };

            // Locate the native OUT_* child hull (preserving exact local offset, e.g. OUT_Queen Y = -0.0126)
            for (int i = 0; i < srcTf.childCount; i++)
            {
                var ch = srcTf.GetChild(i);
                if (ch == null) continue;
                string cn = ch.name ?? "";
                if (!cn.StartsWith("OUT", StringComparison.OrdinalIgnoreCase)) continue;
                var omf = ch.GetComponent<MeshFilter>();
                if (omf != null && omf.sharedMesh != null)
                {
                    tpl.OutlineMesh = omf.sharedMesh;
                    tpl.OutlineLocalPos = ch.localPosition;
                    tpl.OutlineLocalRot = ch.localRotation;
                    tpl.OutlineLocalScale = ch.localScale;
                    break;
                }
            }

            _vanillaPieceTemplates[key] = tpl;
        }

        private static void EnsureEntrancePieceMaterial(ref Material matSlot, string matName, Material master, Color tint, ref Texture2D solidTexSlot)
        {
            if (matSlot != null) return;
            var tex = GetSolidTex(ref solidTexSlot, tint);
            if (master != null)
            {
                var m = new Material(master)
                {
                    name = matName,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                if (m.HasProperty("_ColorTex")) m.SetTexture("_ColorTex", tex);
                if (m.HasProperty("_OpacityHashes")) m.SetFloat("_OpacityHashes", 0.44f);
                if (m.HasProperty("_OpacityDirt")) m.SetFloat("_OpacityDirt", 0.34f);
                if (m.HasProperty("_SpecularOpacity")) m.SetFloat("_SpecularOpacity", 0.005f);
                matSlot = m;
                return;
            }

            matSlot = new Material(Shader.Find("Standard") ?? Shader.Find("Unlit/Color"))
            {
                name = matName,
                color = tint,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
        }

        private bool IsBoardLockedByRedChallenge() =>
            _redTrialLockedForToday || !string.IsNullOrEmpty(ActiveRedTrialToday);

        private bool HasDraftedAnyNewRoomToday() =>
            _draftedNewRoomToday || SigilManager.SlotsLockedForToday;

        private bool CanSwitchBlueChessPowerToday()
        {
            if (!ExpansionSaveState.Current.EntranceHallChessBoardUnlocked) return false;
            if (IsBoardLockedByRedChallenge()) return false;
            if (_bluePowerSwitchedToday) return false;
            if (HasDraftedAnyNewRoomToday()) return false;
            if (IsLockedByPickedKingColor()) return false;
            return true;
        }

        private void TickEntranceChessBoardInteraction()
        {
            if (_cachedMainCam == null) _cachedMainCam = ExpansionSceneCache.GetFirstPersonCamera();
            if (_cachedMainCam == null || !_cachedMainCam.isActiveAndEnabled) return;

            Vector3 camPos = _cachedMainCam.transform.position;
            if ((camPos - _entranceChessWorldPos).sqrMagnitude > 16.0f) // 4.0m O(1) gate
            {
                NativeBlueprintUi.SetWorldHoverCursor(EntranceHoverKey, false);
                return;
            }

            bool boardLockedByRed = IsBoardLockedByRedChallenge();
            bool blueAvailable = CanSwitchBlueChessPowerToday();
            bool redChallengeAvailable = !boardLockedByRed && HasRedChessBoardUnlocked() && !HasDraftedAnyNewRoomToday();
            bool hasDefeatedRedToInspect = HasRedChessBoardUnlocked() && ExpansionSaveState.Current.ShatteredRedChessPieces.Count > 0;
            if (!blueAvailable && !redChallengeAvailable && !hasDefeatedRedToInspect)
            {
                NativeBlueprintUi.SetWorldHoverCursor(EntranceHoverKey, false);
                return;
            }

            // RaycastNonAlloc so individual 3D pieces always win over the pedestal/table collider,
            // and non-board solid geometry cleanly blocks click-through.
            string hitRedTrialId = null;
            int hitBluePowerId = 0;
            Collider hitPieceCol = null;
            float bestDist = float.MaxValue;
            float closestSolidDist = float.MaxValue;

            if (_boardHitBuffer == null)
                _boardHitBuffer = new Il2CppStructArray<RaycastHit>(32);

            var ray = _cachedMainCam.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
            int hitCount = Physics.RaycastNonAlloc(ray, _boardHitBuffer, 4.2f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Collide);
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass == 1)
                {
                    if (!string.IsNullOrEmpty(hitRedTrialId) || hitBluePowerId > 0 || !BluePrinceFramework.Interaction.ExpansionInputService.IsControllerActive())
                        break;
                    hitCount = Physics.SphereCastNonAlloc(ray, 0.22f, _boardHitBuffer, 4.2f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Collide);
                    closestSolidDist = float.MaxValue;
                }

                for (int i = 0; i < hitCount; i++)
                {
                    var h = _boardHitBuffer[i];
                    var col = h.collider;
                    var tr = h.transform;
                    if (col == null || tr == null) continue;

                    bool belongsToBoard = false;
                    for (Transform p = tr; p != null; p = p.parent)
                    {
                        if (p.gameObject == _entranceChessGo)
                        {
                            belongsToBoard = true;
                            break;
                        }
                    }
                    if (!belongsToBoard)
                    {
                        if (!col.isTrigger && h.distance < closestSolidDist)
                            closestSolidDist = h.distance;
                        continue;
                    }

                    if (h.distance >= bestDist) continue;

                    string nm = tr.name ?? "";
                    if (nm.StartsWith("CotR_EH_Red_", StringComparison.Ordinal))
                    {
                        string candidateId = nm.Substring("CotR_EH_Red_".Length);
                        if (redChallengeAvailable || (hasDefeatedRedToInspect && IsRedPieceShattered(candidateId)))
                        {
                            bestDist = h.distance;
                            hitRedTrialId = candidateId;
                            hitBluePowerId = 0;
                            hitPieceCol = col;
                        }
                    }
                    else if (blueAvailable && nm.StartsWith("CotR_EH_Blue_", StringComparison.Ordinal) &&
                             int.TryParse(nm.Substring("CotR_EH_Blue_".Length), out int pid))
                    {
                        bestDist = h.distance;
                        hitBluePowerId = pid;
                        hitRedTrialId = null;
                        hitPieceCol = col;
                    }
                }
            }

            if (bestDist > closestSolidDist + 0.14f)
            {
                hitRedTrialId = null;
                hitBluePowerId = 0;
                hitPieceCol = null;
            }

            bool hovering = !string.IsNullOrEmpty(hitRedTrialId) || hitBluePowerId > 0;
            NativeBlueprintUi.SetWorldHoverCursor(EntranceHoverKey, hovering);
            if (hovering && hitPieceCol != null)
                BluePrinceFramework.Interaction.WorldHoverMagnet.SetActiveTarget(EntranceHoverKey, hitPieceCol);
            else
                BluePrinceFramework.Interaction.WorldHoverMagnet.ClearTarget(EntranceHoverKey);

            if (hovering && (Input.GetMouseButtonDown(0) || BluePrinceFramework.Interaction.ExpansionInputService.IsWorldInteractDown()))
            {
                NativeBlueprintUi.SetWorldHoverCursor(EntranceHoverKey, false);
                BluePrinceFramework.Interaction.WorldHoverMagnet.ClearTarget(EntranceHoverKey);
                if (!string.IsNullOrEmpty(hitRedTrialId))
                    OpenRedTrialInspectConfirm(hitRedTrialId);
                else if (hitBluePowerId > 0)
                    OpenBaseChessPowerConfirm(hitBluePowerId);
            }
        }

        private void OpenBaseChessPowerConfirm(int powerId)
        {
            ScanNewlyDraftedRooms(force: true);
            SigilManager.CheckDraftLock();
            if (!CanSwitchBlueChessPowerToday()) return;

            string piece = BasePowerPieceName(powerId);
            if (powerId == BasePowerKing && !IsCastleSolved())
            {
                NativeChessPopup.ShowBoundBasePower(piece, "Bound to the Precipice.");
                return;
            }

            if (powerId == GetCurrentBaseChessPower())
            {
                NativeChessPopup.ShowBoundBasePower(piece, "Currently active.");
                return;
            }

            NativeChessPopup.ShowBasePower(piece, () => ApplyBaseChessPower(powerId));
        }

        /// <summary>
        /// True once the player has castled in the Precipice Chess Chamber and opened the door behind the Bishop
        /// (vanilla `/Global Persitent Manager` `Castle` FsmInt >= 110).
        /// </summary>
        public static bool IsCastleSolved()
        {
            var pfsm = ExpansionSceneCache.GetPersistentFsm();
            if (pfsm == null) return false;
            IntPtr ptr = pfsm.Pointer;
            if (ptr != _cachedCastleFsmPtr)
            {
                _cachedCastleFsmPtr = ptr;
                _cachedCastleFsmInt = pfsm.FsmVariables?.FindFsmInt("Castle");
            }
            return _cachedCastleFsmInt != null && _cachedCastleFsmInt.Value >= VanillaCastleSolvedValue;
        }

        private static int GetCurrentBaseChessPower()
        {
            var pfsm = ExpansionSceneCache.GetPersistentFsm();
            if (pfsm == null) return BasePowerNone;
            IntPtr ptr = pfsm.Pointer;
            if (ptr != _cachedChessPowerFsmPtr)
            {
                _cachedChessPowerFsmPtr = ptr;
                _cachedChessPowerFsmInt = pfsm.FsmVariables?.FindFsmInt("Chess Power");
            }
            return _cachedChessPowerFsmInt != null ? _cachedChessPowerFsmInt.Value : BasePowerNone;
        }

        /// <summary>
        /// Reads vanilla `/Global Manager` FSM `King Color` FsmString (cached per day with 2s negative-cache backoff).
        /// Non-empty once the player has picked a room color for Banner of the King today
        /// (`BLUEPRINTS`, `BLACKPRINTS`, `BEDROOMS`, `HALLWAYS`, `RED ROOMS`, `SHOP ROOMS`, `GREEN ROOMS`).
        /// </summary>
        private static string GetPickedKingColor()
        {
            var gm = GridManager.Instance;
            IntPtr gridPtr = gm != null ? gm.Pointer : IntPtr.Zero;
            if (gridPtr != _cachedGlobalMgrFsmPtr)
            {
                _cachedGlobalMgrFsmPtr = gridPtr;
                _cachedKingColorFsmString = null;
                _kingColorRetryAt = 0f;
            }

            if (_cachedKingColorFsmString == null)
            {
                float now = Time.unscaledTime;
                if (now < _kingColorRetryAt) return "";

                var globalMgr = GameBridge.FindSceneObject("Global Manager") ?? GameObject.Find("/Global Manager");
                if (globalMgr != null)
                {
                    var fsms = globalMgr.GetComponents<PlayMakerFSM>();
                    for (int i = 0; i < fsms.Length; i++)
                    {
                        var v = fsms[i]?.FsmVariables?.FindFsmString("King Color");
                        if (v != null)
                        {
                            _cachedKingColorFsmString = v;
                            break;
                        }
                    }
                }

                if (_cachedKingColorFsmString == null)
                {
                    _kingColorRetryAt = now + 2.0f;
                    return "";
                }
            }

            return _cachedKingColorFsmString.Value ?? "";
        }

        /// <summary>
        /// True when Banner of the King is currently active AND a King color boost has already been picked today.
        /// Switching away from King after picking a color leaves vanilla's `RoomDraftHelper.Enable*` boost active,
        /// so Blue Chess switching must be blocked once a King color has been chosen.
        /// </summary>
        private static bool IsLockedByPickedKingColor()
        {
            if (GetCurrentBaseChessPower() != BasePowerKing)
                return false;

            string kingColor = GetPickedKingColor();
            return !string.IsNullOrWhiteSpace(kingColor)
                && !string.Equals(kingColor, "none", StringComparison.OrdinalIgnoreCase);
        }

        private void ApplyBaseChessPower(int newPower)
        {
            ScanNewlyDraftedRooms(force: true);
            SigilManager.CheckDraftLock();
            if (!CanSwitchBlueChessPowerToday())
            {
                ExpansionCore.Log.Warning(
                    $"[ExpandedChess] Blocked Entrance Hall base Chess Power switch to {newPower} " +
                    $"(switchedToday={_bluePowerSwitchedToday}, drafted={HasDraftedAnyNewRoomToday()}, " +
                    $"kingColorLocked={IsLockedByPickedKingColor()}, redLocked={IsBoardLockedByRedChallenge()}).");
                return;
            }

            if (newPower == BasePowerKing && !IsCastleSolved())
            {
                ExpansionCore.Log.Warning("[ExpandedChess] Blocked Entrance Hall Banner of the King activation — Castle not yet solved.");
                return;
            }

            int prevPower = GetCurrentBaseChessPower();
            if (prevPower == newPower)
                return;

            try
            {
                // 1. Persist on /Global Persitent Manager
                var pfsm = ExpansionSceneCache.GetPersistentFsm();
                if (pfsm != null)
                {
                    var cp = pfsm.FsmVariables.FindFsmInt("Chess Power");
                    if (cp != null) cp.Value = newPower;
                    var pr = pfsm.FsmVariables.FindFsmBool("Pawn Reset");
                    if (pr != null) pr.Value = false;
                }

                // 2. Sync cached copies on /DAY, PLAN PICKER, PLAN MANAGEMENT, DRAFT UI
                SyncChessPowerVarOnObject("/DAY", newPower);
                SyncChessPowerVarOnObject("/__SYSTEM/THE DRAFT/PLAN PICKER", newPower);
                SyncChessPowerVarOnObject("/__SYSTEM/THE DRAFT/PLAN MANAGEMENT", newPower);
                SyncChessPowerVarOnObject("/__SYSTEM/THE DRAFT/anchor/DRAFT UI", newPower);

                // 3. Sync vanilla Blueprint Menu /CHESS/* icons
                var bp = NativeBlueprintUi.BlueprintMenuGo;
                if (bp != null)
                {
                    var chessRoot = bp.transform.Find("CHESS");
                    if (chessRoot != null)
                    {
                        SetChildActive(chessRoot, "PAWN", newPower == BasePowerPawn);
                        SetChildActive(chessRoot, "KNIGHT", newPower == BasePowerKnight);
                        SetChildActive(chessRoot, "BISHOP", newPower == BasePowerBishop);
                        SetChildActive(chessRoot, "ROOK", newPower == BasePowerRook);
                        SetChildActive(chessRoot, "QUEEN", newPower == BasePowerQueen);
                        SetChildActive(chessRoot, "KING", newPower == BasePowerKing);
                    }
                }

                // 4. Synchronize THE ARMORY in PLAN PICKER draft lists when switching to/from Knight (2)
                if (newPower == BasePowerKnight && prevPower != BasePowerKnight)
                    SyncArmoryInDraftPool(addToPool: true);
                else if (newPower != BasePowerKnight && prevPower == BasePowerKnight)
                    SyncArmoryInDraftPool(addToPool: false);

                // 5. Lock Blue Chess for the remainder of today (once per day) and advance the chosen piece
                _bluePowerSwitchedToday = true;
                _advancedEntranceBluePowerId = newPower;
                StartAdvanceEntranceBluePiece(newPower);

                World.ExpansionAudioService.PlayOneShot2D("put_down_stone_I", 0.68f, 1.0f, World.MixerBus.Gameplay);
                ExpansionCore.DebugInfo($"[ExpandedChess] Switched base Chess Power {prevPower} -> {newPower} ({BasePowerTitle(newPower)}); Blue Chess locked for today.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[ExpandedChess] ApplyBaseChessPower({newPower}) error: {ex}");
            }
        }

        private static void SyncChessPowerVarOnObject(string scenePath, int power)
        {
            var go = GameObject.Find(scenePath);
            if (go == null) return;
            var fsms = go.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < fsms.Length; i++)
            {
                var v = fsms[i]?.FsmVariables?.FindFsmInt("Chess Power");
                if (v != null) v.Value = power;
            }
        }

        private static void SetChildActive(Transform parent, string childName, bool active)
        {
            var ch = parent.Find(childName);
            if (ch != null) ch.gameObject.SetActive(active);
        }

        private static void SyncArmoryInDraftPool(bool addToPool)
        {
            if (addToPool)
                DraftPoolService.AddRoomCopies("THE ARMORY", copies: 1, targetLists: ArmoryListsForKnight, allowDuplicates: false);
            else
                DraftPoolService.RemoveRoom("THE ARMORY", targetLists: ArmoryListsForKnight, setPoolRemoval: true);
        }

        // --------------------------------------------------------------------
        // Part 2: Red Chess Trial Inspection & Acceptance (Entrance Hall Board)
        // --------------------------------------------------------------------
        private void OpenRedTrialInspectConfirm(string trialId)
        {
            ScanNewlyDraftedRooms(force: true);

            string piece = FriendlyPieceName(trialId);
            string title = RedTrialPopupTitle(trialId);
            bool defeated = IsRedPieceShattered(trialId);

            // Red King cannot be challenged until all 5 other Red pieces have been shattered.
            if (string.Equals(trialId, TrialRedKing, StringComparison.OrdinalIgnoreCase)
                && !defeated
                && !AreAllFiveMinorRedPiecesShattered())
            {
                int minorCount = CountMinorRedPiecesShattered();
                string boundBody = $"Defeat his court before challenging the Red King.\n({minorCount}/5 defeated)";
                NativeChessPopup.ShowBoundRedChallenge(piece, title, boundBody, "Sealed behind the Red Court.", useCrimsonPiece: true);
                return;
            }

            // Defeated Red pieces remain inspectable at any time (even after drafting starts) to view
            // their unlocked permanent reward; before the first draft, the player may also replay the trial.
            bool canAcceptChallenge = !IsBoardLockedByRedChallenge() && !HasDraftedAnyNewRoomToday();
            if (!canAcceptChallenge)
            {
                if (defeated)
                    ShowRedRewardReadOnlyPopup(trialId);
                return;
            }

            string body;
            string prompt;
            if (defeated)
            {
                body = RedTrialRewardDescription(trialId) + "\n\n" + RedTrialConciseDescription(trialId, armsForTomorrow: false);
                prompt = "Challenge again?";
            }
            else
            {
                // Rewards remain strictly unrevealed until the piece is shattered!
                body = RedTrialConciseDescription(trialId, armsForTomorrow: false);
                prompt = "Do you accept this challenge?";
            }

            NativeChessPopup.ShowRedChallenge(
                piece,
                defeated ? RedTrialRewardPopupTitle(trialId) : title,
                body,
                () => AcceptRedTrial(trialId, armForTomorrow: false),
                promptText: prompt);
        }

        private void ShowRedRewardReadOnlyPopup(string trialId)
        {
            string piece = FriendlyPieceName(trialId);
            string rewardTitle = RedTrialRewardPopupTitle(trialId);
            string rewardBody = RedTrialRewardDescription(trialId);

            NativeChessPopup.ShowBoundRedChallenge(piece, rewardTitle, rewardBody, "Permanently unlocked.", useCrimsonPiece: true);
        }

        private void AcceptRedTrial(string trialId, bool armForTomorrow)
        {
            if (string.Equals(trialId, TrialRedKing, StringComparison.OrdinalIgnoreCase)
                && !IsRedPieceShattered(TrialRedKing)
                && !AreAllFiveMinorRedPiecesShattered())
            {
                ExpansionCore.Log.Warning("[ExpandedChess] Blocked Red King acceptance: not all 5 minor Red pieces defeated.");
                return;
            }

            bool newlyUnlockedBoard = !ExpansionSaveState.Current.RedChessBoardUnlocked;
            if (newlyUnlockedBoard)
                ExpansionSaveState.Current.RedChessBoardUnlocked = true;

            _redTrialLockedForToday = true;
            _advancedEntranceRedTrialId = trialId;

            // Only persist ArmedRedChessTrial when arming for tomorrow; same-day trials apply for today only
            // so the player is never permanently forced into a challenge on future days.
            ExpansionSaveState.Current.ArmedRedChessTrial = armForTomorrow ? trialId : "";
            ExpansionSaveState.Save();

            if (newlyUnlockedBoard)
                TrySpawnEntranceHallChessBoard();
            else
                StartAdvanceEntranceRedPiece(trialId);

            if (armForTomorrow)
            {
                ActiveRedTrialToday = "";
                RedTrialFailedToday = false;
                ExpansionCore.DebugInfo($"[ExpandedChess] Armed '{trialId}' for next dawn; board locked for today.");
            }
            else
            {
                ActivateRedTrialNow(trialId, isDawnStart: false);
                EvaluateActiveRedTrial();
                ExpansionCore.DebugInfo($"[ExpandedChess] Started '{trialId}' for today; piece advanced and all pieces locked.");
            }
        }

#if DEBUG
        private static void RegisterChessDebugInspector()
        {
            DebugTools.DebugInspectorRegistry.RegisterProvider(DebugTools.DebugInspectCategory.Chess, list =>
            {
                string[] allTrials = { TrialRedPawn, TrialRedKnight, TrialRedBishop, TrialRedRook, TrialRedQueen, TrialRedKing };

                // 1. All 6 Red Court Challenge popups (read-only preview via ShowRedChallenge with no-op accept)
                for (int i = 0; i < allTrials.Length; i++)
                {
                    string trialId = allTrials[i];
                    string piece = FriendlyPieceName(trialId);
                    string title = RedTrialPopupTitle(trialId);
                    string body = RedTrialConciseDescription(trialId, armsForTomorrow: false);
                    list.Add(new DebugTools.DebugInspectEntry
                    {
                        Category = DebugTools.DebugInspectCategory.Chess,
                        ViewerKind = DebugTools.DebugViewerKind.ChessPopup,
                        Label = $"[Challenge] Red {piece}",
                        File = "ExpandedChessManager.VisualsAndState.cs",
                        Method = $"RedTrialPopupTitle/ConciseDescription({trialId})",
                        DedupeKey = "ChessChallenge::" + trialId,
                        Open = () => NativeChessPopup.ShowRedChallenge(piece, title, body, onAccept: () => { }, promptText: "Do you accept this challenge?")
                    });
                }

                // 2. Red King sealed state popup
                list.Add(new DebugTools.DebugInspectEntry
                {
                    Category = DebugTools.DebugInspectCategory.Chess,
                    ViewerKind = DebugTools.DebugViewerKind.ChessPopup,
                    Label = "[Challenge] Red King (Sealed)",
                    File = "ExpandedChessManager.Boards.cs",
                    Method = "OpenRedTrialConfirmation(TrialRedKing sealed)",
                    DedupeKey = "ChessChallenge::RedKingSealed",
                    Open = () => NativeChessPopup.ShowBoundRedChallenge(
                        "King",
                        RedTrialPopupTitle(TrialRedKing),
                        $"Defeat his court before challenging the Red King.\n({CountMinorRedPiecesShattered()}/5 defeated)",
                        "Sealed behind the Red Court.",
                        useCrimsonPiece: true)
                });

                // 3. All 6 Red Court Permanent Reward popups
                for (int i = 0; i < allTrials.Length; i++)
                {
                    string trialId = allTrials[i];
                    string piece = FriendlyPieceName(trialId);
                    string title = RedTrialRewardPopupTitle(trialId);
                    string body = RedTrialRewardDescription(trialId);
                    list.Add(new DebugTools.DebugInspectEntry
                    {
                        Category = DebugTools.DebugInspectCategory.Chess,
                        ViewerKind = DebugTools.DebugViewerKind.ChessPopup,
                        Label = $"[Reward] Red {piece}",
                        File = "ExpandedChessManager.VisualsAndState.cs",
                        Method = $"RedTrialRewardPopupTitle/Description({trialId})",
                        DedupeKey = "ChessReward::" + trialId,
                        Open = () => NativeChessPopup.ShowBoundRedChallenge(piece, title, body, "Permanently unlocked.", useCrimsonPiece: true)
                    });
                }
            }, order: 100, providerKey: "ExpandedChessManager.RedCourt");
        }
#endif

    }
}
