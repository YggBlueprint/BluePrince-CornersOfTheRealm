#!/usr/bin/env python3
"""
build_paks.py - Build, verify, and deploy .pak asset archives for Blue Prince Expansion.

Packages all expansion UI art, 3D props, outdoor/underground zones, custom rooms, and
ending cinematics into standard ZIP-based `.pak` archives under `CornersOfTheRealm/dist/paks/`:
  - expansion_ui.pak
  - expansion_props.pak
  - zone_reddington.pak
  - zone_belvedere.pak
  - zone_west_spring_cistern.pak
  - expansion_rooms.pak
  - expansion_videos.pak

Already-compressed images (.png/.jpg) are stored with ZIP_STORED for instant seeks;
text/binary geometry (.obj/.bin/.mtl/.json) is compressed with ZIP_DEFLATED.

Usage:
  python CornersOfTheRealm/tools/build_paks.py --verify
  python CornersOfTheRealm/tools/build_paks.py --force --verify
  python CornersOfTheRealm/tools/build_paks.py --only expansion_rooms --verify
"""

from __future__ import annotations

import argparse
import glob
import hashlib
import json
import os
import re
import shutil
import sys
import zipfile
from pathlib import Path
from typing import Dict, List, Optional, Sequence, Set, Tuple

TOOLS_DIR = Path(__file__).resolve().parent
EXPANSION_DIR = TOOLS_DIR.parent.resolve()
REPO_ROOT = EXPANSION_DIR.parent.resolve()
DEFAULT_OUT_DIR = EXPANSION_DIR / "dist" / "paks"
DEFAULT_GAME_DIR = r"C:\Program Files (x86)\Steam\steamapps\common\Blue Prince"

STORED_EXTENSIONS: Set[str] = {".png", ".jpg", ".jpeg", ".ogg", ".mp3", ".mp4"}

# Fixed ZIP timestamp for deterministic archive builds
FIXED_ZIP_DATE = (2026, 1, 1, 0, 0, 0)

# ==============================================================================
# ALPHA RELEASE EXCLUSION — RE-ENABLE ONCE ORINDIAN RUINS B2 IS READY
# ==============================================================================
# While the B2 Orindian Ruins castle draft is boarded up as WIP in Alpha Release
# builds (`#if RELEASE`), exclude the 7 non-Effigy-Chamber, non-Sunken-Aqueduct
# B2 room packages (and their `orindia_cards/` floorplan PNGs) from Release .pak
# archives. `EffigyChamber` and `SunkenAqueduct` remain included so their Estate
# Found Floorplan rewards (Belvedere & West Spring Cistern) keep all assets.
# To re-enable for full release: clear both collections below (or drop
# `--alpha-release` in `CornersOfTheRealm/scripts/build-release.ps1`).
ALPHA_EXCLUDED_B2_ROOMS: Set[str] = {
    "KingsChamber",
    "OrindianVestibule",
    "RoyalCrypt",
    "SolitaryConfinement",
    "TheCells",
    "TheOubliette",
    "TorchGallery",
}
ALPHA_EXCLUDED_ORINDIA_CARD_PREFIXES: Tuple[str, ...] = (
    "kings_chamber-",
    "orindian_vestibule-",
    "royal_crypt-",
    "solitary_confinement-",
    "the_cells-",
    "the_oubliette-",
    "torch_gallery-",
)
ALPHA_EXCLUDED_VIDEOS: Set[str] = {
    "ending_effigy.mp4",
    "ending_marigold_noir.mp4",
}
ALPHA_EXCLUDED_EPILOGUE_CARDS: Set[str] = {
    "epilogue_effigy.png",
    "epilogue_marigold.png",
}


def _glob_files(base_dir: Path, patterns: Sequence[str]) -> List[Path]:
    found: List[Path] = []
    seen: Set[str] = set()
    for pat in patterns:
        full_pat = str(base_dir / pat)
        for match in sorted(glob.glob(full_pat)):
            p = Path(match)
            if p.is_file():
                key = str(p.resolve()).lower()
                if key not in seen:
                    seen.add(key)
                    found.append(p)
    return found


