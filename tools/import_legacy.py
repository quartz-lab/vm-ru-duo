"""Migrate the audited VM-RU Duo archive and Gale's reference install into the source lock."""

import argparse
from collections import defaultdict
import hashlib
import io
import json
import os
from pathlib import Path
import re
import sqlite3
import zipfile

from pack_release import PACK, digest, file_hash, save, settings


ORIGINALS = {"Быстрые порталы": "OdinPlus-QuickTeleport-2.1.0", "Подзорная труба": "Advize-Spyglass-3.2.0"}
TRANSLATIONS = {
    "tolmach-AzuCraftyBoxes.json", "tolmach-More_World_Locations_AIO.json",
    "tolmach-PlantEasily.json", "tolmach-XPortal.json", "xportal-translations-russian.json",
}


def put(root, path, data):
    dest = root / path
    dest.parent.mkdir(parents=True, exist_ok=True)
    dest.write_bytes(data)


def upstream_url(package, backend):
    owner, name, version = package.rsplit("-", 2)
    if backend == "Hexium":
        return f"https://cdn.hexium.gg/uploads/{owner}/{name}/{version}.zip"
    return f"https://thunderstore.io/package/download/{owner}/{name}/{version}/"


def upstream_file(path, owner, entry, sha):
    return dict(path=path, package=owner, entry=entry, sha256=sha)


