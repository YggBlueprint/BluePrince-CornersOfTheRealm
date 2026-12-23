namespace BluePrinceExpansion.World
{
    /// <summary>
    /// Thin Realm Travel Memento facade over the shared <see cref="NativeItemFoundShowcase"/>.
    /// All Travel Mementos are items (reusing the exact native 3D "You Found" pickup showcase),
    /// while carrying memento-specific lore copy, hero tilt angles, and Sigil-menu ownership.
    /// </summary>
    public static class MementoFoundShowcase
    {
        public static bool IsActive => NativeItemFoundShowcase.IsActive;

        public static void Reset() => NativeItemFoundShowcase.Reset();

        public static void Tick() => NativeItemFoundShowcase.Tick();

        public static void PlayPutBackSound() => NativeItemFoundShowcase.PlaySoftClickSound();

        public static bool ShowMountHollyCrest(bool isFirstDiscovery, bool previewHold = false)
        {
            return NativeItemFoundShowcase.ShowEmbeddedProp(
                objResourceName: "BluePrinceExpansion.Props.mount_holly_crest.obj",
                kicker: isFirstDiscovery ? "THE" : "CARRYING THE",
                titleRich: "<size=122%>C</size>REST OF <size=122%>M</size>OUNT <size=122%>H</size>OLLY",
                description: isFirstDiscovery
                    ? "Forged in fire, tempered in blue.\nOnce each day, commission any floorplan."
                    : "Once each day, commission any floorplan",
                pitchDeg: -42f,
                isFirstDiscovery: isFirstDiscovery,
                previewHold: previewHold);
        }

        public static bool Show(RealmId realm, bool isFirstSanctumDiscovery)
        {
            if (!TravelMementoDisplay.TryGetMementoResource(realm, out string objResource))
                return false;

            GetShowcaseCopy(realm, isFirstSanctumDiscovery, out string kicker, out string titleRich, out string desc);
            return NativeItemFoundShowcase.ShowEmbeddedProp(
                objResource,
                kicker,
                titleRich,
                desc,
                pitchDeg: GetShowcasePitchForRealm(realm),
                isFirstDiscovery: isFirstSanctumDiscovery);
        }

        public static bool ShowForPreview(RealmId realm, bool isFirstSanctumDiscovery)
        {
            if (!TravelMementoDisplay.TryGetMementoResource(realm, out string objResource))
                return false;

            GetShowcaseCopy(realm, isFirstSanctumDiscovery, out string kicker, out string titleRich, out string desc);
            return NativeItemFoundShowcase.ShowEmbeddedProp(
                objResource,
                kicker,
                titleRich,
                desc,
                pitchDeg: GetShowcasePitchForRealm(realm),
                isFirstDiscovery: isFirstSanctumDiscovery,
                previewHold: true);
        }

        private static float GetShowcasePitchForRealm(RealmId realm)
        {
            return realm switch
            {
                RealmId.FennAries => -46f,
                RealmId.MoraJai => -46f,
                RealmId.Verra => -44f,
                RealmId.Nuance => -26f,
                RealmId.Corarica => -24f,
                _ => -14f
            };
        }

        private static void GetShowcaseCopy(RealmId realm, bool isFirstSanctumDiscovery, out string kicker, out string titleRich, out string desc)
        {
            switch (realm)
            {
                case RealmId.OrindaAries:
                    kicker = isFirstSanctumDiscovery ? "A SUBTERRANEAN" : "CARRYING THE";
                    titleRich = "<size=122%>M</size>INECART <size=122%>P</size>ASS";
                    desc = "Where the old tracks still run, distances fold to nothing";
                    break;
                case RealmId.Verra:
                    kicker = isFirstSanctumDiscovery ? "A DEVOTED" : "CARRYING THE";
                    titleRich = "<size=122%>T</size>URTLEBACK <size=122%>R</size>OSARY";
                    desc = "Perhaps the Chapel remembers older vows";
                    break;
                case RealmId.ArchAries:
                    kicker = isFirstSanctumDiscovery ? "A BRASS-PUNCHED" : "CARRYING THE";
                    titleRich = "<size=122%>L</size>OYALTY <size=122%>C</size>ARD";
                    desc = "Honor seven dealings in the Shops, and the eighth is forgiven";
                    break;
                case RealmId.Eraja:
                    kicker = isFirstSanctumDiscovery ? "AN ERAJAN" : "CARRYING THE";
                    titleRich = "<size=122%>A</size>LARM <size=122%>C</size>LOCK";
                    desc = "In the stillness of any Bedroom, borrow an hour's rest";
                    break;
                case RealmId.Corarica:
                    kicker = isFirstSanctumDiscovery ? "A SNOWBOUND" : "CARRYING THE";
                    titleRich = "<size=122%>P</size>ERMAFROST <size=122%>C</size>HARTER";
                    desc = "Stamp a drafted room upon the Blueprint to hold it in frost until tomorrow";
                    break;
                case RealmId.FennAries:
                    kicker = isFirstSanctumDiscovery ? "A CRIMSON" : "CARRYING THE";
                    titleRich = "<size=122%>E</size>VIDENCE <size=122%>F</size>OLDER";
                    desc = "Impound a single floorplan while drafting for when it is needed most";
                    break;
                case RealmId.Nuance:
                    kicker = isFirstSanctumDiscovery ? "A FOLDED SILK" : "CARRYING THE";
                    titleRich = "<size=122%>P</size>ARAGLIDER";
                    desc = "Choose a drafted room upon the Blueprint and descend without a step";
                    break;
                case RealmId.MoraJai:
                    kicker = isFirstSanctumDiscovery ? "A FOUR-PANED" : "CARRYING THE";
                    titleRich = "<size=122%>M</size>ORA-<size=122%>J</size>AI <size=122%>C</size>HARM";
                    desc = "When all four corners of the house agree, its secret awakens";
                    break;
                default:
                    var meta = SigilManager.MetaOf(realm);
                    kicker = "A TRAVEL MEMENTO";
                    titleRich = (meta.AbilityTitle ?? realm.ToString()).ToUpperInvariant();
                    desc = meta.Aspects ?? "";
                    break;
            }
        }
    }
}