def _collect_room_entries(excluded_rooms: Optional[Set[str]] = None) -> List[Tuple[str, Path]]:
    """Collect runtime files for every valid custom room under CornersOfTheRealm/rooms/."""
    rooms_root = EXPANSION_DIR / "rooms"
    entries: List[Tuple[str, Path]] = []
    if not rooms_root.is_dir():
        return entries

    excluded_low = {r.lower() for r in (excluded_rooms or set())}

    for room_dir in sorted(rooms_root.iterdir(), key=lambda p: p.name.lower()):
        if not room_dir.is_dir():
            continue
        if room_dir.name.lower() in excluded_low:
            continue
        rj_path = room_dir / "room.json"
        if not rj_path.is_file():
            continue

        slug = room_dir.name

        try:
            rj = json.loads(rj_path.read_text(encoding="utf-8"))
        except Exception as exc:
            print(f"[build_paks] WARNING: Failed parsing {rj_path}: {exc}", file=sys.stderr)
            continue

        prefix = f"rooms/{slug}/"
        added_rel: Set[str] = set()

        def add_file(src: Path, rel_posix: str) -> None:
            norm = rel_posix.replace("\\", "/").lstrip("./")
            key = norm.lower()
            if key in added_rel or not src.is_file():
                return
            added_rel.add(key)
            entries.append((prefix + norm, src))

        add_file(rj_path, "room.json")

        for sub in ("cards", "models", "textures"):
            sub_dir = room_dir / sub
            if not sub_dir.is_dir():
                continue
            for f in sorted(sub_dir.rglob("*")):
                if f.is_file():
                    rel = f.relative_to(room_dir).as_posix()
                    add_file(f, rel)

        # Include any extra relative paths referenced in room.json outside cards/models/textures
        extra_rels: List[str] = []
        if isinstance(rj.get("card"), str):
            extra_rels.append(rj["card"])
        if isinstance(rj.get("cards"), dict):
            extra_rels.extend(v for v in rj["cards"].values() if isinstance(v, str))
        for upg in rj.get("upgrades") or []:
            if not isinstance(upg, dict):
                continue
            if isinstance(upg.get("card"), str):
                extra_rels.append(upg["card"])
            if isinstance(upg.get("cards"), dict):
                extra_rels.extend(v for v in upg["cards"].values() if isinstance(v, str))
        model = rj.get("model") or {}
        if isinstance(model, dict):
            for part in model.get("parts") or []:
                if isinstance(part, dict) and isinstance(part.get("obj"), str):
                    extra_rels.append(part["obj"])
            for tspec in (model.get("textures") or {}).values():
                if isinstance(tspec, dict) and isinstance(tspec.get("image"), str):
                    extra_rels.append(tspec["image"])

        for rel in extra_rels:
            norm = rel.replace("\\", "/").lstrip("./")
            src = room_dir / norm
            if src.is_file():
                add_file(src, norm)

    return entries


def _collect_video_entries(alpha_release: bool = False) -> List[Tuple[str, Path]]:
    """Collect active ending cinematic .mp4 files referenced by EpilogueDraftController.cs."""
    videos_dir = EXPANSION_DIR / "Cinematics" / "Videos"
    if not videos_dir.is_dir():
        return []

    epilogue_cs = EXPANSION_DIR / "SigilExpansion" / "src" / "Powers" / "EpilogueDraftController.cs"
    required_names: List[str] = []
    if epilogue_cs.is_file():
        text = epilogue_cs.read_text(encoding="utf-8", errors="ignore")
        for m in re.finditer(r'const\s+string\s+Video\w*\s*=\s*"([^"]+\.mp4)"', text):
            vname = m.group(1)
            if vname not in required_names:
                required_names.append(vname)

    if not required_names:
        required_names = [p.name for p in sorted(videos_dir.glob("*.mp4"))]

    excluded_low = {v.lower() for v in ALPHA_EXCLUDED_VIDEOS} if alpha_release else set()
    entries: List[Tuple[str, Path]] = []
    for vname in required_names:
        if vname.lower() in excluded_low:
            continue
        vpath = videos_dir / vname
        if vpath.is_file():
            entries.append((f"videos/{vname}", vpath))
    return entries


