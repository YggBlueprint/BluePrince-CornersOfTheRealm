#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using BluePrinceExpansion.World;
using BluePrinceFramework.Assets;
using BluePrinceRooms;
using UnityEngine;

namespace BluePrinceExpansion.DebugTools
{
    public enum DebugInspectCategory
    {
        Documents = 0,
        Cards = 1,
        Showcases = 2,
        Chess = 3,
        Misc = 4
    }

    public enum DebugViewerKind
    {
        Document = 0,
        BlueprintModal = 1,
        ItemShowcase = 2,
        ChessPopup = 3,
        FoundFloorplan = 4
    }

    public sealed class DebugInspectEntry
    {
        public DebugInspectCategory Category;
        public DebugViewerKind ViewerKind;
        public string Label;
        public string File;
        public string Method;
        /// <summary>Optional deduplication key (e.g. exact native UI Document name for Documents).</summary>
        public string DedupeKey;
        public Func<bool> Open;
    }

    /// <summary>
    /// Decentralized single-source-of-truth registry for the Expansion Debug Menu text/UI inspector.
    /// Owning modules register their own documents, cards, 3D showcases, chess popups, or dynamic
    /// providers directly from their canonical data tables so debug text can never drift out of sync.
    /// Compiled only in DEBUG builds (stripped completely from Release).
    /// </summary>
    public static class DebugInspectorRegistry
    {
        private sealed class StaticRegistration
        {
            public int Order;
            public DebugInspectEntry Entry;
        }

        private sealed class ProviderRegistration
        {
            public int Order;
            public DebugInspectCategory Category;
            public Action<List<DebugInspectEntry>> Collect;
        }

        private static readonly List<StaticRegistration> _staticEntries = new List<StaticRegistration>(64);
        private static readonly List<ProviderRegistration> _providers = new List<ProviderRegistration>(24);
        private static readonly HashSet<string> _registeredKeys = new HashSet<string>(StringComparer.Ordinal);
        private static bool _builtInProvidersRegistered;

        public static string GetCategoryDisplayName(DebugInspectCategory category) => category switch
        {
            DebugInspectCategory.Documents => "Documents",
            DebugInspectCategory.Cards => "Items & Cards",
            DebugInspectCategory.Showcases => "3D Showcases",
            DebugInspectCategory.Chess => "Chess Popups",
            DebugInspectCategory.Misc => "Misc UI",
            _ => category.ToString()
        };

        public static string GetCategoryCounterPrefix(DebugInspectCategory category) => category switch
        {
            DebugInspectCategory.Documents => "DOC",
            DebugInspectCategory.Cards => "CARD",
            DebugInspectCategory.Showcases => "3D",
            DebugInspectCategory.Chess => "CHESS",
            DebugInspectCategory.Misc => "UI",
            _ => "INSPECT"
        };

        public static void Register(
            DebugInspectCategory category,
            DebugViewerKind viewerKind,
            string label,
            Func<bool> open,
            string dedupeKey = null,
            int order = 100,
            string sourceFile = null,
            string sourceMethod = null,
            [CallerFilePath] string callerFile = null,
            [CallerMemberName] string callerMember = null)
        {
            if (string.IsNullOrEmpty(label) || open == null) return;

            string key = $"{(int)category}|{dedupeKey ?? label}";
            if (!_registeredKeys.Add(key)) return;

            string file = !string.IsNullOrEmpty(sourceFile)
                ? sourceFile
                : (string.IsNullOrEmpty(callerFile) ? "?" : Path.GetFileName(callerFile));
            string method = !string.IsNullOrEmpty(sourceMethod) ? sourceMethod : (callerMember ?? "?");

            _staticEntries.Add(new StaticRegistration
            {
                Order = order,
                Entry = new DebugInspectEntry
                {
                    Category = category,
                    ViewerKind = viewerKind,
                    Label = label,
                    File = file,
                    Method = method,
                    DedupeKey = dedupeKey,
                    Open = open
                }
            });
        }

