"""Tests of what goes to GitHub (tools/release_github.py, release_repo/, the license texts in the zips).

No network. They check that only a source snapshot (without work rules, version ledger and internal documents), the
zips and their sha256 are sent, that private information (user folders, mail, LAN addresses, ssh targets, private
words) stops it, that the commit made for GitHub is a single one without history, and that every file in the zips is
listed in THIRD_PARTY_NOTICES.txt.

Example values are put together from pieces so that this file passes the scan itself (none are real).
"""

from __future__ import annotations

import hashlib
import json
import os
import re
import subprocess
import sys
import zipfile
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "tools"))

import release_checks as rc  # noqa: E402
import release_github as rg  # noqa: E402

NOTICES = ROOT / "scripts" / "pack" / "THIRD_PARTY_NOTICES.txt"

# What was in bin\ of the v1.0.0 engine zip (package.ps1 follows the DLLs with dumpbin)
ENGINE_BIN = [
    "sd-server.exe", "sd-cli.exe", "sd-server-qwen21.exe", "sd-cli-qwen21.exe",
    "dnnl.dll", "libhwloc-15.dll", "libmmd.dll", "mkl_core.3.dll", "mkl_sycl_blas.6.dll", "mkl_tbb_thread.3.dll",
    "MSVCP140.dll", "MSVCP140_CODECVT_IDS.dll", "svml_dispmd.dll", "sycl9.dll", "tbb12.dll", "tbbmalloc.dll",
    "tcm.dll", "umf.dll", "ur_adapter_level_zero.dll", "ur_adapter_level_zero_v2.dll", "ur_loader.dll",
    "ur_win_proxy_loader.dll", "VCRUNTIME140.dll", "VCRUNTIME140_1.dll",
]


# Example values (put together from pieces; none are real)
WIN_HOME = "C:" + "\\Users\\" + "someone\\qwen\\a.cpp"
MAC_HOME = "/Users" + "/someone/Desktop/x"
LINUX_HOME = "/home" + "/someone/src/x"
LAN_IPS = [".".join(p) for p in (("192", "168", "0", "5"), ("10", "1", "2", "3"), ("172", "20", "0", "9"),
                                  ("100", "101", "0", "1"), ("169", "254", "3", "4"))]
EMAIL = "someone" + "@" + "mail.test"
SSH = "ssh " + "someone" + "@" + "buildbox"
WORD = "fake-machine-x"

GIT_ENV = {"GIT_AUTHOR_NAME": "t", "GIT_AUTHOR_EMAIL": "t@example.com", "GIT_COMMITTER_NAME": "t",
           "GIT_COMMITTER_EMAIL": "t@example.com", "GIT_CONFIG_GLOBAL": "/dev/null", "GIT_CONFIG_NOSYSTEM": "1"}


def _git(cwd: Path, *args: str) -> str:
    env = {**os.environ, **GIT_ENV}
    return subprocess.run(["git", *args], cwd=cwd, env=env, check=True, capture_output=True, text=True).stdout


def _repo(tmp_path: Path, files: dict[str, str | bytes]) -> Path:
    """A small repo shaped like the real one (work rules, ledger, internal README, release_repo/)."""
    root = tmp_path / "src"
    base = {
        "CLAUDE.md": "rules", "makimura-versions.json": "{}", "README.md": "internal README",
        "release_repo/README.md": "# ArQ\n", "release_repo/LICENSE": "MIT\n", "LICENSE": "MIT\n",
        "qwen_edit.py": "print(1)\n", "scripts/build.bat": "@echo off\r\n",
        "release_private_words.txt": f"# words\n{WORD}\n",
        "pyproject.toml": '[project]\nname = "arq"\nversion = "9.9.9"\n',
    }
    for rel, data in {**base, **files}.items():
        f = root / rel
        f.parent.mkdir(parents=True, exist_ok=True)
        f.write_bytes(data if isinstance(data, bytes) else data.encode())
    _git(root, "init", "-q", "-b", "main")
    _git(root, "add", "-A")
    _git(root, "commit", "-q", "-m", "first")
    return root


