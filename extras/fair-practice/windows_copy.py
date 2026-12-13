"""FairPractice V3: locate owned Steam content read-only and deploy a separate LAN practice copy.

No downloads, client launches, account operations, registry writes or global settings.
Exit 0: requested stage passed. Exit 2: verified ZIP only. Exit 3: incomplete/flagged evidence.
"""
from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path

import practice as p

VERSION = "0.3.0"
MARKER = ".FairPractice-v3"
GAMEINFO = "gameinfo.gi"
EXE = "game/bin/win64/cs2.exe"
VPK = "game/csgo/pak01_dir.vpk"
SPARE = 2 * 1024**3
FIELDS = """serial version round complete lan api armed bots views cuts jumps invalidRates
shots pauses vetoLeaks yields released siteSamples empty blockedReturns throws paired unknown
orphans pending flights reverse offAxis late missingProof equip takeovers recycled apiErrors cleanupErrors""".split()


def emit(**data):
    print(json.dumps(data, ensure_ascii=True, sort_keys=True))


def key_values(path: Path):
    p.linksafe(path)
    p.require(path.stat().st_size <= 8 * 1024**2, "unexpectedly large Steam manifest")
    text = path.read_text("utf-8-sig")
    for key, value in re.findall(r'(?m)^\s*"(\w+)"[ \t]+"((?:\\.|[^"\\])*)"', text):
        yield key.lower(), value.replace("\\\\", "\\")