        public static void RegisterDocument(
            string label,
            string docName,
            Func<bool> open,
            int order = 100,
            string sourceFile = null,
            string sourceMethod = null,
            [CallerFilePath] string callerFile = null,
            [CallerMemberName] string callerMember = null)
        {
            Register(
                DebugInspectCategory.Documents,
                DebugViewerKind.Document,
                label,
                open,
                dedupeKey: docName,
                order: order,
                sourceFile: sourceFile,
                sourceMethod: sourceMethod,
                callerFile: callerFile,
                callerMember: callerMember);
        }

        public static void RegisterProvider(
            DebugInspectCategory category,
            Action<List<DebugInspectEntry>> collect,
            int order = 100,
            string providerKey = null)
        {
            if (collect == null) return;
            if (!string.IsNullOrEmpty(providerKey))
            {
                string key = $"PROVIDER|{(int)category}|{providerKey}";
                if (!_registeredKeys.Add(key)) return;
            }
            _providers.Add(new ProviderRegistration
            {
                Order = order,
                Category = category,
                Collect = collect
            });
        }

        /// <summary>
        /// Convenience helper for displaying any shop card, room card, or text card in Blue Prince's
        /// native inspect overlay without duplicating UI boilerplate across controllers.
        /// </summary>
        public static bool ShowCardOverlay(
            string artResourceName,
            string eyebrow,
            string title,
            string line1,
            string line2,
            string body,
            Texture2D overrideTexture = null)
        {
            Texture2D tex = overrideTexture;
            if (tex == null && !string.IsNullOrEmpty(artResourceName))
            {
                tex = EmbeddedAssetLoader.LoadTexture(
                    Assembly.GetExecutingAssembly(),
                    artResourceName,
                    mipChain: false,
                    FilterMode.Bilinear,
                    TextureWrapMode.Clamp);
            }
            NativeBlueprintUi.CloseActiveModal();
            NativeBlueprintUi.ShowPermanentUnlockInspectOverlay(
                ownerKey: "ExpansionDebugMenu.InspectCard",
                artTex: tex,
                eyebrow: eyebrow ?? "",
                title: title ?? "",
                unlockedLine1: line1 ?? "",
                unlockedLine2: line2 ?? "",
                benefitDescription: body ?? "",
                closeWhenBlueprintCloses: false);
            return NativeBlueprintUi.HasActiveModal;
        }

        /// <summary>
        /// Collects all registered entries for a category in deterministic order, deduplicating by
        /// DedupeKey (or Label) so runtime catch-all providers never duplicate explicitly registered items.
        /// </summary>
        public static List<DebugInspectEntry> GetEntries(DebugInspectCategory category)
        {
            EnsureBuiltInProvidersRegistered();

            var buckets = new List<(int Order, int Seq, DebugInspectEntry Entry)>(64);
            int seq = 0;

            for (int i = 0; i < _staticEntries.Count; i++)
            {
                var reg = _staticEntries[i];
                if (reg.Entry.Category == category)
                    buckets.Add((reg.Order, seq++, reg.Entry));
            }

            // Sort providers by Order first so lower-order canonical providers claim keys before catch-alls.
            var catProviders = new List<ProviderRegistration>(_providers.Count);
            for (int i = 0; i < _providers.Count; i++)
            {
                if (_providers[i].Category == category)
                    catProviders.Add(_providers[i]);
            }
            catProviders.Sort((a, b) => a.Order.CompareTo(b.Order));

            var scratch = new List<DebugInspectEntry>(32);
            for (int i = 0; i < catProviders.Count; i++)
            {
                scratch.Clear();
                try { catProviders[i].Collect(scratch); }
                catch (Exception ex) { MelonLoader.MelonLogger.Warning($"[DebugInspectorRegistry] Provider error: {ex.Message}"); }

                for (int j = 0; j < scratch.Count; j++)
                {
                    var e = scratch[j];
                    if (e == null || e.Open == null) continue;
                    e.Category = category;
                    buckets.Add((catProviders[i].Order, seq++, e));
                }
            }

            buckets.Sort((a, b) =>
            {
                int cmp = a.Order.CompareTo(b.Order);
                return cmp != 0 ? cmp : a.Seq.CompareTo(b.Seq);
            });

            var result = new List<DebugInspectEntry>(buckets.Count);
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < buckets.Count; i++)
            {
                var e = buckets[i].Entry;
                string dedupe = !string.IsNullOrEmpty(e.DedupeKey) ? e.DedupeKey : e.Label;
                if (!string.IsNullOrEmpty(dedupe) && !seenKeys.Add(dedupe))
                    continue;
                result.Add(e);
            }
            return result;
        }