def _make_dist(tmp_path: Path, tag: str, entries: dict[str, bytes]) -> Path:
    dist = tmp_path / "dist"
    dist.mkdir()
    for name in rg.asset_names(tag):
        z = dist / name
        with zipfile.ZipFile(z, "w") as zf:
            for k, v in entries.items():
                zf.writestr(f"{name[:-4]}/{k}", v)
        h = hashlib.sha256(z.read_bytes()).hexdigest()
        (dist / f"{name}.sha256").write_text(f"{h}  {name}\n")
    return dist


def _listed(out: str, header: str) -> list[str]:
    """The first words of the indented lines under a header line of the dry-run output."""
    lines, take = [], False
    for line in out.splitlines():
        if line.startswith(header):
            take = True
            continue
        if take:
            if not line.startswith("  "):
                break
            lines.append(line.split()[0] if not line.startswith("  - ") else line.split()[1])
    return lines


def test_public_list_leaves_out_internal_files():
    entries = [("100644", p) for p in (
        "CLAUDE.md", "makimura-versions.json", "README.md", "LICENSE", "release_repo/README.md",
        "release_repo/LICENSE", "release_private_words.txt", ".makimura-tmp/x.txt", "ui/CLAUDE.md",
        "ui/AGENTS.md", "qwen_edit.py", "docs/README.md")]
    keep, excluded = rg.select_public(entries)
    assert keep == [("LICENSE", "release_repo/LICENSE"), ("README.md", "release_repo/README.md"),
                    ("docs/README.md", "docs/README.md"), ("qwen_edit.py", "qwen_edit.py")]
    for name in ("CLAUDE.md", "makimura-versions.json", "README.md", "release_private_words.txt",
                 ".makimura-tmp/x.txt", "ui/CLAUDE.md", "ui/AGENTS.md", "release_repo/README.md"):
        assert name in excluded


@pytest.mark.parametrize("entry", [("100644", "release_repo/notes.txt"), ("120000", "link"), ("160000", "sub")])
def test_public_list_refuses_odd_files(entry):
    base = [("100644", "release_repo/README.md"), ("100644", "release_repo/LICENSE")]
    with pytest.raises(rg.ReleaseError):
        rg.select_public([*base, entry])


def test_this_repo_public_list():
    snap = rg.snapshot(ROOT, rg.WORKTREE)
    names = [f.path for f in snap.files]
    for bad in ("CLAUDE.md", "makimura-versions.json", "README.md"):
        assert bad in snap.excluded
    assert "release_private_words.txt" not in names and (ROOT / "release_private_words.txt").is_file()
    assert "CLAUDE.md" not in names and "makimura-versions.json" not in names
    assert not any(n.startswith(("release_repo/", ".makimura-tmp/", ".claude/")) for n in names)
    for good in ("README.md", "LICENSE", "qwen_edit.py", "patches/0001-sdcpp-qwen-edit-sycl.patch",
                 "scripts/build.bat", "ui/ArQ.UI/MainForm.cs", "tools/release_github.py"):
        assert good in names
    readme = next(f for f in snap.files if f.path == "README.md")
    assert readme.source == "release_repo/README.md"
    assert readme.data == (ROOT / "release_repo" / "README.md").read_bytes()


def test_this_repo_public_files_have_no_private_info():
    """No public file has private information (user folders, mail, LAN addresses, ssh targets, private words),

    and Japanese, model names, file names, URLs, addresses and paths are only those of tools/release_allow.toml.
    """
    snap = rg.snapshot(ROOT, rg.WORKTREE)
    assert rg.scan_public_files(ROOT, snap.files) == []


def test_allow_list_has_nothing_unused():
    """An entry that matches nothing any more is removed, so that the list stays short enough to read."""
    allow = rc.load_allow(ROOT)
    files = [f for f in rg.snapshot(ROOT, rg.WORKTREE).files if f.path != rc.ALLOW_FILE]
    rg.scan_public_files(ROOT, files, allow)
    used = {kind: {e for k, e in allow.used if k == kind} for kind in ("models", "files", "urls", "addresses", "paths")}
    for kind, names in used.items():
        assert set(getattr(allow, kind)) - names == set(), kind
    for name, rules in allow.japanese.items():
        if name.startswith("ArQ-UI.zip/"):
            continue
        for rule in rules:
            assert (("japanese", name) if isinstance(rule, dict) else ("japanese " + name, rule)) in allow.used, name