def build_pak_specs(alpha_release: bool = False, include_videos: bool = True) -> Dict[str, dict]:
    """Return all .pak archive definitions: name -> {aliases, entries[(arcname, Path)]}."""
    specs: Dict[str, dict] = {}

    def add_group(
        pak_name: str,
        aliases: Dict[str, str],
        groups: Sequence[Tuple[str, Path, Sequence[str]]],
    ) -> None:
        entries: List[Tuple[str, Path]] = []
        seen_arc: Set[str] = set()
        for arc_prefix, src_dir, patterns in groups:
            for src in _glob_files(src_dir, patterns):
                if (
                    alpha_release
                    and arc_prefix == "orindia_cards/"
                    and src.name.lower().startswith(ALPHA_EXCLUDED_ORINDIA_CARD_PREFIXES)
                ):
                    continue
                if (
                    alpha_release
                    and arc_prefix == "epilogue_cards/"
                    and src.name.lower() in ALPHA_EXCLUDED_EPILOGUE_CARDS
                ):
                    continue
                arc = f"{arc_prefix}{src.name}"
                if arc.lower() not in seen_arc:
                    seen_arc.add(arc.lower())
                    entries.append((arc, src))
        specs[pak_name] = {"aliases": aliases, "entries": entries}

    add_group(
        "expansion_ui.pak",
        aliases={
            "BluePrinceExpansion.Mementos.": "mementos/",
            "BluePrinceExpansion.Paraglider.": "paraglider/",
            "BluePrinceExpansion.OrindiaCards.": "orindia_cards/",
            "BluePrinceExpansion.ShopUpgradeCards.": "shop_upgrade_cards/",
            "BluePrinceExpansion.GraftOuterCards.": "graft_outer_cards/",
            "BluePrinceExpansion.EpilogueCards.": "epilogue_cards/",
            "BluePrinceExpansion.InventoryIcons.": "inventory_icons/",
            "BluePrinceExpansion.PermanentUnlocks.": "permanent_unlocks/",
        },
        groups=[
            ("mementos/", EXPANSION_DIR / "assets" / "mementos" / "final", ["*.png"]),
            ("paraglider/", EXPANSION_DIR / "assets" / "paraglider" / "final", ["*.png"]),
            ("orindia_cards/", EXPANSION_DIR / "assets" / "orindia_cards", ["*.png"]),
            ("shop_upgrade_cards/", EXPANSION_DIR / "assets" / "shop_upgrade_cards", ["*.png"]),
            ("graft_outer_cards/", EXPANSION_DIR / "assets" / "graft_outer_cards", ["*.png"]),
            ("epilogue_cards/", EXPANSION_DIR / "assets" / "epilogue_cards", ["*.png"]),
            ("inventory_icons/", EXPANSION_DIR / "assets" / "inventory_icons", ["*.png"]),
            ("permanent_unlocks/", EXPANSION_DIR / "assets" / "permanent_unlocks" / "final", ["*.png"]),
        ],
    )

    add_group(
        "expansion_props.pak",
        aliases={
            "BluePrinceExpansion.Props.": "props/",
        },
        groups=[
            ("props/", EXPANSION_DIR / "assets" / "props", ["*.obj", "*.png", "*.manifest.json"]),
        ],
    )

    add_group(
        "zone_reddington.pak",
        aliases={
            "BluePrinceExpansion.Reddington.Models.": "reddington/models/",
            "BluePrinceExpansion.Reddington.Textures.": "reddington/textures/",
        },
        groups=[
            ("reddington/models/", EXPANSION_DIR / "zones" / "reddington" / "models", ["*.obj", "*.mtl", "*.manifest.json"]),
            (
                "reddington/textures/",
                EXPANSION_DIR / "zones" / "reddington" / "models" / "textures",
                ["*.png"],
            ),
        ],
    )

    add_group(
        "zone_belvedere.pak",
        aliases={
            "BluePrinceExpansion.Belvedere.Models.": "belvedere/models/",
            "BluePrinceExpansion.Belvedere.Textures.": "belvedere/textures/",
        },
        groups=[
            ("belvedere/models/", EXPANSION_DIR / "rooms" / "Belvedere" / "models", ["*.obj", "*.manifest.json"]),
            ("belvedere/textures/", EXPANSION_DIR / "rooms" / "Belvedere" / "textures", ["*.png"]),
        ],
    )

    add_group(
        "zone_west_spring_cistern.pak",
        aliases={
            "BluePrinceExpansion.WestSpringCistern.Models.": "west_spring_cistern/models/",
            "BluePrinceExpansion.WestSpringCistern.Textures.": "west_spring_cistern/textures/",
        },
        groups=[
            ("west_spring_cistern/models/", EXPANSION_DIR / "zones" / "west_spring_cistern" / "models", ["*.obj"]),
            ("west_spring_cistern/textures/", EXPANSION_DIR / "zones" / "west_spring_cistern" / "textures", ["*.png"]),
        ],
    )

    specs["expansion_rooms.pak"] = {
        "aliases": {},
        "entries": _collect_room_entries(
            excluded_rooms=ALPHA_EXCLUDED_B2_ROOMS if alpha_release else None
        ),
    }

    if include_videos:
        specs["expansion_videos.pak"] = {
            "aliases": {
                "BluePrinceCinematics.Videos.": "videos/",
            },
            "entries": _collect_video_entries(alpha_release=alpha_release),
        }

    return specs


