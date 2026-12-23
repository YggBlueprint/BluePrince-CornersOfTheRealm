using System;
using System.Collections.Generic;
using System.Reflection;
using BluePrinceExpansion.Chess;
using BluePrinceFramework.Assets;
using BluePrinceRooms;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    public sealed partial class ReddingtonZoneController : IExpansionModule
    {
        // ====================================================================
        // Interactive Market Square Broadsheet ("THE REDDINGTON HERALD")
        // Clones vanilla `/UI OVERLAY CAM/UI Documents/DOCUMENTS/ENTRANCE LETTER - doc`
        // (native EXITCLICK + Cosimo Mag) populated with a single cloned
        // `MORNING PAPER - doc/PAGE TURN/1` front-page spread showing ONLY today's article!
        //
        // Archive-room parity details:
        //   - Canonical Reddington Herald staff bylines (Gale Hermes, M. Alder, H. Vance)
        //   - Italic photo captions anchored cleanly beneath each portrait photo
        //   - Alternating Column-2 (Left) & Column-3 (Right) photo layouts + bold pull-quotes
        //   - Live Fenn Aries black censor bars before beating the Red King, automatically
        //     lifted into uncensored reprints once the Red King falls!
        // ====================================================================

        private const string TagBenchNewspaper = "CotR_Reddington_BenchNewspaper";
        private const string ReddingtonHeraldDocName = "CotR_Reddington_Herald - doc";

        private const string PhotoResAlley   = "BluePrinceExpansion.Reddington.Textures.tex_herald_photo_alley.png";
        private const string PhotoResFenn    = "BluePrinceExpansion.Reddington.Textures.tex_herald_photo_fenn.png";
        private const string PhotoResMtHolly = "BluePrinceExpansion.Reddington.Textures.tex_herald_photo_mtholly.png";
        private const string PhotoResRain    = "BluePrinceExpansion.Reddington.Textures.tex_herald_photo_rain.png";
        private const string PhotoResCar     = "BluePrinceExpansion.Reddington.Textures.tex_herald_photo_car.png";

        private static readonly Dictionary<string, Material> _heraldPhotoMatCache = new Dictionary<string, Material>(StringComparer.Ordinal);

        private sealed class HeraldEditionSpec
        {
            public string Key;
            public bool IsVanillaOriginal;
            public bool UseRightPhotoLayout;   // Alternates photo into Column 3 for Archive-like visual variety!
            public bool IsSpecialExtraBanner;  // Adds "SPECIAL EDITION" masthead stamp for Red King crisis
            public string DateLabel;
            public string HeadlineLine1;
            public string HeadlineLine2;
            public string BylineAuthor;        // e.g. "BY GALE HERMES"
            public string BylineDesk;          // e.g. "HERALD STAFF WRITER"
            public string PhotoCaption;        // Italic caption directly below portrait photo
            public string Col1;
            public string Col2UnderPhoto;
            public string Col3;
            public string Col4;
            public string PhotoResourceName;
        }

        private BoxCollider _benchNewspaperTriggerCol;
        private GameObject _spawnedHeraldDocGo;
        private string _builtHeraldSignature;
        private string _lockedTodayEditionKey;
        private int _lockedTodayEditionDay = -1;
        private bool _lockedTodayArrivedByCar;
        private static readonly Dictionary<string, Texture2D> _heraldPhotoCache =
            new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);

        // ====================================================================
        // Lifecycle & World Trigger Setup
        // ====================================================================

        private void ResetReddingtonNewspaperForNewDay()
        {
            _benchNewspaperTriggerCol = null;
            _lockedTodayEditionKey = null;
            _lockedTodayEditionDay = -1;
            _lockedTodayArrivedByCar = false;
            DestroyBuiltHeraldDoc();
        }

        private void DestroyBuiltHeraldDoc()
        {
            if (_spawnedHeraldDocGo != null)
            {
                Object.Destroy(_spawnedHeraldDocGo);
                _spawnedHeraldDocGo = null;
            }
            _builtHeraldSignature = null;
        }

        private void BuildReddingtonNewspaperTrigger(Transform zoneRoot)
        {
            if (zoneRoot == null) return;

            // Open broadsheet rests atop the foreground East Stone Bench at Blender (+2.65, -0.95) offset (+0.12, +0.02, 0.706) yaw -142 deg
            // -> Unity local (+2.57, +0.74, -1.04), yaw +142 deg
            var go = new GameObject(TagBenchNewspaper);
            go.layer = 10; // Clickable interaction layer
            go.transform.SetParent(zoneRoot, false);
            go.transform.localPosition = new Vector3(+2.57f, 0.74f, -1.04f);
            go.transform.localEulerAngles = new Vector3(0f, 142.0f, 0f);

            var bc = go.AddComponent<BoxCollider>();
            bc.size = new Vector3(0.86f, 0.24f, 0.58f);
            bc.isTrigger = true;
            _benchNewspaperTriggerCol = bc;

            BluePrinceFramework.Interaction.WorldInteractionService.Instance.Register(
                new BluePrinceFramework.Interaction.DelegateWorldInteractable(
                    bc,
                    maxDistance: 3.4f,
                    onClick: () => OpenReddingtonHeraldDocument(),
                    canInteract: () => _benchNewspaperTriggerCol != null && _benchNewspaperTriggerCol.gameObject.activeInHierarchy,
                    hoverCursorIndex: BluePrinceFramework.UI.CursorArbitrator.CursorInspectEye,
                    allowKeyE: true,
                    priority: 2,
                    occlusionTolerance: 0.12f,
                    ignoreEnclosingSolid: true));
        }

        // ====================================================================
        // Dynamic Conditional Edition Stack Builder
        // ====================================================================

        private string FormatCurrentHeraldDate()
        {
            // Blue Prince Day 1 is November 7 (Herbert's obituary is November 5).
            int day = Math.Max(1, GameBridge.Day());
            int novDay = 6 + day;
            if (novDay <= 30)
                return $"NOVEMBER {novDay}";
            int decDay = novDay - 30;
            if (decDay <= 31)
                return $"DECEMBER {decDay}";
            return $"DAY {day}";
        }

        /// <summary>
        /// Wraps politically sensitive phrases in a solid Archive-style Fenn Aries black censor bar
        /// until the Red King is defeated, after which the uncensored words print openly!
        /// </summary>
        private static string CensorIfRedKingStands(string phrase, bool redKingBroken)
        {
            if (redKingBroken)
                return phrase;
            return $"<mark=#111114FF><color=#111114>{phrase}</color></mark>";
        }

        private List<HeraldEditionSpec> BuildUnlockedHeraldEditions(string debugForceOnlyKey = null, bool? debugOverrideRedKingBroken = null)
        {
            var list = new List<HeraldEditionSpec>(8);
            var save = ExpansionSaveState.Current;
            string todayDate = FormatCurrentHeraldDate();

            bool redKingBroken = debugOverrideRedKingBroken ?? ExpandedChessManager.IsRedPieceShattered(ExpandedChessManager.TrialRedKing);
            bool afterAnneLetter = save.AnneReddingtonLetterRead || save.DriversLicenseUnlocked;
            bool arrivedByCar = ArrivedByCarToday;
            bool rainyToday = _isRainCached;
            bool effigyPurified = save.EffigyPurified;
            bool orindiaUnlocked = save.OrindianCastleUnlocked;
            bool valetSolved = save.ReddingtonValetMementoSlotUnlocked;

            bool Match(string key, bool unlocked) =>
                string.Equals(debugForceOnlyKey, "*", StringComparison.Ordinal) ||
                (!string.IsNullOrEmpty(debugForceOnlyKey)
                    ? string.Equals(debugForceOnlyKey, key, StringComparison.OrdinalIgnoreCase)
                    : unlocked);

            // 1. After Beating the Red King — Fenn Aries in Political Turmoil! (Special Extra Banner + Bold Pull-Quote)
            if (Match("fenn_turmoil", redKingBroken))
            {
                list.Add(new HeraldEditionSpec
                {
                    Key = "fenn_turmoil",
                    UseRightPhotoLayout = false,
                    IsSpecialExtraBanner = true,
                    DateLabel = todayDate + " - EXTRA",
                    HeadlineLine1 = "CRISIS IN THE RED CAPITAL",
                    HeadlineLine2 = "FENN ARIES IN POLITICAL TURMOIL",
                    BylineAuthor = "BY GALE HERMES",
                    BylineDesk = "HERALD POLITICAL DESK",
                    PhotoCaption = "High Assembly steps after emergency adjournment.",
                    PhotoResourceName = PhotoResFenn,
                    Col1 =
                        "Urgent wires reaching Reddington before dawn confirm that the High Assembly of Fenn Aries has " +
                        "adjourned in open uproar after an emergency session lasted through the night. Senior ministers " +
                        "traded sharp recriminations on the marble steps as rumors spread of missing Crown Rubies and a " +
                        "breakdown in provincial command. Along the passes outside Mount Holly, Red Guard checkpoints " +
                        "stood empty by daybreak.",
                    Col2UnderPhoto =
                        "Dispatch clerks report Fifth Era censorship committees deadlocked, leaving magistrates without orders.",
                    Col3 =
                        "<b><size=1.95>\"For the first time in a generation, the checkpoints stand empty.\"</size></b>\n" +
                        "   Across Market Square, merchants traded hushed accounts over morning tea, speaking the name " +
                        "of Orinda Aries aloud beside the Bell Tower. At Ruffington Press, printers declined to deny " +
                        "whispers that banned editions of \"The Red Prince\" may soon return to print.",
                    Col4 =
                        "   Assembly spokesmen promised an orderly statement before week's end, insisting the crimson " +
                        "banners still hold firm across the realm. Yet with mountain telegraphs humming hourly and " +
                        "estate roads free of patrols for the first time in years, valley observers agree the old " +
                        "certainties of the Sixth Era are shifting beneath Mount Holly's shadow."
                });
            }

            // 2. 2nd Visit (After Anne's Concerned Letter) — Simon's Bizarre Alley Nap!
            if (Match("alley_nap", afterAnneLetter))
            {
                string watchPhrase = CensorIfRedKingStands("mountain Red Guard", redKingBroken);
                list.Add(new HeraldEditionSpec
                {
                    Key = "alley_nap",
                    UseRightPhotoLayout = false,
                    DateLabel = todayDate,
                    HeadlineLine1 = "YOUNG BARON VISITS TOWN",
                    HeadlineLine2 = "FALLS ASLEEP IN VILLAGE ALLEY",
                    BylineAuthor = "BY GALE HERMES",
                    BylineDesk = "HERALD STAFF WRITER",
                    PhotoCaption = "Alleyway arch where the young heir was found.",
                    PhotoResourceName = PhotoResAlley,
                    Col1 =
                        "Market Square enjoyed a baffling celebrity sighting yesterday when Mount Holly's provisional " +
                        "heir, fourteen-year-old Simon P. Jones, appeared in Reddington without carriage, luggage, or " +
                        "chaperone. Stallholders on the southern parapet swore the lad had drifted down out of the " +
                        "alpine wind, slipping past every " + watchPhrase + " post on the ridge road.",
                    Col2UnderPhoto =
                        "Shopkeepers who called out greetings report the boy stared straight past them without a word.",
                    Col3 =
                        "<b><size=1.95>\"He looked right through my apron as if the stall were empty.\"</size></b>\n" +
                        "   Witnesses along the stepped alley echoed the produce merchant's account: the heir declined " +
                        "to elaborate or speak to a single soul, and as evening chill settled over the stones, calmly " +
                        "curled up fast asleep in a cobblestone alley beside the square.",
                    Col4 =
                        "   Summoned by the night constable, Mount Holly House Manager Anne Babbage arrived by motorcar " +
                        "before first light to convey the young heir back to the estate grounds. Miss Babbage assured " +
                        "the Herald that Master Simon is well, adding only that \"a brisk mountain draft plays odd " +
                        "tricks on a tired mind.\""
                });
            }

            // 3. Bonus Event — Pouring Rain Opens the Eccentric Umbrella Curio Shop! (Right-Photo Mirrored Spread!)
            if (Match("rainy_curios", rainyToday))
            {
                list.Add(new HeraldEditionSpec
                {
                    Key = "rainy_curios",
                    UseRightPhotoLayout = true,
                    DateLabel = todayDate,
                    HeadlineLine1 = "VALLEY DOWNPOUR COAXES",
                    HeadlineLine2 = "CURIO SHOP SHUTTERS OPEN",
                    BylineAuthor = "BY M. ALDER",
                    BylineDesk = "MARKET SQUARE DESK",
                    PhotoCaption = "East Square umbrella shop during today's squall.",
                    PhotoResourceName = PhotoResRain,
                    Col1 =
                        "An unseasonal purple-gray mountain squall swept down from Mount Holly this morning, slicking " +
                        "Reddington's cobblestones and sending market shoppers scurrying beneath striped awnings. Yet " +
                        "one local proprietor welcomed the deluge: beneath the wrought-iron umbrella signboard on East " +
                        "Square, heavy timber storm shutters finally swung open, spilling warm lantern light onto the " +
                        "rain-washed flags.",
                    Col2UnderPhoto =
                        "On fair days, a plaque bolts his door shut: \"Gone Fishing - Open only on rainy days.\"",
                    Col3 =
                        "<b><size=1.95>\"The very hour rain taps the slates, out come his snowglobes.\"</size></b>\n" +
                        "   \"He insists he is down by the river whenever blue sky appears,\" laughed a soaked " +
                        "provisioner across the square. Collectors across the valley prize the eccentric shop's hidden " +
                        "shelf of brass spyglasses and rare keys, though few time their visit to match a storm.",
                    Col4 =
                        "   Meteorologists atop the Bell Tower expect the squall to persist until nightfall, giving " +
                        "determined browsers a rare afternoon to step inside the alcove and inspect the curio cabinet " +
                        "before clear skies send its keeper back to his fishing rods tomorrow morning."
                });
            }

            // 4. Bonus Event — Sinclair Estate Sedan Spotted on the Curb! (Right-Photo Spread + Fenn Redaction!)
            if (Match("sinclair_sedan", arrivedByCar))
            {
                string scratchNote = CarScratchesToday >= 2
                    ? "Both front fenders bore fresh stone-wall scrapes from the ridge switchbacks."
                    : "A fresh silver scrape along the wing hinted at a close brush with the ridge walls.";
                string checkpointPhrase = CensorIfRedKingStands("Fenn police checkpoints", redKingBroken);
                list.Add(new HeraldEditionSpec
                {
                    Key = "sinclair_sedan",
                    UseRightPhotoLayout = true,
                    DateLabel = todayDate,
                    HeadlineLine1 = "SINCLAIR MOTORCAR SPOTTED",
                    HeadlineLine2 = "MYSTERY DRIVER SCRAPES CURB",
                    BylineAuthor = "BY GALE HERMES",
                    BylineDesk = "VALLEY ROAD WATCH",
                    PhotoCaption = "Estate motorcar parked beside the west curb.",
                    PhotoResourceName = PhotoResCar,
                    Col1 =
                        "Pedestrians along the west parking alley paused in disbelief today when Baron Sinclair's " +
                        "slate-blue estate motorcar rumbled down from Mount Holly and rolled to a stop beside Market " +
                        "Square. Bystanders noted the steering wheel appeared commanded by an extraordinarily short " +
                        "motorist barely clearing the dashboard, who vanished into the square before anyone could speak.",
                    Col2UnderPhoto =
                        scratchNote,
                    Col3 =
                        "   Local coachmen demanded to know which magistrate issued a motor permit to a fourteen-year-old " +
                        "heir. Inquiries to the Reddington Licensing Office drew only a polite cough and word that the " +
                        "papers were \"properly endorsed from the hill\" once " + checkpointPhrase + " withdrew from the " +
                        "mountain road.",
                    Col4 =
                        "   Contacted by telephone at Mount Holly, House Manager Anne Babbage offered no formal comment " +
                        "beyond sighing audibly and murmuring about \"keeping the fenders off the stone walls.\" " +
                        "Residents are advised to tuck flowerpots back from the west curb until the motorcar departs."
                });
            }

            // 5. Bonus Event — Cursed Effigy Purified (Right-Photo Spread!)
            if (Match("effigy_purified", effigyPurified))
            {
                list.Add(new HeraldEditionSpec
                {
                    Key = "effigy_purified",
                    UseRightPhotoLayout = true,
                    DateLabel = todayDate,
                    HeadlineLine1 = "SILVER LIGHT ON MT. HOLLY",
                    HeadlineLine2 = "OLD CURSE RUMORED BROKEN",
                    BylineAuthor = "BY GALE HERMES",
                    BylineDesk = "HERALD STAFF WRITER",
                    PhotoCaption = "Mount Holly Estate beneath the peaks at dawn.",
                    PhotoResourceName = PhotoResMtHolly,
                    Col1 =
                        "Night bakers stoking Reddington's market ovens reported a luminous arc of silver light " +
                        "breaking above the domed clock tower of Mount Holly Manor before dawn, without thunder or " +
                        "gale. Within moments, the heavy hush that had lingered along the upper ridge road for more " +
                        "than a decade seemed to lift like dispersing mist.",
                    Col2UnderPhoto =
                        "Folklorists immediately recalled whispers of a dark stone relic kept inside the Sinclair estate.",
                    Col3 =
                        "<b><size=1.95>\"Certain relics cast a shadow over the eyes of a house.\"</size></b>\n" +
                        "   So mused an elderly clockmaker beside the Bell Tower. Several villagers walking past the " +
                        "estate's south wall remarked that an odd sensation of being looked right through had vanished " +
                        "overnight, leaving the valley air remarkably clear.",
                    Col4 =
                        "   Astronomers at the county observatory recorded no comet or meteor shower matching the glow, " +
                        "leaving Mount Holly once again at the heart of Reddington's fondest mysteries. Whatever " +
                        "transpired behind the manor walls, townsfolk agree the peak looks brighter this morning."
                });
            }

            // 6. Bonus Event — Castle Orindia Awakened Beneath Mount Holly (Fenn Censor Bars Before Red King!)
            if (Match("orindia_tremors", orindiaUnlocked))
            {
                string castlePhrase = CensorIfRedKingStands("Castle Orindia", redKingBroken);
                string guardPhrase = CensorIfRedKingStands("Red Guard", redKingBroken);
                list.Add(new HeraldEditionSpec
                {
                    Key = "orindia_tremors",
                    UseRightPhotoLayout = false,
                    DateLabel = todayDate,
                    HeadlineLine1 = "DEEP TREMORS & CHIMES",
                    HeadlineLine2 = "HEARD BENEATH MOUNT HOLLY",
                    BylineAuthor = "BY H. VANCE",
                    BylineDesk = "SPECIAL CORRESPONDENT",
                    PhotoCaption = "Mount Holly ridge above the stepped alleys.",
                    PhotoResourceName = PhotoResMtHolly,
                    Col1 =
                        "Cellar-keepers along Reddington's upper stepped alleyways were startled this week by a low " +
                        "stone rumble rolling out of the bedrock beneath Mount Holly, followed by the solemn note of " +
                        "a subterranean bell. Tea saucers rattled on bistro tables, though the Market Bell Tower " +
                        "overhead hung completely still.",
                    Col2UnderPhoto =
                        "Retired S&R excavation hands recalled sealed 1916 mining journals from beneath the estate.",
                    Col3 =
                        "   \"Old Thomas Sinclair had us flood the forgotten rail tunnel in 'seventeen rather than " +
                        "collapse it,\" murmured a veteran mason at the provisioner stall. \"Everyone knew pitch-black " +
                        "halls lay under the peak, though no one dared speak of " + castlePhrase + " while the " +
                        guardPhrase + " watched the valley roads.\"",
                    Col4 =
                        "   No structural damage was reported anywhere in the village, and valley surveyors pronounced " +
                        "the hillsides sound. Still, more than one resident has caught themselves listening closely " +
                        "near the cellar grates for the distant clack of an old underground rail."
                });
            }

            // 7. Bonus Event — Hartley Ruota's Hillside Study Solved (Right-Photo Spread!)
            if (Match("valet_study", valetSolved))
            {
                list.Add(new HeraldEditionSpec
                {
                    Key = "valet_study",
                    UseRightPhotoLayout = true,
                    DateLabel = todayDate,
                    HeadlineLine1 = "LAMPLIGHT RETURNS TO",
                    HeadlineLine2 = "VALET'S UPPER ALLEY STUDY",
                    BylineAuthor = "BY M. ALDER",
                    BylineDesk = "ALLEYWAY GAZETTE",
                    PhotoCaption = "Upper Alley climbing to Hartley's hillside home.",
                    PhotoResourceName = PhotoResAlley,
                    Col1 =
                        "Neighbors walking up Upper Alley above Market Square noticed a warm amber glow shining from " +
                        "the arched mullioned window of No. 8 - the longstanding hillside home of Baron Herbert S. " +
                        "Sinclair's personal valet, Hartley Ruota, who is preparing to retire to a lake house on " +
                        "Trinsdale Lake left to him in the Baron's will.",
                    Col2UnderPhoto =
                        "The upstairs study had stood quiet behind its holly-draped garden wall since the Baron's passing.",
                    Col3 =
                        "   Residents pausing beside the wrought-iron gate spoke fondly of Mr. Ruota's immaculate " +
                        "manners and his hand-stitched travel patches, sewn onto a pack so a traveler might carry an " +
                        "extra keepsake across the Eight Realms. A folded wool coat still rests upon the garden bench, " +
                        "as though the house awaits its master's return.",
                    Col4 =
                        "   With the study desk at last unlocked and fresh light falling across the framed manor " +
                        "blueprints within, alleyway neighbors say it feels reassuring to see one more window glowing " +
                        "warmly above Reddington Square."
                });
            }

            // 8. Auto (Always Unlocked) — Canonical Vanilla Herbert S. Sinclair Passing & Simon Inheriting Mount Holly!
            if (Match("herbert_will", true))
            {
                list.Add(new HeraldEditionSpec
                {
                    Key = "herbert_will",
                    IsVanillaOriginal = true
                });
            }

            return list;
        }

        private static bool HasSeenEdition(List<string> seen, string key)
        {
            if (seen == null || string.IsNullOrEmpty(key)) return false;
            for (int i = 0; i < seen.Count; i++)
                if (string.Equals(seen[i], key, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        private static HeraldEditionSpec FindEditionByKey(List<HeraldEditionSpec> list, string key)
        {
            if (list == null || string.IsNullOrEmpty(key)) return null;
            for (int i = 0; i < list.Count; i++)
                if (string.Equals(list[i].Key, key, StringComparison.OrdinalIgnoreCase))
                    return list[i];
            return null;
        }

        /// <summary>
        /// Picks ONLY the single front-page article for today's edition of The Reddington Herald:
        ///   1) Highest-priority unseen breaking milestone (Red King crisis, 2nd-visit Alley Nap, Castle Orindia, Effigy, Valet Study)
        ///   2) Today's immediate live visit event (arrived by motorcar today, or pouring rain opening the curio shop)
        ///   3) First visit fallback: Herbert S. Sinclair's passing &amp; Simon named provisional heir
        ///   4) Otherwise: consistent daily front-page rotation across unlocked post-visit-1 headlines
        /// Locks the chosen headline for the remainder of the current day/visit so re-opening the paper shows the same issue.
        /// </summary>
        private HeraldEditionSpec SelectTodaysHeraldEdition(string debugForceOnlyKey = null, bool? debugOverrideRedKingBroken = null, bool markAsSeen = false)
        {
            var unlocked = BuildUnlockedHeraldEditions(debugForceOnlyKey, debugOverrideRedKingBroken);
            if (unlocked.Count == 0) return null;
            if (!string.IsNullOrEmpty(debugForceOnlyKey))
                return unlocked[0];

            int day = Math.Max(1, GameBridge.Day());
            var seen = ExpansionSaveState.Current.SeenHeraldEditions;

            // Keep the exact same front-page article if the player re-opens the paper on the same day/visit
            if (_lockedTodayEditionDay == day
                && _lockedTodayArrivedByCar == ArrivedByCarToday
                && !string.IsNullOrEmpty(_lockedTodayEditionKey))
            {
                var locked = FindEditionByKey(unlocked, _lockedTodayEditionKey);
                if (locked != null)
                    return locked;
            }

            HeraldEditionSpec chosen = null;

            // 1. Unseen major breaking milestones take today's front page first
            string[] milestonePriority = { "fenn_turmoil", "alley_nap", "orindia_tremors", "effigy_purified", "valet_study" };
            for (int i = 0; i < milestonePriority.Length; i++)
            {
                var ed = FindEditionByKey(unlocked, milestonePriority[i]);
                if (ed != null && !HasSeenEdition(seen, ed.Key))
                {
                    chosen = ed;
                    break;
                }
            }

            // 2. Today's live visit events (driving the motorcar down today or rainy curio shop open today)
            if (chosen == null)
            {
                var carEd = FindEditionByKey(unlocked, "sinclair_sedan");
                var rainEd = FindEditionByKey(unlocked, "rainy_curios");
                if (carEd != null && rainEd != null)
                {
                    bool carSeen = HasSeenEdition(seen, carEd.Key);
                    bool rainSeen = HasSeenEdition(seen, rainEd.Key);
                    if (!carSeen && rainSeen) chosen = carEd;
                    else if (!rainSeen && carSeen) chosen = rainEd;
                    else chosen = (day % 2 == 0) ? carEd : rainEd;
                }
                else if (carEd != null)
                {
                    chosen = carEd;
                }
                else if (rainEd != null)
                {
                    chosen = rainEd;
                }
            }

            // 3. Ongoing daily front page: rotate unlocked non-obsolete headlines by day, or fall back to Herbert's obituary on Visit 1
            if (chosen == null)
            {
                var pool = new List<HeraldEditionSpec>(milestonePriority.Length);
                for (int i = 0; i < milestonePriority.Length; i++)
                {
                    var ed = FindEditionByKey(unlocked, milestonePriority[i]);
                    if (ed != null) pool.Add(ed);
                }

                chosen = pool.Count > 0
                    ? pool[Math.Abs(day) % pool.Count]
                    : (FindEditionByKey(unlocked, "herbert_will") ?? unlocked[0]);
            }

            _lockedTodayEditionKey = chosen.Key;
            _lockedTodayEditionDay = day;
            _lockedTodayArrivedByCar = ArrivedByCarToday;

            if (markAsSeen && !HasSeenEdition(seen, chosen.Key))
            {
                seen.Add(chosen.Key);
                ExpansionSaveState.Save();
            }

            return chosen;
        }

        // ====================================================================
        // Native 3D Document Construction & Open Handoff
        // ====================================================================

        private void OpenReddingtonHeraldDocument(string debugForceOnlyKey = null, bool? debugOverrideRedKingBroken = null)
        {
            if (NativeDocumentHelper.IsDocumentOpen() || NativeBlueprintUi.HasActiveModal)
                return;

            bool recordSeen = string.IsNullOrEmpty(debugForceOnlyKey) && !debugOverrideRedKingBroken.HasValue;
            if (!EnsureReddingtonHeraldDocumentBuilt(debugForceOnlyKey, debugOverrideRedKingBroken, markAsSeen: recordSeen))
            {
                ExpansionCore.Log.Warning("[Reddington.Newspaper] Could not build native Reddington Herald document.");
                return;
            }

            NativeDocumentHelper.OpenVirtualDocument(ReddingtonHeraldDocName, closeBlueprintMenuFirst: true);
        }

        private bool EnsureReddingtonHeraldDocumentBuilt(string debugForceOnlyKey = null, bool? debugOverrideRedKingBroken = null, bool markAsSeen = false)
        {
            var edition = SelectTodaysHeraldEdition(debugForceOnlyKey, debugOverrideRedKingBroken, markAsSeen);
            if (edition == null) return false;

            bool rkState = debugOverrideRedKingBroken ?? ExpandedChessManager.IsRedPieceShattered(ExpandedChessManager.TrialRedKing);
            string sig = $"{edition.Key}|d={GameBridge.Day()}_sc={CarScratchesToday}_rk={rkState}";

            if (_spawnedHeraldDocGo != null && string.Equals(_builtHeraldSignature, sig, StringComparison.Ordinal))
                return true;

            var uiDocsGo = GameObject.Find("/UI OVERLAY CAM/UI Documents");
            var docsRoot = uiDocsGo != null ? uiDocsGo.transform.Find("DOCUMENTS") : null;
            if (docsRoot == null) return false;

            var letterTpl = docsRoot.Find("ENTRANCE LETTER - doc");
            var paperTpl = docsRoot.Find("MORNING PAPER - doc");
            var paperPageSrc = paperTpl != null ? paperTpl.Find("PAGE TURN/1") : null;
            if (letterTpl == null || paperPageSrc == null)
            {
                ExpansionCore.Log.Warning("[Reddington.Newspaper] Missing ENTRANCE LETTER - doc or MORNING PAPER - doc template.");
                return false;
            }

            var existing = docsRoot.Find(ReddingtonHeraldDocName);
            if (existing != null) Object.DestroyImmediate(existing.gameObject);
            _spawnedHeraldDocGo = null;
            _builtHeraldSignature = null;

            var docGo = Object.Instantiate(letterTpl.gameObject, docsRoot, false);
            docGo.name = ReddingtonHeraldDocName;
            docGo.SetActive(false);

            try
            {
                // 1. Strip Entrance-Letter-specific root PlayMakerFSM (keeping BluePrince.UI.UIScreen!)
                var rootFsms = docGo.GetComponents<PlayMakerFSM>();
                for (int i = 0; i < rootFsms.Length; i++)
                    if (rootFsms[i] != null) Object.DestroyImmediate(rootFsms[i]);

                DestroyChildImmediateSafe(docGo.transform, "Envelope");
                DestroyChildImmediateSafe(docGo.transform, "Page 1");
                DestroyChildImmediateSafe(docGo.transform, "Page 2");
                DestroyChildImmediateSafe(docGo.transform, "Page 3");

                // Match MORNING PAPER - doc canonical root placement & scale
                docGo.transform.localPosition = new Vector3(0.0f, -0.38f, 0.0f);
                docGo.transform.localRotation = Quaternion.identity;
                docGo.transform.localScale = new Vector3(1.0847f, 1.0847f, 1.0847f);

                // Ensure Document Light (1) illuminates Layer 0 + 28 + 29 + 30 cleanly
                var lightTf = docGo.transform.Find("Document Light (1)");
                if (lightTf != null)
                {
                    lightTf.localPosition = new Vector3(-0.113f, 2.944f, 0.052f);
                    var l = lightTf.GetComponent<Light>();
                    if (l != null)
                        l.cullingMask |= (1 << 0) | (1 << 28) | (1 << 29) | (1 << 30);
                }

                // Crisp readable Magnifying Glass zoom FOV for newspaper columns
                var magTf = docGo.transform.Find("MAGNIFICATION");
                if (magTf != null)
                {
                    var magFsms = magTf.GetComponents<PlayMakerFSM>();
                    for (int i = 0; i < magFsms.Length; i++)
                    {
                        var v = magFsms[i]?.FsmVariables?.FindFsmFloat("MAG");
                        if (v != null) v.Value = 10.0f;
                    }
                }

                // 2. Build ONLY today's single front-page broadsheet spread
                var pageGo = Object.Instantiate(paperPageSrc.gameObject, docGo.transform, false);
                pageGo.name = $"Herald_Today_{edition.Key}";
                pageGo.transform.localPosition = paperPageSrc.localPosition;
                pageGo.transform.localRotation = paperPageSrc.localRotation;
                pageGo.transform.localScale = paperPageSrc.localScale;
                pageGo.SetActive(true);

                // Disable estate light probes on PAPER (1..6) so Reddington ambient probes never darken newsprint!
                var mrs = pageGo.GetComponentsInChildren<MeshRenderer>(true);
                for (int m = 0; m < mrs.Length; m++)
                {
                    var mr = mrs[m];
                    if (mr == null) continue;
                    if (mr.gameObject.name.IndexOf("PAPER", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        mr.lightProbeUsage = LightProbeUsage.Off;
                        mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                        mr.shadowCastingMode = ShadowCastingMode.Off;
                        mr.receiveShadows = false;
                    }
                }

                ApplyEditionToBroadsheetPage(pageGo.transform, edition);

                // 3. Single-page newspaper: disable FLIP CLICK so zero page-turn arrows appear
                var flipTf = docGo.transform.Find("FLIP CLICK");
                if (flipTf != null)
                    flipTf.gameObject.SetActive(false);

                _spawnedHeraldDocGo = docGo;
                _builtHeraldSignature = sig;
                ExpansionCore.DebugInfo($"[Reddington.Newspaper] Built single-page Reddington Herald front page ({sig}).");
                return true;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[Reddington.Newspaper] Failed building Herald doc: {ex}");
                if (docGo != null) Object.Destroy(docGo);
                return false;
            }
        }

        private static void ApplyEditionToBroadsheetPage(Transform pageRoot, HeraldEditionSpec ed)
        {
            Transform clip = pageRoot.Find("Clipping 001");
            if (clip == null) return;

            // Always remove the bottom-right teaser note on every edition (including the canonical vanilla obituary!)
            SetClippingTmp(clip, "text (4)", "");

            if (ed.IsVanillaOriginal)
                return;

            // Optional Archive-style mirrored layout: move PHOTO + Col2-under-photo into Column 3 and swap Col3 into Column 2!
            if (ed.UseRightPhotoLayout)
            {
                ApplyRightPhotoColumnSwap(clip);
            }

            // Masthead date line (pad dynamically by weighted glyph width so REDDINGTON HERALD aligns cleanly on 1 line)
            string dLeft = ed.DateLabel ?? "NOVEMBER";
            float weightedLen = 0f;
            for (int c = 0; c < dLeft.Length; c++)
                weightedLen += dLeft[c] == ' ' ? 1.0f : 2.2f;
            int padCount = Math.Max(4, 67 - (int)Math.Round(weightedLen));
            string dateLine = dLeft + new string(' ', padCount) + "REDDINGTON HERALD";
            SetClippingTmp(clip, "DATE", dateLine);

            // Headline (2 crisp lines; Special Extra editions use slightly tighter lead line)
            SetClippingTmp(clip, "HEADLINE", $"{ed.HeadlineLine1}\n<size=5.81>{ed.HeadlineLine2}");

            // Column 1 opens with authentic Archive-style Herald Staff Writer byline!
            string col1Text = ed.Col1 ?? "";
            if (!string.IsNullOrEmpty(ed.BylineAuthor))
            {
                string desk = string.IsNullOrEmpty(ed.BylineDesk) ? "HERALD STAFF WRITER" : ed.BylineDesk;
                col1Text =
                    $"<b><size=1.42>{ed.BylineAuthor}</size></b>\n" +
                    $"<size=1.18>{desk}</size>\n" +
                    $"<size=1.05>__________________</size>\n" +
                    col1Text;
            }
            SetClippingTmp(clip, "text", col1Text, TextAlignmentOptions.TopJustified);

            // Column beneath the portrait photo opens with a crisp italic Archive-style photo caption!
            string col2Text = ed.Col2UnderPhoto ?? "";
            if (!string.IsNullOrEmpty(ed.PhotoCaption))
            {
                col2Text =
                    $"<i><size=1.28>{ed.PhotoCaption}</size></i>\n\n" +
                    "   " + col2Text;
            }
            SetClippingTmp(clip, "text (1)", col2Text, TextAlignmentOptions.TopJustified);
            SetClippingTmp(clip, "text (2)", ed.Col3 ?? "", TextAlignmentOptions.TopJustified);
            SetClippingTmp(clip, "text (3)", ed.Col4 ?? "", TextAlignmentOptions.TopJustified);

            // Swap vanilla Herbert atlas-cropped PHOTO for a clean full-UV upright Layer-28 portrait halftone quad!
            Transform photoTf = clip.Find("PHOTO");
            Texture2D photoTex = LoadHeraldPhotoTexture(ed.PhotoResourceName);
            if (photoTf != null && photoTex != null)
            {
                var origMr = photoTf.GetComponent<MeshRenderer>();
                if (origMr != null) origMr.enabled = false;

                var q = GameObject.CreatePrimitive(PrimitiveType.Quad);
                q.name = "CotR_HeraldPhotoQuad";
                var qCol = q.GetComponent<Collider>();
                if (qCol != null) Object.DestroyImmediate(qCol);
                q.layer = 28;
                q.transform.SetParent(photoTf, false);
                q.transform.localPosition = new Vector3(0f, 0.02f, 0f);
                q.transform.localEulerAngles = new Vector3(90f, 0f, 0f);
                q.transform.localScale = new Vector3(-14.49f, 8.18f, 1f);

                var qMr = q.GetComponent<MeshRenderer>();
                if (qMr != null)
                {
                    if (!_heraldPhotoMatCache.TryGetValue(ed.Key, out var mat) || mat == null)
                    {
                        var sh = Shader.Find("Unlit/Texture") ?? Shader.Find("Sprites/Default");
                        mat = new Material(sh)
                        {
                            name = "CotR_HeraldPhotoMat_" + ed.Key,
                            hideFlags = HideFlags.DontUnloadUnusedAsset,
                            mainTexture = photoTex,
                            mainTextureScale = new Vector2(-1f, -1f),
                            mainTextureOffset = new Vector2(1f, 1f)
                        };
                        if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
                        _heraldPhotoMatCache[ed.Key] = mat;
                    }
                    else
                    {
                        mat.mainTexture = photoTex;
                    }
                    qMr.sharedMaterial = mat;
                    qMr.shadowCastingMode = ShadowCastingMode.Off;
                    qMr.receiveShadows = false;
                    qMr.lightProbeUsage = LightProbeUsage.Off;
                    qMr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                }
            }
        }

        /// <summary>
        /// Swaps Column 2 (PHOTO + text (1)) with Column 3 (text (2)) inside Clipping 001 so alternating
        /// editions display a right-side photo composition just like varied Archive clippings.
        /// </summary>
        private static void ApplyRightPhotoColumnSwap(Transform clip)
        {
            var photoTf = clip.Find("PHOTO");
            var col2Tf = clip.Find("text (1)");
            var col3Tf = clip.Find("text (2)");
            if (photoTf == null || col2Tf == null || col3Tf == null) return;

            var col2Rt = col2Tf.GetComponent<RectTransform>();
            var col3Rt = col3Tf.GetComponent<RectTransform>();
            if (col2Rt == null || col3Rt == null) return;

            // Snapshot world position of Column 2 BEFORE shifting so we move PHOTO by the exact pure horizontal column delta!
            Vector3 beforeCol2World = col2Tf.position;

            // Shift RectTransform anchoredPosition.x cleanly between Column 2 (0.510) and Column 3 (0.142)
            float dx = col3Rt.anchoredPosition.x - col2Rt.anchoredPosition.x; // ~ -0.368
            col2Rt.anchoredPosition = new Vector2(col2Rt.anchoredPosition.x + dx, col2Rt.anchoredPosition.y);
            col3Rt.anchoredPosition = new Vector2(col3Rt.anchoredPosition.x - dx, col3Rt.anchoredPosition.y);

            // Apply the exact same pure horizontal shift to PHOTO so it stays cleanly aligned above text (1) in Column 3!
            Vector3 pureHorizShiftWorld = col2Tf.position - beforeCol2World;
            photoTf.position += pureHorizShiftWorld;
        }

        private static void SetClippingTmp(Transform clip, string childName, string value, TextAlignmentOptions? align = null)
        {
            var tf = clip.Find(childName);
            if (tf == null) return;
            var tmp = tf.GetComponent<TMP_Text>();
            if (tmp == null) return;
            if (align.HasValue)
                tmp.alignment = align.Value;
            tmp.text = SanitizeNewspaperAscii(value ?? "");
            tmp.ForceMeshUpdate(true, true);
        }

        private static string SanitizeNewspaperAscii(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace('\u2014', '-')
                    .Replace('\u2013', '-')
                    .Replace('\u2019', '\'')
                    .Replace('\u2018', '\'')
                    .Replace('\u201C', '"')
                    .Replace('\u201D', '"');
        }

        private static Texture2D LoadHeraldPhotoTexture(string resourceName)
        {
            if (string.IsNullOrEmpty(resourceName)) return null;
            if (_heraldPhotoCache.TryGetValue(resourceName, out var cached) && cached != null)
                return cached;

            var tex = EmbeddedAssetLoader.LoadTexture(
                Assembly.GetExecutingAssembly(),
                resourceName,
                mipChain: false,
                FilterMode.Bilinear,
                TextureWrapMode.Clamp);
            if (tex != null)
                _heraldPhotoCache[resourceName] = tex;
            return tex;
        }

        private static void DestroyChildImmediateSafe(Transform parent, string childName)
        {
            if (parent == null) return;
            var ch = parent.Find(childName);
            if (ch != null) Object.DestroyImmediate(ch.gameObject);
        }

        // ====================================================================
        // Debug Verification Helpers (Debug / Testing)
        // ====================================================================

#if DEBUG
        public static bool DebugOpenNewspaper(string forceEditionKey = "")
        {
            if (_instance == null) return false;
            _instance.OpenReddingtonHeraldDocument(string.IsNullOrWhiteSpace(forceEditionKey) ? null : forceEditionKey);
            return NativeDocumentHelper.IsDocumentOpen();
        }

        public static bool DebugOpenNewspaperWithRedKing(string forceEditionKey, bool redKingBroken)
        {
            if (_instance == null) return false;
            _instance.OpenReddingtonHeraldDocument(
                string.IsNullOrWhiteSpace(forceEditionKey) ? null : forceEditionKey,
                debugOverrideRedKingBroken: redKingBroken);
            return NativeDocumentHelper.IsDocumentOpen();
        }

        public static string DebugGetNewspaperStatus()
        {
            if (_instance == null) return "not_initialized";
            var today = _instance.SelectTodaysHeraldEdition(null, null, markAsSeen: false);
            var eds = _instance.BuildUnlockedHeraldEditions(null);
            var keys = new string[eds.Count];
            for (int i = 0; i < eds.Count; i++) keys[i] = eds[i].Key;
            bool colActive = _instance._benchNewspaperTriggerCol != null && _instance._benchNewspaperTriggerCol.gameObject.activeInHierarchy;
            return $"inReddington={IsInReddington} triggerActive={colActive} today={today?.Key ?? "none"} unlockedCount={eds.Count} unlocked=[{string.Join(",", keys)}]";
        }

        private void RegisterReddingtonNewspaperDebugEntries()
        {
            DebugTools.DebugInspectorRegistry.RegisterProvider(DebugTools.DebugInspectCategory.Documents, list =>
            {
                var allEditions = BuildUnlockedHeraldEditions(debugForceOnlyKey: "*");
                for (int i = 0; i < allEditions.Count; i++)
                {
                    var ed = allEditions[i];
                    if (ed == null || ed.IsVanillaOriginal || string.IsNullOrEmpty(ed.Key)) continue;
                    string key = ed.Key;
                    string headline = !string.IsNullOrEmpty(ed.HeadlineLine1)
                        ? $"{ed.HeadlineLine1} — {ed.HeadlineLine2}".Trim(' ', '—')
                        : key;
                    list.Add(new DebugTools.DebugInspectEntry
                    {
                        Category = DebugTools.DebugInspectCategory.Documents,
                        ViewerKind = DebugTools.DebugViewerKind.Document,
                        Label = $"[Herald] {key}: {headline}",
                        File = "ReddingtonZoneController.Newspaper.cs",
                        Method = $"BuildUnlockedHeraldEditions(\"{key}\")",
                        DedupeKey = i == 0 ? ReddingtonHeraldDocName : $"Herald::{key}",
                        Open = () => DebugOpenNewspaper(key)
                    });
                }
            }, order: 400, providerKey: "ReddingtonZoneController.Newspaper");
        }
#endif
    }
}