def test_release_readme_is_english_and_tells_how_to_build():
    text = (ROOT / "release_repo" / "README.md").read_text(encoding="utf-8")
    assert not re.search(r"[\u3040-\u30ff\u4e00-\u9fff]", text), "the README is English only"
    for word in ("Intel Arc", "Qwen-Image-2512", "not included", "MIT", "## Build from source", "571e42f",
                 "patches/0001-sdcpp-qwen-edit-sycl.patch", "oneAPI", "Build Tools", "scripts\\build.bat", ".NET 10"):
        assert word in text, word


@pytest.mark.parametrize("data", [
    WIN_HOME.encode(), MAC_HOME.encode(), LINUX_HOME.encode(),
    *[f"http://{ip}:3000/x".encode() for ip in LAN_IPS], f"mail {EMAIL}".encode(), f"{SSH} -N".encode(),
    f"on {WORD.upper()} only".encode(),
])
def test_scan_finds_private_info(data):
    found = rg.scan_bytes("a.txt", data, [WORD.encode()], [], text=True, strict=True)
    assert found, data


def test_scan_finds_words_in_binaries():
    needles = [WORD.encode()]
    assert rg.scan_bytes("a.exe", b"MZ\0" + WORD.encode("utf-16-le"), needles, [], text=False, strict=False)
    assert rg.scan_bytes("a.exe", b"MZ\0" + WIN_HOME.encode(), [], [], text=False, strict=False)
    assert rg.scan_bytes("a.exe", b"MZ\0" + WIN_HOME.encode("utf-16-le"), [], [], text=False, strict=False)
    # user names are searched only in text, and not inside longer words
    assert rg.scan_bytes("a.md", b"by someone.", [], [b"someone"], text=True, strict=True)
    assert rg.scan_bytes("a.md", b"by someones", [], [b"someone"], text=True, strict=True) == []


def test_scan_allows_examples():
    data = ("listen on 127.0.0.1:7861 or 0.0.0.0, e.g. " + ".".join(("192", "0", "2", "20")) + " (RFC 5737), "
            "C:" + "\\Users\\Public\\x, a.b@example.com, udn-tech@users.noreply.github.com, v1.2.3.4, "
            "ssh -L 7861:127.0.0.1:7861 host").encode()
    assert rg.scan_bytes("a.md", data, [WORD.encode()], [], text=True, strict=True) == []
    # author mail in other people's license texts is not checked
    assert rg.scan_bytes("a.txt", EMAIL.encode(), [], [], text=True, strict=True, emails=False) == []


def test_private_words_file_feeds_the_scan(tmp_path):
    (tmp_path / rg.PRIVATE_WORDS).write_text(f"# comment\n\n{WORD}  # the build PC\n")
    assert rg.private_words(tmp_path) == [WORD.encode()]
    assert WORD.encode() in rg.private_needles(tmp_path)


def test_short_words_in_binaries_need_text_around():
    word = b"qzx" + b"w"
    assert rg.scan_bytes("a.exe", b"MZ\0\x01" + word + b"\x02\0", [word], [], text=False, strict=False) == []
    assert rg.scan_bytes("a.exe", b"MZ\0 from " + word + b" server\0", [word], [], text=False, strict=False)
    assert rg.scan_bytes("a.exe", b"MZ\0" + word.decode().encode("utf-16-le"), [word], [], text=False, strict=False)


def test_words_with_equals_are_whole_words_in_text(tmp_path):
    (tmp_path / rg.PRIVATE_WORDS).write_text("=9z9z9\n")
    assert b"=9z9z9" not in rg.private_needles(tmp_path) and b"9z9z9" in rg.word_needles(tmp_path)
    words = [b"9z9z9"]
    assert rg.scan_bytes("a.py", b"x\nid 9z9z9\n", [], words, text=True, strict=True) == [
        "a.py:2: user name or private word"]
    assert rg.scan_bytes("a.lock", b"sha256:ab9z9z9cd", [], words, text=True, strict=True) == []