def compute_pak_fingerprint(pak_name: str, aliases: Dict[str, str], entries: Sequence[Tuple[str, Path]]) -> str:
    h = hashlib.sha256()
    h.update(pak_name.encode("utf-8"))
    h.update(json.dumps(aliases, sort_keys=True).encode("utf-8"))
    for arcname, src in entries:
        st = src.stat()
        h.update(f"{arcname}|{st.st_size}|{st.st_mtime_ns}\n".encode("utf-8"))
    return h.hexdigest()


def write_pak(out_path: Path, pak_name: str, aliases: Dict[str, str], entries: Sequence[Tuple[str, Path]]) -> Tuple[int, int]:
    out_path.parent.mkdir(parents=True, exist_ok=True)
    tmp_path = out_path.with_suffix(".pak.tmp")

    manifest_bytes = json.dumps(
        {
            "format": 1,
            "name": pak_name,
            "prefixAliases": aliases,
        },
        indent=2,
        sort_keys=True,
    ).encode("utf-8")

    raw_total = len(manifest_bytes)
    with zipfile.ZipFile(tmp_path, mode="w", compression=zipfile.ZIP_DEFLATED, compresslevel=6) as zf:
        zi = zipfile.ZipInfo("pak.json", date_time=FIXED_ZIP_DATE)
        zi.compress_type = zipfile.ZIP_DEFLATED
        zf.writestr(zi, manifest_bytes)

        for arcname, src in entries:
            data = src.read_bytes()
            raw_total += len(data)
            ext = src.suffix.lower()
            comp = zipfile.ZIP_STORED if ext in STORED_EXTENSIONS else zipfile.ZIP_DEFLATED
            info = zipfile.ZipInfo(arcname, date_time=FIXED_ZIP_DATE)
            info.compress_type = comp
            zf.writestr(info, data)

    os.replace(tmp_path, out_path)
    return raw_total, out_path.stat().st_size