def check_sensitive(data, name):
    if Path(name).suffix.lower() not in {".cfg", ".txt", ".json", ".yml", ".yaml", ".loc"}:
        return
    for match in re.finditer(r"(?im)^[ \t]*(password|auth[_ -]?token|access[_ -]?token|client[_ -]?secret|"
                             r"webhook[_ -]?url|api[_ -]?key)[ \t]*[:=][ \t]*(\S[^\r\n]*)",
                             data.decode("utf-8-sig")):
        if match[2].strip() not in {'""', "''", 'false', 'true'}:
            raise ValueError(f"Проверьте конфиденциальное значение в {name}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--archive", required=True, type=Path)
    parser.add_argument("--native-profile", required=True, type=Path)
    parser.add_argument("--upstream", required=True, type=Path)
    parser.add_argument("--compiled", required=True, type=Path)
    args = parser.parse_args()
    overlay = PACK / "overlay"
    with zipfile.ZipFile(args.archive) as source:
        profile_lock = json.loads(source.read("release.json"))
        with zipfile.ZipFile(io.BytesIO(source.read("Gale-Profile.zip"))) as profile_zip:
            configs = {item: profile_zip.read(item) for item in profile_zip.namelist()
                       if item.startswith("BepInEx/config/") and not item.endswith("/")}
        archive_mods = {item["name"]: source.read("LocalMods/" + item["archive"])
                        for item in profile_lock["local"]}

    db_file = Path(os.environ["APPDATA"]) / "com.kesomannen.gale/data.sqlite3"
    with sqlite3.connect(db_file.as_uri() + "?mode=ro", uri=True) as db:
        (raw,) = db.execute("SELECT mods FROM profiles WHERE game_slug='valheim' AND name='VM-RU'").fetchone()
    records = json.loads(raw)
    assert [mod["fullName"] for mod in records if "fullName" in mod] == profile_lock["online"]

    files, packages, own = [], [], []
    layout, indexed, by_entry = {}, defaultdict(list), {}
    for mod in records:
        package = mod.get("fullName") or ORIGINALS.get(mod.get("name"))
        if not package:
            name = mod["name"]
            data = archive_mods[name]
            with zipfile.ZipFile(io.BytesIO(data)) as archive:
                (dll,) = (Path(f).stem for f in archive.namelist() if f.endswith(".dll"))
                metadata = json.loads(archive.read("manifest.json").decode("utf-8-sig"))
                own.append(dict(id=dll, name=name, version=metadata["version_number"]))
            put(args.compiled, dll + ".zip", data)
            continue

        original = args.upstream / (package + ".zip")
        mod["installTime"] = "2026-12-28T00:00:00Z"
        backend = mod.get("backend", "Thunderstore")
        folder = mod.get("name") or package.rsplit("-", 1)[0]
        layout[folder] = package
        if mod.get("icon"):
            mod["icon"] = f"BepInEx/plugins/{folder}/icon.png"
            mod["changelog"] = None
        packages.append(dict(id=package, url=upstream_url(package, backend), sha256=file_hash(original),
                             sizeBytes=original.stat().st_size, gale=mod))
        with zipfile.ZipFile(original) as archive:
            for entry in archive.infolist():
                if entry.is_dir():
                    continue
                with archive.open(entry) as stream:
                    sha = hashlib.file_digest(stream, "sha256").hexdigest()
                indexed[sha].append((package, entry.filename))
                by_entry[package, entry.filename] = sha

    pack_bep = next(package for package in layout.values() if package.startswith("denikson-"))
    profile = args.native_profile
    for file in sorted(profile.rglob("*")):
        if not file.is_file():
            continue
        path = file.relative_to(profile).as_posix()
        parts = path.split("/")
        if path in {"export.r2x", "BepInEx/LogOutput.log", "BepInEx/ErrorLog.log",
                    "BepInEx/plugins/Valheim.DisplayBepInExInfo.dll"} or path.startswith(
            ("BepInEx/config/", "BepInEx/cache/", "BepInEx/DumpedAssemblies/")
        ):
            continue
        if len(parts) == 1 or parts[0] == "doorstop_libs" or parts[:2] == ["BepInEx", "core"]:
            if file.suffix in {".so", ".dylib"}:
                continue
            owner = pack_bep
        elif parts[:2] in (["BepInEx", "plugins"], ["BepInEx", "patchers"]) and len(parts) > 3:
            owner = layout.get(parts[2])
            if owner is None:
                assert parts[2] in archive_mods, path
                continue
        else:
            raise ValueError(f"Непроверенный файл профиля: {path}")
        if file.name == "LICENSE" and owner.startswith("Muratovnik-Tolmach"):
            files.append(upstream_file(path, owner, "LICENSE", by_entry[owner, "LICENSE"]))
            continue
        sha = file_hash(file)
        matches = [(p, entry) for p, entry in indexed[sha] if p == owner]
        if matches:
            entry = next((e for _, e in matches if Path(e).name == file.name), matches[0][1])
            files.append(upstream_file(path, owner, entry, sha))
            continue
        if (file.name in TRANSLATIONS or parts[2] in ORIGINALS and file.name in {"manifest.json", "README.md"}):
            put(overlay, path, file.read_bytes())
            continue
        raise ValueError(f"Файл не совпадает с оригинальным пакетом: {path}")

    for path, data in configs.items():
        sha = digest(data)
        matches = [(owner, name) for owner, name in indexed[sha] if Path(name).name == Path(path).name]
        if matches:
            owner, entry = matches[0]
            item = upstream_file(path, owner, entry, sha)
            if path.endswith(".cfg"):
                item.update(policy="settings", settings=settings(data))
            files.append(item)
            continue
        if path.startswith(("BepInEx/config/ImpactfulSkills/Localizations/", "BepInEx/config/Neobotics/HUDCompass/")):
            # These defaults are generated from assets built into their mods.
            continue
        if Path(path).name in {"Items stacks and weights.txt", "english_PlantEverything.json", "Armory.Portuguese.yml"}:
            continue
        if path.endswith("/vm.encyclopedia.cfg"):
            value = re.sub(r"(?m)^(Предметы\s*=).*$", r"\1", data.decode("utf-8-sig"))
            data = value.encode("utf-8")
        check_sensitive(data, path)
        put(overlay, path, data)
    save(PACK / "upstream-lock.json", dict(packages=packages, files=sorted(files, key=lambda x: x["path"])))
    save(PACK / "own-mods.json", own)
    print(f"Закреплено {len(packages)} сторонних и {len(own)} собственных модов.")


if __name__ == "__main__":
    main()