# Things that must not go out, one of each kind: (line to add, what the scan calls it). Put together from pieces.
KANJI = "\u65e5\u672c\u8a9e"
BAD_LINES = {
    "japanese": (f"# {KANJI}", "Japanese or Chinese text"),
    "model": ("# private-style-v3" + ".safetensors", "model name that is not allowed"),
    "gguf": ("# my model is private-Q4" + ".gguf", "model name that is not allowed"),
    "drive path": ("# in D" + ":\\Models\\mine", "path that is not allowed"),
    "drive path with /": ("# in E" + ":/work/mine", "path that is not allowed"),
    "escaped drive path": ("x = 'D" + ":\\\\Models\\\\mine'", "path that is not allowed"),
    "unix path": ("# in /Volumes" + "/disk/models", "path that is not allowed"),
    "home path": ("# in ~" + "/work/models", "path that is not allowed"),
    "share": ("# in \\" + "\\nas\\models", "path that is not allowed"),
    "missing file": ("# see private_workflow" + ".json", "file that is not in the source"),
    "missing document": ("# see docs/design" + ".md", "file that is not in the source"),
    "url": ("# see https:" + "//forge.somewhere.test/x", "URL that is not allowed"),
    "url like an allowed one": ("# see https:" + "//github.com/someone/x", "URL that is not allowed"),
    "address": ("# at 8.8" + ".4.4", "address that is not allowed"),
    "host name": ("# at buildbox" + ".local", "address that is not allowed"),
    "private word": (f"# on {WORD}", "private name, mail, address or folder"),
}


@pytest.mark.parametrize("kind", BAD_LINES)
def test_dry_run_stops_with_file_and_line(tmp_path, capsys, kind):
    """Each kind stops the release from the source and from a zip document, and is shown as file:line."""
    line, what = BAD_LINES[kind]
    root = _repo(tmp_path, {"tools/a.py": f"x = 1\n\n{line}\n"})
    dist = _make_dist(tmp_path, "v9.9.9", {"README.txt": f"hello\r\n{line}\r\n".encode()})
    assert rg.main(["--dry-run", "--dist", str(dist)], root=root) == 1
    err = capsys.readouterr().err
    assert f"tools/a.py:3: {what}" in err
    assert f"ArQ-UI-v9.9.9-windows-x64.zip:ArQ-UI-v9.9.9-windows-x64/README.txt:2: {what}" in err


@pytest.mark.parametrize("kind", ["japanese", "model", "missing file", "url", "drive path"])
def test_real_allow_list_does_not_let_them_through(kind):
    """The same with the allow list of this repository, in a public file of this repository."""
    line, what = BAD_LINES[kind]
    files = [f for f in rg.snapshot(ROOT, rg.WORKTREE).files]
    f = next(f for f in files if f.path == "qwen_edit.py")
    f.data += f"{line}\n".encode()
    found = rg.scan_public_files(ROOT, files)
    assert len(found) == 1 and found[0].startswith(f"qwen_edit.py:{f.data.count(bytes([10]))}: {what}"), found


def test_allow_list_allows_only_what_it_names(tmp_path):
    allow = rc.Allow(japanese={"a.json": [KANJI], "r.txt": [{"from": f"[{KANJI}]", "to": "[Build]"}]},
                     models=["ok" + ".gguf"], files=["made" + "*.log"], urls=["https:" + "//ok.test/a"],
                     paths=["C:" + "/tools/x"])

    def check(name, text):
        return [x.split(": ", 1)[0] for x in rc.check_text(name, text, {"here" + ".py"}, allow)]

    assert check("a.json", f"{KANJI}\n\u3042") == ["a.json:2"]
    assert check("b.json", KANJI) == ["b.json:1"]
    assert check("r.txt", f"[{KANJI}]\n{KANJI}\n[Build]\n{KANJI}") == ["r.txt:4"]
    assert check("r.txt", f"[{KANJI}]\n{KANJI}") == ["r.txt:1", "r.txt:2"]  # the section never ends
    good = "ok" + ".gguf here" + ".py made" + "1.log C:" + "\\tools\\x\\y https:" + "//ok.test/a/b"
    assert check("a.txt", good) == []
    assert check("a.txt", "ok2" + ".gguf") == check("a.txt", "C:" + "\\tools\\xy") == ["a.txt:1"]
    assert check("a.txt", "https:" + "//ok.test/ab") == ["a.txt:1"]
    assert check("a.txt", "http:" + "//127.0.0.1:7861/x http:" + "//{host}/x v1.2.3.4 192.0" + ".2.1") == []