        private static void EnsureBuiltInProvidersRegistered()
        {
            if (_builtInProvidersRegistered) return;
            _builtInProvidersRegistered = true;

            // 1. Catch-all runtime NativeDocumentHelper safety net (Order 900 -> runs after all explicit registrations,
            //    deduplicated cleanly by exact docName so any newly created ad-hoc document still appears automatically).
            RegisterProvider(DebugInspectCategory.Documents, list =>
            {
                int n = NativeDocumentHelper.DocSourceCount;
                for (int i = 0; i < n; i++)
                {
                    var src = NativeDocumentHelper.GetDocSource(i);
                    if (src == null || string.IsNullOrEmpty(src.DocName)) continue;
                    string docName = src.DocName;
                    list.Add(new DebugInspectEntry
                    {
                        Category = DebugInspectCategory.Documents,
                        ViewerKind = DebugViewerKind.Document,
                        Label = "[Auto] " + docName,
                        File = src.File,
                        Method = src.Method,
                        DedupeKey = docName,
                        Open = () => NativeDocumentHelper.OpenVirtualDocument(docName, closeBlueprintMenuFirst: false)
                    });
                }
            }, order: 900, providerKey: "NativeDocumentHelper.AutoRecorded");

            // 2. Custom Rooms registered via RoomLogicApi (reads live room.json name, headline, description, card texture).
            RegisterProvider(DebugInspectCategory.Cards, list =>
            {
                var rooms = RoomLogicApi.GetAllRooms();
                if (rooms == null) return;
                for (int i = 0; i < rooms.Count; i++)
                {
                    var room = rooms[i];
                    var pkg = room?.Package;
                    if (pkg == null) continue;
                    string rName = pkg.Name ?? "Unnamed Room";
                    string rarity = pkg.Rarity switch
                    {
                        0 => "COMMONPLACE",
                        1 => "STANDARD",
                        2 => "UNUSUAL",
                        3 => "RARE",
                        _ => "RARITY " + pkg.Rarity
                    };
                    string gemStr = pkg.GemCost > 0 ? $" • {pkg.GemCost} GEM{(pkg.GemCost == 1 ? "" : "S")}" : "";
                    string tags = pkg.Tags != null && pkg.Tags.Count > 0 ? string.Join(", ", pkg.Tags) : "";
                    string headline = pkg.Headline ?? "";
                    string desc = pkg.Description ?? "";
                    string body = string.IsNullOrEmpty(headline)
                        ? desc
                        : (string.IsNullOrEmpty(desc) ? headline : headline + "\n\n" + desc);
                    string slug = !string.IsNullOrEmpty(pkg.Folder)
                        ? Path.GetFileName(pkg.Folder.TrimEnd('\\', '/'))
                        : (!string.IsNullOrEmpty(pkg.PakRootPrefix) ? pkg.PakRootPrefix.TrimEnd('/') : rName);

                    var capturedRoom = room;
                    list.Add(new DebugInspectEntry
                    {
                        Category = DebugInspectCategory.Cards,
                        ViewerKind = DebugViewerKind.BlueprintModal,
                        Label = "[Room] " + rName,
                        File = slug + "/room.json",
                        Method = "RoomLogicApi.GetAllRooms",
                        DedupeKey = "RoomCard::" + rName,
                        Open = () => ShowCardOverlay(
                            artResourceName: null,
                            eyebrow: "CUSTOM FLOORPLAN",
                            title: rName,
                            line1: rarity + gemStr,
                            line2: tags.ToUpperInvariant(),
                            body: body,
                            overrideTexture: capturedRoom.Card(0) as Texture2D)
                    });
                }
            }, order: 600, providerKey: "RoomLogicApi.CustomRooms");
        }
    }
}
#endif