def verify_paks(out_dir: Path, specs: Dict[str, dict]) -> List[str]:
    """Cross-check built .pak archives against C# resource references and room.json manifests."""
    errors: List[str] = []
    all_entries: Set[str] = set()
    aliases: List[Tuple[str, str]] = []

    for pak_name in specs:
        pak_path = out_dir / pak_name
        if not pak_path.is_file():
            errors.append(f"Missing built pak: {pak_path}")
            continue
        with zipfile.ZipFile(pak_path, "r") as zf:
            names = set(zf.namelist())
            if "pak.json" not in names:
                errors.append(f"{pak_name} missing pak.json manifest")
            else:
                manifest = json.loads(zf.read("pak.json").decode("utf-8"))
                for k, v in (manifest.get("prefixAliases") or {}).items():
                    aliases.append((k, v))
            for n in names:
                if n != "pak.json":
                    all_entries.add(n.lower())

    aliases.sort(key=lambda kv: len(kv[0]), reverse=True)

    def resolves(logical_key: str) -> bool:
        low = logical_key.replace("\\", "/").lower()
        if low in all_entries:
            return True
        for lpref, ppref in aliases:
            if logical_key.lower().startswith(lpref.lower()):
                cand = (ppref + logical_key[len(lpref):]).replace("\\", "/").lower()
                if cand in all_entries:
                    return True
        return False

    # 1. Verify every explicit BluePrinceExpansion.<Group>.<file.ext> literal in C# resolves
    res_lit_re = re.compile(
        r'"(BluePrinceExpansion\.(?:Mementos|Paraglider|OrindiaCards|ShopUpgradeCards|GraftOuterCards|Cards|InventoryIcons|PermanentUnlocks|Props|Belvedere\.Models|Belvedere\.Textures|Reddington\.Models|Reddington\.Textures|WestSpringCistern\.Models|WestSpringCistern\.Textures)\.[^"{}\s]+\.(?:png|jpg|obj|mtl|json))"'
    )
    cs_root = EXPANSION_DIR / "SigilExpansion" / "src"
    checked_refs: Set[str] = set()
    for cs_file in sorted(cs_root.rglob("*.cs")):
        text = cs_file.read_text(encoding="utf-8", errors="ignore")
        for m in res_lit_re.finditer(text):
            key = m.group(1)
            checked_refs.add(key)
            if not resolves(key):
                rel_cs = cs_file.relative_to(REPO_ROOT)
                errors.append(f"Unresolved C# asset literal '{key}' in {rel_cs}")

    # 2. Verify every room.json inside expansion_rooms.pak has all referenced cards/models/textures
    rooms_pak = out_dir / "expansion_rooms.pak"
    if rooms_pak.is_file():
        with zipfile.ZipFile(rooms_pak, "r") as zf:
            pak_names_low = {n.lower() for n in zf.namelist()}
            room_manifests = sorted(n for n in zf.namelist() if n.lower().startswith("rooms/") and n.lower().endswith("/room.json"))
            for rm in room_manifests:
                prefix = rm[:-len("room.json")]
                rj = json.loads(zf.read(rm).decode("utf-8"))
                refs: List[str] = []
                if isinstance(rj.get("card"), str):
                    refs.append(rj["card"])
                if isinstance(rj.get("cards"), dict):
                    refs.extend(v for v in rj["cards"].values() if isinstance(v, str))
                for upg in rj.get("upgrades") or []:
                    if not isinstance(upg, dict):
                        continue
                    if isinstance(upg.get("card"), str):
                        refs.append(upg["card"])
                    if isinstance(upg.get("cards"), dict):
                        refs.extend(v for v in upg["cards"].values() if isinstance(v, str))
                model = rj.get("model") or {}
                if isinstance(model, dict):
                    for part in model.get("parts") or []:
                        if isinstance(part, dict) and isinstance(part.get("obj"), str):
                            refs.append(part["obj"])
                    for tspec in (model.get("textures") or {}).values():
                        if isinstance(tspec, dict) and isinstance(tspec.get("image"), str):
                            refs.append(tspec["image"])
                for rel in refs:
                    norm = (prefix + rel.replace("\\", "/").lstrip("./")).lower()
                    if norm not in pak_names_low:
                        errors.append(f"Missing room asset '{norm}' referenced by {rm}")

    # 3. Verify every required ending .mp4 exists in expansion_videos.pak (when included)
    if "expansion_videos.pak" in specs:
        for arcname, src in specs["expansion_videos.pak"]["entries"]:
            if arcname.lower() not in all_entries:
                errors.append(f"Missing video entry '{arcname}' (from {src}) in expansion_videos.pak")
        if not specs["expansion_videos.pak"]["entries"]:
            errors.append("expansion_videos.pak has 0 video entries (expected ending_base.mp4).")

    if not errors:
        print(
            f"[build_paks] VERIFY PASS: {len(all_entries)} pak entries, "
            f"{len(checked_refs)} explicit C# asset literals resolved, all room manifests complete."
        )
    return errors


