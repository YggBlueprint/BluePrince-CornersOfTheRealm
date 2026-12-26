# Blue Prince: Corners of the Realm (Public Beta)

A fan-and-AI-made unofficial expansion for **Blue Prince**. A fresh save file is recommended.

IMPORTANT NOTE: only supports Mouse + Keyboard at the moment. With a Controller you won't be able to interact with any of the expansion's content. This will be fixed in a future version.

> **SPOILERS:** The source code, 3D models, textures, and asset filenames in this repository make no effort to hide puzzles, secrets, or endings—for either vanilla **Blue Prince** or **Corners of the Realm**. Do not browse the source if you want to avoid spoilers.

> **Framework Attribution:** Room-injection mechanics, shader/UV2 surface mapping, and procedural modeling conventions are inspired by and adapted for **MelonLoader (.NET 6 IL2CPP)** from the MIT-licensed [ModHolly](https://github.com/nf807942/ModHolly-Blue-Prince-Modding-Framework) framework.

> **Quick-Save:** Mod is also available as a standalone download on [GitHub](https://github.com/YggBlueprint/BluePrince-QuickSave) and is bundled in the expansion release for convenience.

> **AI Disclaimer:** Vibe-coded with Gemini Neon.

---

## Feature Set

### Base game improvements:
* Added a menu option to save in the middle of the day without losing progress. That’s right, you can now start playing Blue Prince 20 minutes before bedtime and not be sleep deprived tomorrow :)
* Added a coffee machine to the entrance hall after solving a puzzle that should be simple for returning players; it can be used to increase the game speed by up to 2x
* Added increasing hints to an oft-maligned art-related room (one more after each draft) to make a frustrating puzzle a little easier
* Added an (expansion-unlockable) way to more easily switch between chess powers.
* Added a letter to an end-game special parlor box, pointing the player to the base game's deepest layer
* Added a letter to said deepest layer's conclusion - which points to a new puzzle (involving expansion elements) tying together some of the layer’s loose ends and leading to a new ending - and a very exciting new ability.

### Corners of the Realm expansion content (SPOILERS):
* 8 travel mementos with unique abilities. Acquired throughout the base game's second layer, the travel mementos are an exciting reward for the player’s efforts - and improve agency in tackling the game's harder challenges.
* A new area: the East Garden. While its thorny arch is visible and tantalizing from the very start of the game, gaining access to it will be a challenge for later in the game. What secrets are hidden in its hedge maze?
* A new secret area: the Belvedere. Hidden and inaccessible behind room 46, a path will show itself to only the most creative drafters.
* A new secret area: Reddington. Explore an eerily empty town, sightsee famous landmarks and perhaps even discover the brand-new wares in its secret shop.
* 14 drafting challenges, with varied difficulties and exciting rewards. These will be found and unlocked throughout the later parts of the game.
* Several new permanent unlocks, including one closing a baffling loose end from the base game.
* A few new puzzles, although none as deep or complex as the base game’s.
* 5 new items found throughout the expansion
* 2 new rooms with their own secrets
* 20+ new room upgrades

### Not included in the beta but will be present in the official 1.0 release
* A new secret area - accessible but not interactive in the beta. This new area will be the expansion's capstone challenge and provide a conclusion to the new story beats introduced in the expansion.
* 10+ new rooms which will push your puzzle-solving to its limit
* Improvements to the ending cinematic (I’m bad at cinematography and keep running out of tokens trying to make it decent)
* Another new ending
* Performance improvements (I haven’t run into performance issues, but I have a decent PC so I’ll need feedback on where things slow down)
* More polish and less bugs
* Better music and sound integration
Revised writing (the beta has directionally correct text, but it's still a rough draft)

---

## Installation

1. Install [MelonLoader](https://melonwiki.xyz/) for **Blue Prince** and launch the game once so MelonLoader generates `MelonLoader/Il2CppAssemblies/`.
2. Download the latest release ZIP from the **Releases** page.
3. Extract the ZIP directly into your Blue Prince game folder (typically `C:\Program Files (x86)\Steam\steamapps\common\Blue Prince`) so that the files land under `Mods/`:
   - `Mods/YggBp-Framework.dll`
   - `Mods/YggBp-Rooms.dll`
   - `Mods/YggBp-CornersOfTheRealm.dll`
   - `Mods/YggBp-QuickSave.dll` *(bundled in the release ZIP for mid-day saving)*
   - `Mods/CornersOfTheRealm/paks/*.pak`
4. Launch the game. You should see a clear "Corners of the Realm" label on the main menu.

---

## Repository Structure

| Directory | Output | Role |
|---|---|---|
| `Framework/` | `YggBp-Framework.dll` | Game-generic, IL2CPP-safe runtime SDK (`ModHostController`, `GameSceneCache`, `WorldInteractionService`, `CursorArbitrator`, `PakAssetStore`, `MeshAssetService`, `BequestMaterialLibrary`, `PlayerControlService`, `SafeTeleportService`, `VoidSafetyNet`, `PlayerInventoryService`, `SlotSaveStore`, `ZoneRegionRegistry`, and embedded `/VIDEO CAM` + `CutsceneDirector` cinematics playback). |
| `RoomFramework/` | `YggBp-Rooms.dll` | Custom room package loader, drafting pool hooks, upgrade variants, and `RoomLogicApi`. |
| `SigilExpansion/` | `YggBp-CornersOfTheRealm.dll` | Expansion content, puzzles, items, permanent unlocks, world zones, and custom room controllers. Loads art, models, and rooms lazily from `.pak` archives via `PakAssetStore`. |
| `Cinematics/Videos/` | `dist/release_paks/expansion_videos.pak` | Pre-rendered ending `.mp4` cinematics packed into `expansion_videos.pak` and played on `/VIDEO CAM`. |
| `assets/`, `rooms/`, `zones/` | `dist/release_paks/*.pak` | Runtime 2D/3D assets, room manifests, and world zone models packed into `.pak` archives by `tools/build_paks.py`. |
| `scripts/` & `tools/` | Release ZIP | `scripts/build-release.ps1` and `tools/build_paks.py` for standalone Release builds and archive packaging. |

---

## Building From Source

### Prerequisites
- Windows with **Blue Prince** installed and **MelonLoader** initialized at least once (so `MelonLoader/net6/` and `MelonLoader/Il2CppAssemblies/` exist).
- **.NET 6+ SDK** (`dotnet` on `PATH`).
- **Python 3.9+** (`python` on `PATH`, stdlib only — no pip packages required).

### Build a Full Release ZIP

From the repository root:

```powershell
powershell -ExecutionPolicy Bypass -File scripts/build-release.ps1
```

If Blue Prince is installed outside the default Steam path (`C:\Program Files (x86)\Steam\steamapps\common\Blue Prince`), pass `-GameDir`:

```powershell
powershell -ExecutionPolicy Bypass -File scripts/build-release.ps1 -GameDir "D:\SteamLibrary\steamapps\common\Blue Prince"
```

Outputs are written to `dist/`:
- `dist/release/*.dll` — the 3 compiled Release DLLs (with debug tools stripped and no `.pdb` files)
- `dist/release_paks/*.pak` — verified `.pak` asset archives
- `dist/CornersOfTheRealm-v<version>.zip` — ready-to-extract archive rooted at `Mods/`

Optional flags for `scripts/build-release.ps1`:
- `-Version <x.y>` — override the ZIP filename version
- `-QuickSaveDll <path>` — compile with `HAS_QUICKSAVE` support and bundle `YggBp-QuickSave.dll` into the Release ZIP
- `-NoVideos` — omit `expansion_videos.pak` from the Release ZIP
- `-SkipPaks` — reuse previously built `.pak` archives in `dist/release_paks/`
- `-NoRestore` — skip NuGet restore on repeat builds

### Rebuild & Verify `.pak` Archives Only

```powershell
python tools/build_paks.py --alpha-release --out-dir dist/release_paks --verify
```

### Build Individual Projects

```powershell
dotnet build Framework/BluePrinceFramework.csproj -c Release -p:SkipDeploy=true
dotnet build RoomFramework/BluePrinceRooms.csproj -c Release -p:SkipDeploy=true
dotnet build SigilExpansion/BluePrinceExpansion.csproj -c Release -p:SkipDeploy=true
```

*(Pass `-p:GameDir="D:\Path\To\Blue Prince"` if using a custom install location. Omit `-p:SkipDeploy=true` to copy built DLLs straight into `$(GameDir)\Mods\`.)*

---

## License

MIT — see [LICENSE](LICENSE).
