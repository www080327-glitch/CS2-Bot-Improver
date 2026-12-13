"""Run actual Windows-copy CLI paths on small mock layouts and unmodified upstream ZIPs.
No Windows client or upstream executable is started. No real Steam data is read or written.
"""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import shutil
import zipfile
from unittest.mock import patch
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import windows_copy as w
import practice as p


def ck(valid, title):
    if not valid:
        raise AssertionError(title)
    print("PASS " + title, flush=True)


def run(*argv, code=0):
    proc = subprocess.run([sys.executable, "-B", str(p.HERE / "windows_copy.py"), *map(str, argv)],
                          text=True, capture_output=True)
    if proc.returncode != code:
        raise RuntimeError(f"{argv} {proc.returncode}: {proc.stdout!r} {proc.stderr!r}")
    return json.loads(proc.stdout.splitlines()[-1]) if code != 1 else proc.stderr


def steam(root: Path, library: Path):
    vdf = root / "steamapps/libraryfolders.vdf"
    vdf.parent.mkdir(parents=True, exist_ok=True)
    vdf.write_text('"libraryfolders"\n{\n "1"\n {\n"path" "' + str(library).replace("\\", "\\\\") +
                   '"\n "apps"\n {\n "730" "123456"\n }\n }\n}\n', encoding="utf-8")
    acf = library / "steamapps/appmanifest_730.acf"
    acf.parent.mkdir(parents=True, exist_ok=True)
    acf.write_text('"AppState"\n{\n "appid" "730"\n "installdir" "Counter-Strike Global Offensive"\n'
                   ' "buildid" "477"\n}\n', encoding="utf-8")
    base = library / "steamapps/common/Counter-Strike Global Offensive"
    layout = {w.EXE: b"NOT EXECUTABLE", w.VPK: b"not a game VPK", "game/csgo/gameinfo.gi":
              b'"GameInfo"\r\n{\r\n  FileSystem\r\n  {\r\n    SteamAppId 730\r\n    SearchPaths\r\n'
              b'    {\r\n      Game_LowViolence csgo_lv\r\n      Game csgo // primary\r\n'
              b'      Game core\r\n    }\r\n  }\r\n}\r\n',
              "game/csgo/" + p.MODES[0]: b"// keep installed defaults\r\n"}
    for key, body in layout.items():
        f = base / key
        f.parent.mkdir(parents=True, exist_ok=True)
        f.write_bytes(body)
    return base


def hashes(root):
    return {f.relative_to(root): p.hashfile(f) for f in root.rglob("*") if f.is_file()}