def deploy_paks(out_dir: Path, game_dir: Path, pak_names: Sequence[str], clean_loose_rooms: bool = False) -> List[str]:
    dst_dir = game_dir / "Mods" / "CornersOfTheRealm" / "paks"
    dst_dir.mkdir(parents=True, exist_ok=True)
    copied: List[str] = []

    # Clean up legacy Mods/BluePrinceExpansion/paks/*.pak so stale paks are never double-mounted
    legacy_paks_dir = game_dir / "Mods" / "BluePrinceExpansion" / "paks"
    if legacy_paks_dir.is_dir():
        for stale in legacy_paks_dir.glob("*.pak"):
            try:
                stale.unlink()
            except OSError:
                pass
        try:
            if not any(legacy_paks_dir.iterdir()):
                legacy_paks_dir.rmdir()
            legacy_root = game_dir / "Mods" / "BluePrinceExpansion"
            if legacy_root.is_dir() and not any(legacy_root.iterdir()):
                legacy_root.rmdir()
        except OSError:
            pass

    expected = set(pak_names)
    for pak_name in pak_names:
        src = out_dir / pak_name
        if not src.is_file():
            raise FileNotFoundError(f"Built pak not found: {src}")
        dst = dst_dir / pak_name
        # Copy if missing or size/mtime differs
        needs_copy = True
        if dst.is_file():
            s_st, d_st = src.stat(), dst.stat()
            if s_st.st_size == d_st.st_size and abs(s_st.st_mtime - d_st.st_mtime) < 1.0:
                needs_copy = False
        if needs_copy:
            shutil.copy2(src, dst)
            copied.append(f"{pak_name} ({src.stat().st_size / (1024 * 1024):.2f} MB)")

    # Remove stale expansion paks no longer in the spec
    for existing in dst_dir.glob("*.pak"):
        if existing.name not in expected:
            existing.unlink()

    if clean_loose_rooms:
        loose_rooms = game_dir / "Mods" / "BluePrinceRooms" / "rooms"
        if loose_rooms.is_dir():
            for child in list(loose_rooms.iterdir()):
                if child.is_dir():
                    shutil.rmtree(child)
            print(f"[build_paks] Cleaned loose room folders under {loose_rooms} (now served from expansion_rooms.pak).")

    return copied


