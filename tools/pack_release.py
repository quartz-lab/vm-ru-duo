"""Build a release from the checked-in source lock and locally compiled mods."""

import argparse
import hashlib
import json
from pathlib import Path
import re
import uuid
import zipfile


ROOT = Path(__file__).resolve().parents[1]
PACK = ROOT / "pack"
LOCAL_BINARY = re.compile(r"\.(dll|exe|so|dylib|msi|ps1|cmd|bat|sh)$", re.I)
PERSONAL = re.compile(
    r"hotkey|shortcut|keybind|joystick|gamepad|keyboard|zoom|fov|vignette|fullscreen|"
    r"resolution|graphics|refresh\s*rate|sensitivity|input|"
    r"(?<!global)(?<!global )key\b|(?:^|\s)alt[+\s]|назначение клавиш|клавиш|туманность",
    re.I,
)
SEED_CONFIGS = {
    "vm.encyclopedia.cfg", "shudnal.MyLittleUI.cfg", "dev.ontrigger.vpo.cfg",
    "neobotics.valheim_mod.hudcompass.cfg", "org.bepinex.valheim.displayinfo.cfg",
    "Azumatt.BuildCameraCHE.cfg",
}


def digest(data):
    return hashlib.sha256(data).hexdigest()


def file_hash(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def load(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def save(path, data):
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def settings(data):
    section = ""
    result = {}
    for line in data.decode("utf-8-sig").splitlines():
        line = line.strip()
        if line.startswith("[") and line.endswith("]"):
            section = line[1:-1]
        elif line and line[0] not in "#;" and "=" in line:
            name, value = (part.strip() for part in line.split("=", 1))
            if name and (not PERSONAL.search(name) or "global key" in name.lower()):
                result[section + "\n" + name] = value
    return result


def check_path(path):
    if any(not p or p in {".", ".."} or any(c in p for c in '\\:<>\"|?*') or p.endswith((" ", "."))
           for p in path.split("/")):
        raise ValueError(f"Недопустимый путь {path}")


def add_entry(archive, files, path, data):
    check_path(path)
    entry = zipfile.ZipInfo(path, date_time=(2025, 1, 1, 0, 0, 0))
    archive.writestr(entry, data, compress_type=zipfile.ZIP_DEFLATED)
    record = dict(path=path, package="payload", entry=path, sha256=digest(data))
    if path.startswith("BepInEx/config/") and path.endswith(".cfg"):
        if Path(path).name in SEED_CONFIGS:
            record["policy"] = "once"
        else:
            record.update(policy="settings", settings=settings(data))
    files.append(record)


def add_mod(archive, files, packages, spec, compiled):
    path = compiled / (spec["id"] + ".zip")
    with zipfile.ZipFile(path) as mod:
        metadata = json.loads(mod.read("manifest.json").decode("utf-8-sig"))
        if metadata["name"] != spec["name"] or metadata["version_number"] != spec["version"]:
            raise ValueError(f"Неверное имя или версия собственного мода {path.name}")
        folder = "BepInEx/plugins/" + spec["name"]
        record = dict(enabled=True, installTime="2026-12-28T00:00:00Z", name=spec["name"],
                      icon=folder + "/icon.png", author=metadata.get("author", "ValheimRU"),
                      description=metadata["description"], version=spec["version"],
                      dependencies=metadata.get("dependencies", []),
                      uuid=str(uuid.uuid5(uuid.NAMESPACE_URL, "vm-ru-duo/" + spec["id"])),
                      fileSize=sum(info.file_size for info in mod.infolist()),
                      readme=mod.read("README.md").decode("utf-8-sig"),
                      changelog=mod.read("CHANGELOG.md").decode("utf-8-sig")
                      if "CHANGELOG.md" in mod.namelist() else None)
        if "icon.png" not in mod.namelist() or not any(name.endswith(".dll") for name in mod.namelist()):
            raise ValueError(f"Нет DLL или иконки в {path.name}")
        for item in sorted(mod.namelist()):
            if not item.endswith("/"):
                add_entry(archive, files, folder + "/" + item, mod.read(item))
    packages.append(dict(id=spec["id"], gale=record))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--compiled", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    release = load(PACK / "release.json")
    upstream = load(PACK / "upstream-lock.json")
    specs = load(PACK / "own-mods.json")
    args.out.mkdir(parents=True, exist_ok=True)
    files, packages = list(upstream["files"]), list(upstream["packages"])
    payload = args.out / "pack.zip"
    with zipfile.ZipFile(payload, "w") as archive:
        for license_file in sorted((ROOT / "docs" / "licenses").glob("*.txt")):
            notice = zipfile.ZipInfo("licenses/" + license_file.name, date_time=(2025, 1, 1, 0, 0, 0))
            archive.writestr(notice, license_file.read_bytes(), compress_type=zipfile.ZIP_DEFLATED)
        for path in sorted((PACK / "overlay").rglob("*")):
            if not path.is_file():
                continue
            relative = path.relative_to(PACK / "overlay").as_posix()
            if LOCAL_BINARY.search(relative):
                raise ValueError(f"Исполняемый файл в папке настроек: {relative}")
            add_entry(archive, files, relative, path.read_bytes())
        for spec in specs:
            add_mod(archive, files, packages, spec, args.compiled)
    if len({item["path"].casefold() for item in files}) != len(files):
        raise ValueError("Повторяющийся путь в сборке")
    if len({item["id"] for item in packages}) != len(packages):
        raise ValueError("Повторяющийся пакет в сборке")
    pinned = {item["id"] for item in packages}
    versions = dict(item.rsplit("-", 1) for item in pinned if item.rsplit("-", 1)[-1].count(".") == 2)
    for package in packages:
        for dependency in package.get("dependencies", package["gale"].get("dependencies", [])):
            name, required = dependency.rsplit("-", 1)
            if name not in versions or tuple(map(int, versions[name].split("."))) < tuple(map(int, required.split("."))):
                raise ValueError(f"Для {package['id']} не закреплена зависимость {dependency}")
    files.sort(key=lambda item: item["path"])
    save(args.out / "manifest.json", dict(schema=1, version=release["version"], gameVersion=release["gameVersion"],
         steamBuild=release["steamBuild"], payloadSha256=file_hash(payload), payloadSizeBytes=payload.stat().st_size,
         packages=packages, files=files))
    (args.out / "launcher-version.txt").write_text(release["launcherVersion"] + "\n", encoding="ascii")
    print(f"{len(packages)} модов, {len(files)} файлов, {payload.stat().st_size:,} байт в pack.zip")


if __name__ == "__main__":
    main()