def suite(archive: Path):
    tag = p.tagzip(archive)
    with tempfile.TemporaryDirectory() as tmp:
        d = Path(tmp).absolute()
        fixture = d / "kit"
        shutil.copytree(p.HERE / "src", fixture / "src", ignore=shutil.ignore_patterns("bin", "obj"))
        shutil.copytree(p.HERE / "bin" / p.BIN[tag], fixture / "bin" / p.BIN[tag])
        with patch.object(p, "HERE", fixture):
            p.managed(tag)
            dll = fixture / "bin" / p.BIN[tag] / "FairPractice.dll"
            dll.write_bytes(dll.read_bytes() + b"changed")
            try:
                p.managed(tag)
            except ValueError as exc:
                ck("stale" in str(exc), f"{tag} stale compiled payload rejected")
            else:
                raise AssertionError("stale module accepted")
        home, lib, out, target = d / "Steam", d / "库 二", d / "overlay.zip", d / "独立 副本"
        source = steam(home, lib)
        start = hashes(lib)
        tools = ["prepare", archive, "--steam", home, "--zip", out]
        expected = run("discover", "--steam", home)
        ck(expected["builds"] == {str(source): "477"} and hashes(lib) == start, f"{tag} multi-library discovery read-only")
        row = run(*tools, "--copy-to", target)
        ck(row["result"] == "FILES_VERIFIED_RUNTIME_PENDING" and row["build"] == "477", f"{tag} independent private layout installed; explicitly NOT runtime")
        sha = p.hashfile(out)
        csgo = target / "game/csgo"
        ck(hashes(lib) == start and not os.path.samefile(source / w.EXE, target / w.EXE), f"{tag} source unchanged; copied bytes are independent")
        gi = (csgo / w.GAMEINFO).read_bytes()
        ck(b"SteamAppId 730" in gi and b"Game_LowViolence csgo_lv" in gi and gi.index(b"metamod") < gi.index(b"Game csgo //") and
           gi.count(b"botprofile.vpk") == 1, f"{tag} mounts added without replacing current game identity")
        cfg = (csgo / p.MODES[0]).read_bytes()
        ck(b"keep installed defaults" in cfg and cfg.endswith(b"exec my_bot_normal_config.cfg\r\n") and
           (csgo / p.MODES[1]).is_file(), f"{tag} mode file preserved with one appended exec; missing offline config supplied")
        ck(run("verify", target) == row and run(*tools, "--copy-to", target) == row and p.hashfile(out) == sha,
           f"{tag} exact same destination re-run reuses verified ZIP and receipt")
        extra = csgo / p.PL / "Unlisted" / "Unlisted.dll"
        extra.parent.mkdir()
        extra.write_bytes(b"test only")
        ck("unknown installed module" in run("verify", target, code=1), f"{tag} plugin set drift detected")
        extra.unlink()
        cfgfile = csgo / p.CFG
        before = cfgfile.read_bytes()
        cfgfile.write_bytes(b"edited after deployment")
        ck("refusing overwrite" in run("restore", target, code=1) and (csgo / p.NEW[0]).is_file()
           and (csgo / w.GAMEINFO).read_bytes() == gi, f"{tag} rollback refuses changed file before touching any other payload")
        cfgfile.write_bytes(before)
        receipt = target / w.MARKER / "receipt.json"
        receipt_raw = receipt.read_bytes()
        receipt.write_bytes(receipt_raw + b" ")
        ck("receipt hash" in run("restore", target, code=1) and cfgfile.read_bytes() == before, f"{tag} damaged receipt rejected")
        receipt.write_bytes(receipt_raw)
        backup = target / w.MARKER / "backup" / w.GAMEINFO
        raw = backup.read_bytes()
        backup.write_bytes(b"broken")
        ck("backup drift" in run("restore", target, code=1) and cfgfile.read_bytes() == before, f"{tag} damaged backup rejected before undo")
        backup.write_bytes(raw)
        restored = run("restore", target)
        ck(restored["result"] == "OVERLAY_RESTORED_COPY_RETAINED" and hashes(target / "game") == hashes(source / "game")
           and run("restore", target) == restored, f"{tag} idempotent undo restores every original and keeps copy")
        ck(hashes(lib) == start and p.hashfile(out) == sha, f"{tag} rollback never changes Steam library or ZIP")
        if tag == "v1.4.10":
            invalid = [source, source / "private", lib / "practice", d / "steamapps/practice"]
            for dest in invalid:
                try:
                    w.independent(dest, (lib, home))
                except ValueError:
                    continue
                raise AssertionError(dest)
            ck(hashes(lib) == start and "Steam" in run(*tools, "--copy-to", source, code=2)["reason"],
               "no in-place install, nested Steam destinations blocked")
            fallback = d / "no-copy"
            result = run("prepare", archive, "--steam", d / "unknown", "--zip", out, "--copy-to", fallback, code=2)
            ck(result["result"] == "ZIP_ONLY" and result["sha256"] == sha and not fallback.exists(), "missing library: verified ZIP only")
            with patch.object(w.shutil, "disk_usage", return_value=type("Disk", (), {"free": 0})):
                try:
                    w.clone(source, "477", fallback, archive, out, {})
                except ValueError as exc:
                    ck("insufficient" in str(exc) and not fallback.exists(), "low space stops before copying")
                else:
                    raise AssertionError("disk floor ignored")
            occupied = d / "do-not-overwrite"
            occupied.mkdir()
            (occupied / "precious").write_text("keep")
            ck(run(*tools, "--copy-to", occupied, code=2)["result"] == "ZIP_ONLY" and
               (occupied / "precious").read_text() == "keep", "unrelated destination never overwritten")
            (source / "game/csgo/addons").mkdir()
            (source / "game/csgo/addons/conflict").write_bytes(b"present")
            ck("modded source" in run(*tools, "--copy-to", fallback, code=2)["reason"] and not fallback.exists(),
               "modified Steam source: keep ZIP, do not copy")
            try:
                link = d / "sample-link"
                link.symlink_to(lib, target_is_directory=True)
            except OSError:
                print("SKIP link creation unsupported by host")
            else:
                try:
                    w.independent(link / "output")
                except ValueError as exc:
                    ck("symlink/junction" in str(exc), "symlink cannot redirect destination into Steam")
                else:
                    raise AssertionError("symlink accepted")
            with zipfile.ZipFile(out, "a") as z:
                z.writestr("extra.txt", "altered")
            ck("unexpected practice ZIP" in run(*tools, code=1), "re-run cannot reuse a modified ZIP")
        print(tag, "deterministic overlay sha256", sha)


def evidence():
    with tempfile.TemporaryDirectory() as tmp:
        path = Path(tmp) / "console.txt"
        data = {k: 0 for k in w.FIELDS}
        data.update(version=w.VERSION, serial=4, round=2, lan=1, api=1, armed=1, bots=4)
        def sample():
            return "[server] [FP3] " + " ".join(f"{k}={v}" for k, v in data.items()) + " END\n"
        path.write_text(sample(), encoding="utf-16")
        ck(run("evidence", path, code=3)["result"] == "PARTIAL_SAMPLES", "zero throws never counts as validated; PowerShell UTF-16 accepted")
        data.update(views=2020, cuts=34, shots=30, pauses=8, yields=3, siteSamples=24, throws=3, paired=3,
                    flights=3, takeovers=1)
        clean = sample()
        path.write_bytes(clean.encode())
        ck(run("evidence", path)["result"] == "SAMPLED_REVIEW_VIDEO", "well-formed sample still requires observation")
        data["reverse"] = 1
        path.write_bytes((clean + sample()).encode())
        ck(run("evidence", path, code=3)["flags"] == ["reverse"], "latest reverse flight not hidden by earlier clean observation")
        data["api"] = 0
        path.write_bytes(sample().encode())
        ck(run("evidence", path, code=3)["result"] == "RUNTIME_NOT_ACTIVE", "missing runtime capability cannot pass")
        path.write_bytes((clean + sample()[:-12]).encode())
        ck("truncated" in run("evidence", path, code=1), "truncated latest line refuses fallback to stale data")


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit("usage: python tests/copy_cli.py v1.4.7.zip v1.4.10.zip")
    for arg in sys.argv[1:]:
        suite(Path(arg))
    evidence()