def test_dry_run_lists_public_files_and_zips(tmp_path, capsys):
    root = _repo(tmp_path, {})
    dist = _make_dist(tmp_path, "v9.9.9", {"bin/sd-server.exe": b"MZ .\\sdcpp\\src\\x.cpp", "README.txt": b"hello"})
    assert rg.main(["--dry-run", "--dist", str(dist)], root=root) == 0
    out = capsys.readouterr().out
    assert _listed(out, "Files to send") == ["LICENSE", "README.md", "pyproject.toml", "qwen_edit.py",
                                          "scripts/build.bat"]
    assert _listed(out, "Files left out") == ["CLAUDE.md", "README.md", "makimura-versions.json",
                                            "release_private_words.txt", "release_repo/LICENSE",
                                            "release_repo/README.md"]
    assert _listed(out, "Assets of release v9.9.9") == [
        "ArQ-UI-v9.9.9-windows-x64.zip", "ArQ-UI-v9.9.9-windows-x64.zip.sha256",
        "ArQ-v9.9.9-windows-x64-sycl.zip", "ArQ-v9.9.9-windows-x64-sycl.zip.sha256",
    ]
    assert "Scan: nothing found" in out


def test_dry_run_sends_head_not_the_unfinished_work(tmp_path, capsys):
    root = _repo(tmp_path, {})
    (root / "qwen_edit.py").write_text(f"# {EMAIL}\n")
    dist = _make_dist(tmp_path, "v9.9.9", {"README.txt": b"hello"})
    assert rg.main(["--dry-run", "--dist", str(dist)], root=root) == 0
    assert "uncommitted" in capsys.readouterr().out
    snap = rg.snapshot(root, "HEAD")
    assert next(f for f in snap.files if f.path == "qwen_edit.py").data == b"print(1)\n"


@pytest.mark.parametrize("where", ["source", "source-word", "zip-doc", "zip-exe"])
def test_dry_run_stops_on_private_info(tmp_path, capsys, where):
    files = {"tools/a.py": f"# {LAN_IPS[0]}\n"} if where == "source" else {}
    if where == "source-word":
        files = {"ui/a.cs": f"// built on {WORD}\n"}
    entries = {"README.txt": b"hello", "bin/sd-server.exe": b"MZ"}
    if where == "zip-doc":
        entries["start_server.bat"] = f"set ARQ_MODEL_DIR={WORD}\\Models\r\n".encode()
    if where == "zip-exe":
        entries["bin/sd-server.exe"] = b"MZ\0" + WIN_HOME.encode()
    root = _repo(tmp_path, files)
    dist = _make_dist(tmp_path, "v9.9.9", entries)
    assert rg.main(["--dry-run", "--dist", str(dist)], root=root) == 1
    assert "cannot be sent" in capsys.readouterr().err


def test_release_repo_license_must_match(tmp_path):
    root = _repo(tmp_path, {"LICENSE": "other\n"})
    with pytest.raises(rg.ReleaseError, match="LICENSE"):
        rg.snapshot(root, "HEAD")


def test_github_commit_has_no_internal_history(tmp_path, monkeypatch):
    """main on GitHub gets one commit of the snapshot (no internal history or names); the next goes on top."""
    root = _repo(tmp_path, {"tools/b.py": "x = 1\n"})
    (root / "tools" / "b.py").write_text("x = 2\n")
    _git(root, "commit", "-q", "-am", "second")
    remote = tmp_path / "github.git"
    _git(tmp_path, "init", "-q", "--bare", "-b", "main", str(remote))
    monkeypatch.setattr(rg, "GITHUB_URL", str(remote))
    monkeypatch.setenv("GIT_CONFIG_GLOBAL", "/dev/null")

    rg.push_source(rg.snapshot(root, "HEAD"), "v9.9.9")
    log = _git(remote, "log", "--format=%H %P|%an|%ae|%ad|%s", "--date=iso", "main").splitlines()
    assert len(log) == 1
    head, rest = log[0].split(" ", 1)
    parents, name, email, date, subject = rest.split("|")
    assert parents == "" and (name, email, subject) == ("udn-tech", rg.DEFAULT_EMAIL, "ArQ v9.9.9")
    assert date.endswith("+0000")
    tree = sorted(_git(remote, "ls-tree", "-r", "--name-only", "main").split())
    assert tree == ["LICENSE", "README.md", "pyproject.toml", "qwen_edit.py", "scripts/build.bat", "tools/b.py"]
    assert _git(remote, "show", "main:tools/b.py") == "x = 2\n"
    assert _git(remote, "show", "main:README.md") == "# ArQ\n"

    (root / "qwen_edit.py").write_text("print(2)\n")
    _git(root, "commit", "-q", "-am", "third")
    rg.push_source(rg.snapshot(root, "HEAD"), "v9.9.10")
    log = _git(remote, "log", "--format=%H %P", "main").splitlines()
    assert len(log) == 2 and log[0].split()[1] == head