def steam_roots(supplied):
    if supplied:
        return supplied
    roots = []
    if os.name == "nt":
        import winreg
        for hive, key, value in ((winreg.HKEY_CURRENT_USER, r"Software\Valve\Steam", "SteamPath"),
                                 (winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath")):
            try:
                with winreg.OpenKey(hive, key) as k:
                    roots.append(Path(winreg.QueryValueEx(k, value)[0]))
            except OSError:
                pass
        for var in ("ProgramFiles(x86)", "ProgramFiles"):
            if os.environ.get(var):
                roots.append(Path(os.environ[var]) / "Steam")
    return roots


def discover(supplied):
    libraries, found, warnings = set(), {}, []
    for root in steam_roots(supplied):
        if not root.is_absolute() or not root.is_dir():
            continue
        libraries.add(root)
        vdf = root / "steamapps/libraryfolders.vdf"
        if not vdf.is_file():
            continue
        try:
            for key, value in key_values(vdf):
                if key == "path" or key.isdigit():
                    candidate = Path(value)
                    if candidate.is_absolute() and ".." not in candidate.parts:
                        libraries.add(candidate)
        except (OSError, ValueError) as exc:
            warnings.append(str(exc))
    for library in sorted(libraries, key=str):
        acf = library / "steamapps/appmanifest_730.acf"
        if not acf.is_file():
            continue
        try:
            fields = dict(key_values(acf))
            folder = fields.get("installdir", "")
            p.require(fields.get("appid") == "730" and folder == Path(folder).name and
                      folder not in ("", ".", "..") and not re.search(r'[\\/:"*?<>|]', folder),
                      "ambiguous app 730 manifest")
            base = library / "steamapps/common" / folder
            p.linksafe(base)
            for key in (EXE, VPK, "game/csgo/gameinfo.gi"):
                p.require(p.join(base, key).is_file(), "incomplete Windows CS2 layout: " + key)
            found[base] = fields.get("buildid", "unknown")
        except (OSError, ValueError) as exc:
            warnings.append(str(exc))
    return libraries, found, warnings


def independent(path: Path, libraries=()):
    p.require(path.is_absolute() and path.parent != path and path.name.rstrip(" .") == path.name,
              "use an absolute local destination path, not a drive root")
    p.private_path(path)
    path = path.resolve()
    p.require(not any(path == d or d in path.parents or path in d.parents for d in (x.resolve() for x in libraries)),
              "destination overlaps Steam or its libraries")
    if os.name == "nt":
        p.require(not str(path).startswith("\\\\") and not any(":" in q or q.rstrip(" .") != q
                  for q in path.parts[1:]), "ambiguous, alternate-stream or network path")


def mounted(raw: bytes):
    # Preserve the installed build's game identity and every other existing byte.
    opener = rb'(?im)^[ \t]*"?SearchPaths"?[ \t]*(?://[^\r\n]*)?[\r\n \t]*\{'
    hits = list(re.finditer(opener, raw))
    p.require(len(hits) == 1 and b"filesystem" in raw.lower(), "unrecognized SearchPaths")
    start = hits[0].end()
    end = raw.find(b"}", start)
    block = raw[start:end]
    p.require(end > start and b"{" not in block and b"metamod" not in block.lower()
              and b"overrides/" not in block.lower(), "existing or complex search path; refusing overlay")
    lines = list(re.finditer(rb'(?im)^([ \t]*)"?Game"?[ \t]+"?csgo"?[ \t]*(?://[^\r\n]*)?\r?$', block))
    p.require(len(lines) == 1, "expected one base Game csgo mount")
    index = start + lines[0].start()
    newline = b"\r\n" if b"\r\n" in raw else b"\n"
    add = b"".join(lines[0][1] + b"Game\tcsgo/" + name + newline
                   for name in (b"overrides/botprofile.vpk", b"addons/metamod"))
    return raw[:index] + add + raw[index:]


def mode_config(old: bytes | None, fallback: bytes):
    if old is None:
        return fallback
    p.require(b"my_bot_normal_config" not in old.lower(), "pre-modified competitive config")
    return old + b"\r\nexec my_bot_normal_config.cfg\r\n"


def files_to_copy(source: Path):
    csgo = source / "game/csgo"
    for sub in ("addons", "overrides", p.CFG):
        d = p.join(csgo, sub)
        p.require(not d.exists() or d.is_dir() and not any(d.iterdir()), "modded source: " + sub)
    mounted(p.join(csgo, GAMEINFO).read_bytes())
    def fail(exc):
        raise exc
    result = []
    for here, dirs, files in os.walk(source / "game", onerror=fail, followlinks=False):
        here = Path(here)
        for directory in dirs:
            p.linksafe(here / directory)
        for name in files:
            f = here / name
            p.linksafe(f)
            p.require(f.is_file(), "non-regular game file")
            st = f.stat()
            result.append((f.relative_to(source), st.st_size, st.st_mtime_ns))
    p.require(result, "empty game source")
    return result


def deploy(root, archive: Path, overlay: Path, source_build, copied, copied_size):
    target = root / "game/csgo"
    records = {}
    with zipfile.ZipFile(overlay) as z:
        for name in sorted(z.namelist()) + [GAMEINFO]:
            dest = p.join(target, name)
            before = dest.read_bytes() if dest.is_file() else None
            if before is not None:
                p.require(name in (*p.MODES, GAMEINFO), "unexpected pre-existing overlay: " + name)
                p.atomic(p.join(root / MARKER / "backup", name), before)
            if name == GAMEINFO:
                p.require(before is not None, "missing original gameinfo.gi")
                data = mounted(before)
            elif name in p.MODES:
                data = mode_config(before, z.read(name))
            else:
                data = z.read(name)
            p.atomic(dest, data)
            records[name] = {"before": None if before is None else p.digest(before), "after": p.digest(data)}
    receipt = dict(version=VERSION, build=source_build, copied_files=copied, copied_bytes=copied_size,
                   upstream=p.hashfile(archive), overlay=p.hashfile(overlay), files=records)
    raw = json.dumps(receipt, indent=2, sort_keys=True).encode()
    p.atomic(root / MARKER / "receipt.json", raw)
    p.atomic(root / MARKER / "receipt.sha256", p.digest(raw).encode())


def check_tree(root: Path, undo=False, verified_index=None, overlay_sha=None):
    independent(root)
    p.require(p.join(root, EXE).is_file() and p.join(root, VPK).is_file(), "missing private game layout")
    d = root / MARKER
    target = root / "game/csgo"
    raw = p.join(d, "receipt.json").read_bytes()
    p.require(p.digest(raw) == p.join(d, "receipt.sha256").read_text("ascii"), "receipt hash mismatch")
    receipt = json.loads(raw)
    files = receipt["files"]
    p.require(receipt["version"] == VERSION and receipt["upstream"] in p.VERS
              and set([GAMEINFO, *p.NEW, p.CFG, *p.MODES, *p.VP]) <= set(files), "incomplete receipt")
    if verified_index is not None:
        p.require(set(files) == {*verified_index, GAMEINFO} and receipt["overlay"] == overlay_sha,
                  "different overlay already present")
    for name, row in files.items():
        p.require(name == GAMEINFO or name in p.NEW or p.include(name), "unexpected receipt path")
        before, after = row["before"], row["after"]
        p.require(name != GAMEINFO or before is not None, "missing gameinfo restore metadata")
        if before is not None:
            backup = p.join(d / "backup", name)
            p.require(name in (*p.MODES, GAMEINFO) and p.hashfile(backup) == before, "backup drift: " + name)
            original = backup.read_bytes()
            derived = mounted(original) if name == GAMEINFO else mode_config(original, b"")
            p.require(p.digest(derived) == after, "unexpected configuration diff: " + name)
        elif verified_index is not None:
            p.require(after == verified_index[name], "overlay drift: " + name)
        p.require(isinstance(after, str) and re.fullmatch("[0-9a-f]{64}", after), "missing installed file hash")
        p.require(p.hash_if_file(p.join(target, name)) in ({before, after} if undo else {after}),
                  "file changed; refusing overwrite: " + name)
    if not undo:
        actual = set()
        for sub in ("addons", "overrides"):
            folder = p.join(target, sub)
            for f in folder.rglob("*"):
                p.linksafe(f)
                if f.is_file() and (f.suffix.lower() in (".dll", ".vdf", ".vpk") or f.name == "metaplugins.ini"):
                    actual.add(f.relative_to(target).as_posix())
        p.require(not (actual - set(files)), "unknown installed module; refusing success")
    else:
        p.procguard()
        # All files checked before starting. Rollback only manages this tool's overlay.
        for name, row in files.items():
            f = p.join(target, name)
            current = p.hash_if_file(f)
            if current == row["before"]:
                continue
            p.require(current == row["after"], "concurrent edit: " + name)
            if row["before"] is None:
                f.unlink()
            else:
                p.atomic(f, p.join(d / "backup", name).read_bytes())
        p.require(all(p.hash_if_file(p.join(target, n)) == row["before"] for n, row in files.items()),
                  "rollback readback failed")
    return dict(result="OVERLAY_RESTORED_COPY_RETAINED" if undo else "FILES_VERIFIED_RUNTIME_PENDING",
                root=str(root), build=receipt["build"], overlay_sha256=receipt["overlay"],
                checked=len(files), receipt_sha256=p.digest(raw))


def clone(source, build, destination, archive, overlay, index):
    p.procguard()
    p.require(destination.parent.is_dir(), "create the destination parent first")
    entries = files_to_copy(source)
    total = sum(e[1] for e in entries)
    with zipfile.ZipFile(overlay) as z:
        required = total + sum(n.file_size for n in z.infolist()) + SPARE
    free = shutil.disk_usage(destination.parent).free
    p.require(free >= required, f"insufficient local disk: need {required} bytes (incl. reserve), free {free}")
    overlay_sha = p.hashfile(overlay)
    with tempfile.TemporaryDirectory(dir=destination.parent, prefix=".fp-copy-") as tmp:
        stage = Path(tmp) / "practice"
        stage.mkdir()
        for key, size, mtime in entries:
            src = source / key
            p.linksafe(src)
            out = stage / key
            out.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(src, out)  # independent bytes, never a link back to Steam
            now = src.stat()
            p.require(now.st_size == size == out.stat().st_size and now.st_mtime_ns == mtime and
                      not os.path.samefile(src, out), "game changed during copy: " + str(key))
        p.require(sorted(entries) == sorted(files_to_copy(source)), "source file list changed during copy")
        p.procguard()
        p.require(p.hashfile(overlay) == overlay_sha, "overlay changed during copy")
        deploy(stage, archive, overlay, build, len(entries), total)
        check_tree(stage, verified_index=index, overlay_sha=overlay_sha)
        p.require(not destination.exists(), "another copy appeared; not overwritten")
        stage.rename(destination)
    return check_tree(destination, verified_index=index, overlay_sha=overlay_sha)


def evidence(log: Path):
    raw = log.read_bytes()
    text = raw.decode("utf-16" if raw.startswith((b"\xff\xfe", b"\xfe\xff")) else "utf-8-sig", errors="replace")
    hits = [s.split("[FP3] ", 1)[1] for s in text.splitlines() if "[FP3] " in s]
    p.require(hits, "no [FP3] record; use fp_status in the private server console")
    line = hits[-1].strip()
    p.require(line.endswith(" END"), "latest [FP3] line is truncated; no fallback to older evidence")
    pairs = [s.split("=", 1) for s in line[:-4].split()]
    p.require([k for k, v in pairs] == FIELDS and dict(pairs)["version"] == VERSION, "wrong evidence schema/version")
    m = {k: int(v) for k, v in pairs if k != "version"}
    p.require(all(v >= 0 for v in m.values()), "invalid counters")
    flags = [k for k in ("invalidRates", "jumps", "vetoLeaks", "unknown", "orphans", "reverse",
                          "offAxis", "late", "missingProof", "apiErrors", "cleanupErrors") if m[k]]
    missing = [k for k in ("views", "cuts", "shots", "pauses", "yields", "siteSamples", "throws",
                            "paired", "flights", "takeovers") if not m[k]]
    if m["pending"] or not (m["throws"] == m["paired"] == m["flights"]):
        missing.append("matched_flights")
    if not (m["lan"] == m["api"] == m["armed"] == 1 and (m["bots"] > 0 or m["complete"] == 1 and m["views"])):
        result = "RUNTIME_NOT_ACTIVE"
    else:
        result = "REVIEW_FLAGS" if flags else "PARTIAL_SAMPLES" if missing else "SAMPLED_REVIEW_VIDEO"
    emit(result=result, observation=m, flags=flags, missing=missing, note="Counters are not visual acceptance.")
    return 0 if result == "SAMPLED_REVIEW_VIDEO" else 3


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    cmds = parser.add_subparsers(dest="command", required=True)
    for name in ("discover", "prepare"):
        cmd = cmds.add_parser(name)
        cmd.add_argument("--steam", type=Path, action="append", help="Steam root, not game directory")
    cmd.add_argument("stock", type=Path)
    cmd.add_argument("--zip", type=Path, required=True, dest="overlay")
    cmd.add_argument("--copy-to", type=Path, help="new absolute path outside Steam; no copy without this")
    cmd.add_argument("--source", type=Path, help="select one discovered CS2 root if multiple")
    for name in ("verify", "restore"):
        cmd = cmds.add_parser(name)
        cmd.add_argument("root", type=Path)
    cmds.add_parser("evidence").add_argument("log", type=Path)
    args = parser.parse_args()
    if args.command == "evidence":
        return evidence(args.log)
    if args.command in ("verify", "restore"):
        libraries, _, _ = discover(None)
        independent(args.root, libraries)
        emit(**check_tree(args.root, undo=args.command == "restore"))
        return 0
    libraries, games, warnings = discover(args.steam)
    if args.command == "discover":
        emit(result="READ_ONLY", builds={str(k): v for k, v in games.items()}, warnings=warnings)
        return 0
    independent(args.overlay, libraries)
    if not args.overlay.exists():
        p.pack(args.stock, args.overlay)
    index = p.verify_package(args.stock, args.overlay)
    overlay_sha = p.hashfile(args.overlay)
    if not args.copy_to:
        emit(result="VERIFIED_ZIP_ONLY", path=str(args.overlay), sha256=overlay_sha)
        return 0
    try:
        dest = args.copy_to
        independent(dest, libraries)
        if dest.exists():
            result = check_tree(dest, verified_index=index, overlay_sha=overlay_sha)
        else:
            source = args.source or (next(iter(games)) if len(games) == 1 else None)
            p.require(source in games, "need one unambiguous owned CS2 app 730 installation")
            result = clone(source, games[source], dest, args.stock, args.overlay, index)
        emit(**result)
        return 0
    except (OSError, ValueError, KeyError, subprocess.SubprocessError) as exc:
        emit(result="ZIP_ONLY", reason=str(exc), warnings=warnings, path=str(args.overlay), sha256=overlay_sha)
        return 2


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (OSError, ValueError, KeyError, subprocess.SubprocessError, zipfile.BadZipFile) as exc:
        sys.exit("STOP: " + str(exc))