def main() -> int:
    ap = argparse.ArgumentParser(description="Build, verify, and deploy Blue Prince Expansion .pak archives.")
    ap.add_argument("--out-dir", type=Path, default=DEFAULT_OUT_DIR, help="Output directory for built .pak files.")
    ap.add_argument("--only", default="", help="Optional comma-separated pak names (with or without .pak) to build.")
    ap.add_argument("--force", action="store_true", help="Rebuild paks even if source files have not changed.")
    ap.add_argument("--verify", action="store_true", help="Cross-check built paks against C# references and room.json manifests.")
    ap.add_argument("--deploy", action="store_true", help="Copy built .pak files to <game-dir>/Mods/CornersOfTheRealm/paks/.")
    ap.add_argument("--clean-loose-rooms", action="store_true", help="When deploying, remove loose room folders under Mods/BluePrinceRooms/rooms/.")
    ap.add_argument("--game-dir", type=Path, default=Path(DEFAULT_GAME_DIR), help="Blue Prince Steam install directory.")
    ap.add_argument(
        "--alpha-release",
        action="store_true",
        help="Exclude the 7 non-Effigy/non-Aqueduct B2 Orindian Ruins rooms, their cards, and B2 ending videos for Alpha Release builds.",
    )
    ap.add_argument(
        "--no-videos",
        action="store_true",
        help="Skip building expansion_videos.pak.",
    )
    args = ap.parse_args()

    if args.alpha_release:
        print(
            "[build_paks] ALPHA RELEASE MODE: excluding 7 B2 Orindian Ruins rooms "
            f"({', '.join(sorted(ALPHA_EXCLUDED_B2_ROOMS))}), their orindia_cards/ PNGs, "
            f"and B2 ending videos ({', '.join(sorted(ALPHA_EXCLUDED_VIDEOS))}) "
            "(re-enable once Orindian Ruins B2 is ready)."
        )

    specs = build_pak_specs(alpha_release=args.alpha_release, include_videos=not args.no_videos)
    only_tokens = {t.strip().lower() for t in args.only.split(",") if t.strip()}

    state_path = args.out_dir / ".pak_state.json"
    prev_state: Dict[str, str] = {}
    if state_path.is_file():
        try:
            prev_state = json.loads(state_path.read_text(encoding="utf-8"))
        except Exception:
            prev_state = {}

    new_state = dict(prev_state)
    rebuilt_count = 0
    total_raw = 0
    total_pak = 0

    for pak_name, spec in specs.items():
        if only_tokens and pak_name.lower() not in only_tokens and pak_name[:-4].lower() not in only_tokens:
            continue

        entries: List[Tuple[str, Path]] = spec["entries"]
        aliases: Dict[str, str] = spec["aliases"]
        out_path = args.out_dir / pak_name
        fp = compute_pak_fingerprint(pak_name, aliases, entries)

        if not args.force and out_path.is_file() and prev_state.get(pak_name) == fp:
            pak_sz = out_path.stat().st_size
            total_pak += pak_sz
            print(f"[build_paks] up-to-date: {pak_name} ({len(entries)} files, {pak_sz / (1024 * 1024):.2f} MB)")
            continue

        raw_sz, pak_sz = write_pak(out_path, pak_name, aliases, entries)
        new_state[pak_name] = fp
        rebuilt_count += 1
        total_raw += raw_sz
        total_pak += pak_sz
        ratio = (100.0 * pak_sz / raw_sz) if raw_sz > 0 else 100.0
        print(
            f"[build_paks] built: {pak_name} ({len(entries)} files, "
            f"{raw_sz / (1024 * 1024):.2f} MB -> {pak_sz / (1024 * 1024):.2f} MB, {ratio:.0f}%)"
        )

    args.out_dir.mkdir(parents=True, exist_ok=True)
    state_path.write_text(json.dumps(new_state, indent=2, sort_keys=True), encoding="utf-8")

    print(
        f"[build_paks] Done: {rebuilt_count} rebuilt, {len(specs)} total pak(s) in {args.out_dir} "
        f"({total_pak / (1024 * 1024):.2f} MB total)."
    )

    if args.verify:
        errors = verify_paks(args.out_dir, specs)
        if errors:
            for e in errors:
                print(f"[build_paks] ERROR: {e}", file=sys.stderr)
            return 1

    if args.deploy:
        copied = deploy_paks(args.out_dir, args.game_dir, list(specs.keys()), clean_loose_rooms=args.clean_loose_rooms)
        if copied:
            print(f"[build_paks] Deployed {len(copied)} pak(s): {', '.join(copied)}")
        else:
            print("[build_paks] All deployed .pak files already up-to-date.")

    return 0


if __name__ == "__main__":
    sys.exit(main())