def test_sha256_mismatch_stops(tmp_path):
    dist = _make_dist(tmp_path, "v9.9.9", {"README.txt": b"x"})
    s = dist / f"{rg.asset_names('v9.9.9')[0]}.sha256"
    s.write_text("0" * 64 + f"  {rg.asset_names('v9.9.9')[0]}\n")
    with pytest.raises(rg.ReleaseError, match="sha256"):
        rg.collect_assets(dist, "v9.9.9")


def test_missing_zip_stops(tmp_path):
    with pytest.raises(rg.ReleaseError, match="missing"):
        rg.collect_assets(tmp_path, "v9.9.9")


def test_notices_cover_every_packed_file():
    text = NOTICES.read_text(encoding="utf-8")
    for name in ENGINE_BIN:
        assert name.lower() in text.lower(), name
    ps1 = (ROOT / "scripts" / "package.ps1").read_text(encoding="utf-8-sig")
    lic = re.findall(r"^\s+'([^']+)'\s+= Join-Path", ps1, re.M)
    lic += ["ArQ-LICENSE.txt", "stable-diffusion.cpp-LICENSE.txt", "ggml-LICENSE.txt", "intel-oneapi-license.htm"]
    lic += ["dotnet-LICENSE.txt", "dotnet-THIRD-PARTY-NOTICES.txt", "ArQ-UI.exe"]
    assert len(lic) > 20
    for name in lic:
        assert name in text, name
    assert "GPL" in text and "No file in this archive is under the GPL" in text


def test_two_runtimes_are_packed_and_documented():
    """The sd.cpp commits of both runtimes agree in the build scripts and the README, and both go into the zips."""
    guide = (ROOT / "release_repo" / "README.md").read_text(encoding="utf-8")
    for bat, key, commit in (("build.bat", "SDCPP_COMMIT", "571e42f"), ("build21.bat", "SDCPP21_COMMIT", "43c763e")):
        assert f"set {key}={commit}\r\n" in (ROOT / "scripts" / bat).read_bytes().decode("utf-8")
        assert f"`{commit}`" in guide
    engine = (ROOT / "scripts" / "package.ps1").read_text(encoding="utf-8-sig")
    ui = (ROOT / "scripts" / "package_ui.ps1").read_text(encoding="utf-8-sig")
    for name in ("sd-server-qwen21.exe", "RUNTIMES.json"):
        assert name in engine and name in ui
    for bat in ("start_server21.bat", "run_cli21.bat"):
        assert "-qwen21.exe" in (ROOT / "scripts" / "pack" / bat).read_text(encoding="utf-8")


def test_ledger_releases_with_this_script():
    ledger = json.loads((ROOT / "makimura-versions.json").read_text(encoding="utf-8"))
    assert ledger["main"]["release"] == ["python3 tools/release_github.py"]
    assert rg.read_version(ROOT) == ledger["main"]["version"]


def test_release_notes_have_hashes(tmp_path):
    dist = _make_dist(tmp_path, "v9.9.9", {"README.txt": b"x"})
    assets = rg.collect_assets(dist, "v9.9.9")
    notes = rg.release_notes("v9.9.9", assets)
    for a in assets:
        assert f"{a.sha256}  {a.path.name}" in notes


def test_bat_files_are_ascii_and_crlf():
    """Over ssh chcp 65001 may have no effect: the file is then read in the console code page, and a non-ASCII character

    at the end of a line swallows the line break (seen in v0.15.0 and v0.15.2). So every .bat in scripts is ASCII only.
    """
    bats = sorted((ROOT / "scripts").glob("*.bat")) + sorted((ROOT / "scripts" / "pack").glob("*.bat"))
    assert ROOT / "scripts" / "start_server.bat" in bats
    for path in bats:
        data = path.read_bytes()
        assert b"\r\n" in data and b"\n" not in data.replace(b"\r\n", b""), f"{path.name} must be CRLF"
        for i, line in enumerate(data.split(b"\r\n"), 1):
            assert line.isascii(), f"{path.name}:{i} is not ASCII"
