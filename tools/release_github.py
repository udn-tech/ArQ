#!/usr/bin/env python3
"""Publishes a snapshot of the ArQ source and the zips to GitHub (udn-tech/ArQ). Needs only Python, git and gh.

    python3 tools/release_github.py --dry-run   # only list and check what would be sent (no network)
    python3 tools/release_github.py --prepare --from HOST:DIR   # get everything ready (sends nothing)
    python3 tools/release_github.py             # send (source snapshot to main, zips and sha256 to release v<version>)
    python3 tools/release_github.py --only README.md --only docs/x.svg --dry-run   # show what these files would change
    python3 tools/release_github.py --only README.md --only docs/x.svg             # send only these files to main

- --prepare copies the missing zips and .sha256 from DIR/v<version>/ on the build machine (HOST, with scp) to
  dist/windows/v<version>/, checks the sha256, the access of gh, the release on GitHub, and does the scan of --dry-run.
  Files that are already there are not copied again, and nothing there is overwritten. It goes through all checks and
  lists everything that is not ready at the end (exit code 1). It only reads on the build machine and on GitHub.
  Run it before sending: the release steps are --prepare first, then the sending.
- The source is the files git has in HEAD (or --rev) without the work rules and internal documents:
  CLAUDE.md, AGENTS.md, makimura-versions.json, the internal README.md, release_repo/, the private word list
  (release_private_words.txt), .makimura-tmp/ and so on.
  README.md and LICENSE at the top on GitHub are the ones in release_repo/.
- The history of the internal repository (origin) is not sent. main of GitHub is cloned to a temporary folder, its
  content is replaced by the snapshot in one commit, and that is pushed (on top of the previous release, or
  without a parent).
  The GitHub URL is used directly (no remote is added). Commit times are UTC.
- The release gets only the zips (ArQ UI and engine) and .sha256 in dist/windows/v<version>/, not older ones.
- The version is the one in pyproject.toml (it must match main.version of the ledger), or --version.
- Before sending, every file and the zips are scanned for private information. Anything found stops it:
  user folders (C:\\Users\\<name>, /Users/<name>, /home/<name>), mail, LAN addresses, ssh targets,
  the name and user of this machine, the git name and mail, the address of origin, the words in
  release_private_words.txt (names, users and folders of the work machines; that file is not sent).
- The texts are also checked by tools/release_checks.py: Japanese or Chinese text, model names, files that are not in
  the source, URLs and addresses, and folder paths. What may appear is listed in tools/release_allow.toml; anything
  else stops it and is shown with its file and line.
- Each zip must match its .sha256 and have one folder at its top: ArQ-UI for ArQ UI (its update takes no other),
  the name of the zip for the engine.
- --only sends single public files between two releases (a corrected README, a picture). They are put on top of what
  main of GitHub has now, in one commit; every other file there stays as it is. Releases, tags and zips are not looked
  at or touched. The whole snapshot is scanned first, as for a release, and the relative links of the chosen .md files
  must lead to files that GitHub then has. With --dry-run it reads GitHub, shows the difference and sends nothing.
  Paths are those on GitHub (README.md is release_repo/README.md here). The content is that of --rev, so look at the
  difference: a README may tell of a version that is not released yet.
- If the release already exists it ends when the assets are the same and stops when they differ (never overwrites).
- Needs gh, logged in with gh auth login (git pushes with the credentials of gh too).
- The commit name and mail are ARQ_GITHUB_NAME and ARQ_GITHUB_EMAIL (default udn-tech and the noreply mail of GitHub),
  never the mail of the local git.
"""

from __future__ import annotations

import argparse
import hashlib
import ipaddress
import json
import os
import posixpath
import re
import shutil
import socket
import subprocess
import sys
import tempfile
import tomllib
import zipfile
from concurrent.futures import ProcessPoolExecutor
from dataclasses import dataclass, field
from pathlib import Path, PurePosixPath
from urllib.parse import urlparse

sys.path.insert(0, str(Path(__file__).resolve().parent))
import release_checks  # noqa: E402

ROOT = Path(__file__).resolve().parent.parent
GITHUB_REPO = "udn-tech/ArQ"
GITHUB_URL = f"https://github.com/{GITHUB_REPO}.git"
GITHUB_BRANCH = "main"
RELEASE_DIR = "release_repo"
# The top folder of the ArQ UI zip (the same in scripts/package_ui.ps1 and ui/ArQ.UI.Core/Updates.cs)
UI_FOLDER = "ArQ-UI"
# For snapshot(): read the files git has from the work folder (for tests, never for sending)
WORKTREE = ":worktree"
PRIVATE_WORDS = "release_private_words.txt"
DEFAULT_NAME = "udn-tech"
DEFAULT_EMAIL = "udn-tech@users.noreply.github.com"

# What goes to the top on GitHub (from release_repo/, which has nothing else)
RELEASE_ROOT_FILES = ("README.md", "LICENSE")
# Not sent: work rules, the ledger, internal documents and the private words (anywhere), and the internal README.md
EXCLUDED_NAMES = {"CLAUDE.md", "AGENTS.md", "makimura-versions.json", PRIVATE_WORDS}
EXCLUDED_ROOT_FILES = {"README.md"}
# Folders not sent (even if git has them)
EXCLUDED_DIRS = (f"{RELEASE_DIR}/", ".makimura-tmp/", ".claude/", "dist/", "work/", "sdcpp/", "sdcpp21/")

# Read as text inside a zip
TEXT_SUFFIXES = {".txt", ".md", ".bat", ".json", ".patch", ".diff", ".htm", ".html", ".rtf", ".sha256", ".ps1"}
# Mail is not checked here (license texts and libraries of others have the mail of their authors)
EMAIL_FREE_PREFIXES = ("tools/third_party/",)
EMAIL_FREE_ZIP_DIRS = ("licenses",)
# In exe and dll files a shorter private word counts only inside readable text (a few bytes match by chance)
SHORT_WORD = 6
# Large exe and dll files are scanned side by side
PARALLEL_BYTES = 50_000_000
MAX_WORKERS = 4

# User folders of Windows, Mac and Linux (Public, Default etc. belong to nobody)
HOME_PATH_RE = re.compile(
    rb"(?:[A-Za-z]:[\\/]+Users[\\/]+|/Users/|/home/)"
    rb"(?!(?:Public|Default|All Users|Shared|runner)[\\/])[A-Za-z0-9._-]+[\\/]",
    re.IGNORECASE,
)
EMAIL_RE = re.compile(rb"[A-Za-z0-9._%+-]+@([A-Za-z0-9.-]+\.[A-Za-z]{2,})")
# Mail domains that may appear (examples and the noreply of GitHub)
ALLOWED_EMAIL_DOMAINS = {b"example.com", b"example.org", b"example.net", b"users.noreply.github.com"}
IPV4_RE = re.compile(rb"(?<![\d.])(\d{1,3}(?:\.\d{1,3}){3})(?![\d.])")
# LAN addresses are those not on the internet (RFC 1918, link-local, CGNAT, ...).
# 127.0.0.1, 0.0.0.0 and the documentation addresses (RFC 5737, 192.0.2.x etc.) may appear
NOT_LAN_NETS = [ipaddress.ip_network(n) for n in ("0.0.0.0/8", "192.0.0.0/24", "192.0.2.0/24", "198.18.0.0/15",
                                                  "198.51.100.0/24", "203.0.113.0/24")]
# Targets of ssh and scp (user@machine)
SSH_TARGET_RE = re.compile(rb"\b(?:ssh|scp)\b[^\r\n]*?\s[A-Za-z0-9._-]+@[A-Za-z0-9._-]+")


class ReleaseError(Exception):
    pass


@dataclass
class Asset:
    path: Path
    sha256: str


@dataclass
class PublicFile:
    path: str   # path on GitHub (with /)
    data: bytes
    mode: str   # git mode (100644, 100755)
    source: str  # path in this repository


@dataclass
class Snapshot:
    rev: str
    commit: str
    files: list[PublicFile]
    excluded: list[str] = field(default_factory=list)


def run(cmd: list[str], *, cwd: Path | None = None, check: bool = True,
        env: dict[str, str] | None = None) -> subprocess.CompletedProcess:
    p = subprocess.run(cmd, cwd=cwd, capture_output=True, text=True, errors="replace", env=env)
    if check and p.returncode != 0:
        msg = p.stderr.strip() or p.stdout.strip()
        raise ReleaseError(f"{' '.join(cmd[:3])} failed ({p.returncode}): {msg}")
    return p


def git_bytes(root: Path, args: list[str]) -> bytes:
    p = subprocess.run(["git", *args], cwd=root, capture_output=True)
    if p.returncode != 0:
        raise ReleaseError(f"git {' '.join(args[:2])} failed: {p.stderr.decode(errors='replace').strip()}")
    return p.stdout


def read_version(root: Path) -> str:
    version = tomllib.loads((root / "pyproject.toml").read_text(encoding="utf-8"))["project"]["version"]
    ledger = root / "makimura-versions.json"
    if ledger.exists():
        main = json.loads(ledger.read_text(encoding="utf-8")).get("main", {}).get("version")
        if main and main != version:
            raise ReleaseError(f"the ledger says version {main} but pyproject.toml says {version}")
    return version


def is_excluded(path: str) -> bool:
    p = PurePosixPath(path)
    if p.name in EXCLUDED_NAMES or path in EXCLUDED_ROOT_FILES:
        return True
    return any(path.startswith(d) for d in EXCLUDED_DIRS)


def select_public(entries: list[tuple[str, str]]) -> tuple[list[tuple[str, str]], list[str]]:
    """Split the (mode, path) list of git into what is sent (path on GitHub, path here) and what is not.

    README.md and LICENSE of release_repo/ go to the top. Anything else in release_repo/ stops it.
    """
    keep: list[tuple[str, str]] = []
    excluded: list[str] = []
    paths = {p for _, p in entries}
    for mode, path in entries:
        if mode not in ("100644", "100755"):
            raise ReleaseError(f"{path} is not a plain file (mode {mode}; links and submodules cannot be sent)")
        if path.startswith(f"{RELEASE_DIR}/"):
            name = path[len(RELEASE_DIR) + 1:]
            if name not in RELEASE_ROOT_FILES:
                only = " and ".join(RELEASE_ROOT_FILES)
                raise ReleaseError(f"{path} cannot be sent ({RELEASE_DIR}/ is only for {only})")
            excluded.append(path)
            continue
        if is_excluded(path):
            excluded.append(path)
            continue
        keep.append((path, path))
    for name in RELEASE_ROOT_FILES:
        src = f"{RELEASE_DIR}/{name}"
        if src not in paths:
            raise ReleaseError(f"{src} is missing")
        keep = [(d, s) for d, s in keep if d != name]
        keep.append((name, src))
    return sorted(keep), sorted(excluded)


def snapshot(root: Path, rev: str = "HEAD") -> Snapshot:
    """Take what is sent from the files git has in rev (unfinished work in the folder is not included).

    With WORKTREE as rev, the files in the index are read from the work folder (for tests).
    """
    entries: list[tuple[str, str]] = []
    if rev == WORKTREE:
        commit = "worktree"
        raw = git_bytes(root, ["ls-files", "-s", "-z"])
        for item in raw.split(b"\0"):
            if item:
                meta, path = item.split(b"\t", 1)
                if (root / path.decode("utf-8")).exists():
                    entries.append((meta.decode().split()[0], path.decode("utf-8")))

        def read(path: str) -> bytes:
            return (root / path).read_bytes()
    else:
        commit = git_bytes(root, ["rev-parse", "--verify", f"{rev}^{{commit}}"]).decode().strip()
        raw = git_bytes(root, ["ls-tree", "-r", "-z", "--full-tree", commit])
        shas = {}
        for item in raw.split(b"\0"):
            if item:
                meta, path = item.split(b"\t", 1)
                mode, _kind, sha = meta.decode().split()
                entries.append((mode, path.decode("utf-8")))
                shas[path.decode("utf-8")] = sha

        def read(path: str) -> bytes:
            return git_bytes(root, ["cat-file", "blob", shas[path]])
    keep, excluded = select_public(entries)
    modes = {p: m for m, p in entries}
    files = [PublicFile(dst, read(src), modes[src], src) for dst, src in keep]
    if "LICENSE" in modes and read("LICENSE") != read(f"{RELEASE_DIR}/LICENSE"):
        raise ReleaseError(f"{RELEASE_DIR}/LICENSE differs from LICENSE (copy it again)")
    return Snapshot(rev, commit, files, excluded)


def dirty_public(root: Path, snap: Snapshot) -> list[str]:
    """Files to send with uncommitted changes in the work folder (only a note: what is sent is rev)."""
    out = run(["git", "status", "--porcelain", "-z"], cwd=root).stdout
    names = [e[3:] for e in out.split("\0") if len(e) > 3]
    sources = {f.source for f in snap.files}
    return sorted(n for n in names if n in sources)


def asset_names(tag: str) -> list[str]:
    return [f"ArQ-UI-{tag}-windows-x64.zip", f"ArQ-{tag}-windows-x64-sycl.zip"]


def top_folder(name: str) -> str:
    """The one folder a zip must have at its top. That of ArQ UI has no version: its update takes only this one."""
    return UI_FOLDER if name.startswith("ArQ-UI-") else name.removesuffix(".zip")


def file_sha256(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def check_asset(dist: Path, name: str) -> Asset:
    """Check one zip in dist: it matches its .sha256 and has only its own folder at the top."""
    z = dist / name
    s = dist / f"{name}.sha256"
    if not z.is_file():
        raise ReleaseError(f"missing: {z} (make it with package.bat / package_ui.bat on Windows, then run --prepare)")
    if not s.is_file():
        raise ReleaseError(f"missing: {s}")
    fields = s.read_text(encoding="utf-8").split()
    if len(fields) < 2 or fields[1].lstrip("*") != name:
        raise ReleaseError(f"{s.name} is malformed: {' '.join(fields)}")
    actual = file_sha256(z)
    if fields[0].lower() != actual:
        raise ReleaseError(f"sha256 of {name} does not match: {actual} (.sha256 says {fields[0]})")
    top = top_folder(name) + "/"
    try:
        with zipfile.ZipFile(z) as zf:
            names = zf.namelist()
        other = [n for n in names if not n.startswith(top)] if names else ["(empty)"]
        if other:
            raise ReleaseError(f"{name} must have only the folder {top} at its top: {', '.join(other[:3])}")
    except zipfile.BadZipFile as e:
        raise ReleaseError(f"{name} is not a zip: {e}") from e
    return Asset(z, actual)


def collect_assets(dist: Path, tag: str) -> list[Asset]:
    """Check the zips (ArQ UI and engine) in dist/windows/v<version>/ and their .sha256."""
    return [check_asset(dist, name) for name in asset_names(tag)]


def upload_names(tag: str) -> list[str]:
    """The four files of a release: each zip and its .sha256."""
    return [n for name in asset_names(tag) for n in (name, f"{name}.sha256")]


# Never asks for a password, and gives up when the machine does not answer
SSH_OPTIONS = ["-o", "BatchMode=yes", "-o", "ConnectTimeout=15", "-o", "ServerAliveInterval=15"]


def parse_source(source: str) -> tuple[str, str]:
    """HOST:DIR of --from (DIR has a folder v<version> for each version)."""
    host, sep, folder = source.partition(":")
    if not sep or not host or host.startswith("-") or not folder:
        raise ReleaseError("--from must be HOST:DIR")
    return host, folder.rstrip("/")


def fetch_missing(dist: Path, tag: str, source: str | None) -> list[str]:
    """Copy the files of the release that dist does not have from the build machine. Returns what went wrong.

    A file is copied under another name first and gets its own name only when the copy is complete, so a broken copy
    never looks like a file that is already there. A copied zip that does not match its .sha256 is not kept.
    """
    for n in upload_names(tag):
        if (dist / n).is_file():
            print(f"  already there: {n}")
    missing = [n for n in upload_names(tag) if not (dist / n).is_file()]
    if not missing:
        return []
    if source is None:
        return [f"missing: {dist / n} (give --from to copy it)" for n in missing]
    host, folder = parse_source(source)
    p = run(["ssh", "-n", *SSH_OPTIONS, host, "exit"], check=False)
    if p.returncode != 0:
        why = p.stderr.strip() or f"exit code {p.returncode}"
        return [f"cannot connect to {host}: {why}", *(f"missing: {dist / n} (not copied)" for n in missing)]
    dist.mkdir(parents=True, exist_ok=True)
    problems = []
    # The small .sha256 come first, so that each zip can be checked before it gets its name
    for name in sorted(missing, key=lambda n: not n.endswith(".sha256")):
        part = dist / f"{name}.part"
        print(f"  copying: {name}", flush=True)
        try:
            p = run(["scp", "-q", *SSH_OPTIONS, f"{host}:{folder}/{tag}/{name}", str(part)], check=False)
            if p.returncode != 0 or not part.is_file():
                why = p.stderr.strip() or f"exit code {p.returncode}"
                problems.append(f"missing: {dist / name} (cannot copy it from {folder}/{tag}: {why})")
                continue
            listed = dist / f"{name}.sha256"
            if listed.is_file():
                want = (listed.read_text(encoding="utf-8").split() or [""])[0]
                actual = file_sha256(part)
                if want.lower() != actual:
                    problems.append(f"sha256 of the copied {name} does not match: {actual} (.sha256 says {want}); "
                                    "not kept")
                    continue
            part.rename(dist / name)
        finally:
            part.unlink(missing_ok=True)
    return problems


def private_words(root: Path) -> list[bytes]:
    """The words in release_private_words.txt (one per line, # starts a comment). They are private and not sent.

    A word that starts with = is searched only in text and as a whole word (for words that hashes contain by chance).
    """
    path = root / PRIVATE_WORDS
    if not path.is_file():
        return []
    words = []
    for line in path.read_text(encoding="utf-8").splitlines():
        w = line.split("#", 1)[0].strip()
        if w:
            words.append(w.encode())
    return words


def private_needles(root: Path) -> list[bytes]:
    """Names, mail and addresses, from the local settings and release_private_words.txt (never written here)."""
    needles: set[bytes] = {w for w in private_words(root) if not w.startswith(b"=")}
    for key in ("user.email", "user.name"):
        v = run(["git", "config", "--get", key], cwd=root, check=False).stdout.strip()
        if v:
            needles.add(v.encode())
    origin = run(["git", "remote", "get-url", "origin"], cwd=root, check=False).stdout.strip()
    if "://" in origin:
        u = urlparse(origin)
        if u.hostname and u.hostname not in ("github.com", "localhost"):
            needles.add(u.hostname.encode())
            if u.port:
                needles.add(f"{u.hostname}:{u.port}".encode())
    elif "@" in origin and ":" in origin:  # git@host:path
        host = origin.split("@", 1)[1].split(":", 1)[0]
        if host not in ("github.com", "localhost"):
            needles.add(host.encode())
    host = socket.gethostname().split(".")[0]
    if host and host.lower() != "localhost":
        needles.add(host.encode())
    home = str(Path.home())
    if home not in ("/", ""):
        needles.add(home.encode())
    return sorted(n for n in needles if len(n) >= 4)


def word_needles(root: Path) -> list[bytes]:
    """Searched only in text and as whole words: the local user name (it is short) and the =words of the word list."""
    user = os.environ.get("USER") or os.environ.get("USERNAME") or ""
    words = [w[1:] for w in private_words(root) if w.startswith(b"=") and len(w) > 1]
    return [*([user.encode()] if len(user) >= 3 else []), *words]


def _strings(data: bytes) -> bytes:
    """The readable ASCII and UTF-16 strings (4 characters or more) in an exe or dll, one per line, in lower case."""
    ascii_runs = re.findall(rb"[\x20-\x7e]{4,}", data)
    wide_runs = re.findall(rb"(?:[\x20-\x7e]\0){4,}", data)
    return b"\n".join([*ascii_runs, b"\n".join(wide_runs).replace(b"\0", b"")]).lower()


def _in_binary(data: bytes, strings: bytes, needle: bytes) -> bool:
    """strings are those of data. Private words have 4 characters or more, so an ASCII one is always inside a string."""
    n = needle.lower()
    if not n.isascii():
        return needle in data or needle.decode("utf-8", "ignore").encode("utf-16-le") in data
    if len(n) >= SHORT_WORD or n not in strings:
        return n in strings
    if n.decode().encode("utf-16-le") in data.lower():
        return True
    around = rb"[\x20-\x7e]{0,8}"
    return any(len(m.group(0)) >= len(n) + 6 for m in re.finditer(around + re.escape(n) + around, strings))


def _is_lan_ip(s: bytes) -> bool:
    try:
        ip = ipaddress.ip_address(s.decode())
    except ValueError:
        return False
    if ip.is_loopback or ip.is_multicast or ip.is_reserved or ip.is_unspecified:
        return False
    return not ip.is_global and not any(ip in net for net in NOT_LAN_NETS)


def is_text(data: bytes) -> bool:
    return b"\0" not in data[:8192]


def scan_bytes(
    name: str, data: bytes, needles: list[bytes], words: list[bytes], *, text: bool, strict: bool,
    emails: bool = True,
) -> list[str]:
    """What was found, by kind, without showing it. In text, every line that has something is given (name:line).

    strict is for text (also checks mail, LAN addresses, ssh targets). emails=False is for license texts of others.
    """
    if text:
        # Most files have nothing: look at the whole first, and line by line only when there is something
        if not _scan_blob(data, needles, words, text=True, strict=strict, emails=emails):
            return []
        lines = data.splitlines()
        return [f"{name}:{no}: {kind}" for no, line in enumerate(lines, 1)
                for kind in _scan_blob(line, needles, words, text=True, strict=strict, emails=emails)]
    return [f"{name}: {kind}" for kind in _scan_blob(data, needles, words, text=False, strict=strict, emails=emails)]


def _scan_blob(data: bytes, needles: list[bytes], words: list[bytes], *, text: bool, strict: bool,
               emails: bool) -> list[str]:
    found = []
    low = data.lower() if text else _strings(data)
    if HOME_PATH_RE.search(low):
        found.append("path in a user folder")
    if any(n.lower() in low if text else _in_binary(data, low, n) for n in needles):
        found.append("private name, mail, address or folder")
    if text and any(re.search(rb"(?<![A-Za-z0-9])" + re.escape(w) + rb"(?![A-Za-z0-9])", data, re.IGNORECASE)
                    for w in words):
        found.append("user name or private word")
    if strict:
        if emails and any(m.group(1).lower() not in ALLOWED_EMAIL_DOMAINS for m in EMAIL_RE.finditer(data)):
            found.append("mail address")
        if any(_is_lan_ip(m.group(1)) for m in IPV4_RE.finditer(data)):
            found.append("LAN address")
        if SSH_TARGET_RE.search(data):
            found.append("ssh target")
    return found


def _decode(data: bytes) -> str:
    return data.decode("utf-8-sig", "replace")


def known_names(files: list[PublicFile]) -> set[str]:
    """Names of the public files and of the upstream files in the patches (what a text may mention)."""
    return release_checks.file_names([f.path for f in files],
                                     [_decode(f.data) for f in files if f.path.endswith(".patch")])


def scan_public_files(root: Path, files: list[PublicFile], allow: release_checks.Allow | None = None) -> list[str]:
    needles, words = private_needles(root), word_needles(root)
    allow = allow or release_checks.load_allow(root)
    names = known_names(files)
    found = []
    for f in files:
        text = is_text(f.data)
        emails = not f.source.startswith(EMAIL_FREE_PREFIXES)
        # The name itself is sent too
        found += [f"{x} (in the file name)" for x in
                  scan_bytes(f.path, f.path.encode(), needles, words, text=True, strict=False)]
        found += scan_bytes(f.path, f.data, needles, words, text=text, strict=text, emails=emails)
        if text:
            found += release_checks.check_text(f.path, _decode(f.data), names, allow)
    return found


def zip_key(zip_name: str, inner: str) -> str:
    """The name of a zip document in release_allow.toml: "ArQ-UI.zip/README.txt" (no version, no top folder)."""
    kind = "ArQ-UI.zip" if zip_name.startswith("ArQ-UI-") else "ArQ.zip"
    return f"{kind}/{inner.split('/', 1)[-1]}"


def _scan_zip_binary(job: tuple[Path, str, list[bytes], list[bytes]]) -> list[str]:
    path, inner, needles, words = job
    with zipfile.ZipFile(path) as z:
        return scan_bytes("", z.read(inner), needles, words, text=False, strict=False)


def scan_zips(root: Path, paths: list[Path], names: set[str] | None = None,
              allow: release_checks.Allow | None = None) -> list[str]:
    """Inside the zips: documents are strict; exe and dll are checked for folder paths and private words.

    names are the file names of the source. The files of each zip are added to them.
    """
    needles, words = private_needles(root), word_needles(root)
    allow = allow or release_checks.load_allow(root)
    found = []
    binaries: dict[tuple[int, int], list[tuple[Path, str]]] = {}  # the same exe is in both zips: scanned once
    for path in paths:
        with zipfile.ZipFile(path) as z:
            infos = [i for i in z.infolist() if not i.is_dir()]
            known = (names or set()) | {PurePosixPath(i.filename).name.lower() for i in infos}
            for info in infos:
                inner = PurePosixPath(info.filename)
                if inner.suffix.lower() not in TEXT_SUFFIXES:
                    binaries.setdefault((info.CRC, info.file_size), []).append((path, info.filename))
                    continue
                name = f"{path.name}:{info.filename}"
                emails = not any(part in EMAIL_FREE_ZIP_DIRS for part in inner.parts[:-1])
                data = z.read(info)
                found += scan_bytes(name, data, needles, words, text=True, strict=True, emails=emails)
                if emails:  # license texts of others are not ours to change
                    found += release_checks.check_text(name, _decode(data), known, allow,
                                                       key=zip_key(path.name, info.filename))
    order = sorted(binaries, key=lambda k: -k[1])
    jobs = [(*binaries[k][0], needles, words) for k in order]
    results = None
    if sum(size for _, size in order) > PARALLEL_BYTES:
        try:
            with ProcessPoolExecutor(max_workers=MAX_WORKERS) as pool:
                results = list(pool.map(_scan_zip_binary, jobs))
        except PermissionError:  # a sandbox may not allow the semaphores of the pool
            pass
    if results is None:
        results = [_scan_zip_binary(j) for j in jobs]
    for k, kinds in zip(order, results, strict=True):
        found += [f"{path.name}:{inner}{kind}" for path, inner in binaries[k] for kind in kinds]
    return found


def release_notes(tag: str, assets: list[Asset]) -> str:
    sums = "\n".join(f"{a.sha256}  {a.path.name}" for a in assets)
    return (
        f"ArQ {tag}\n\n"
        f"- `{asset_names(tag)[0]}`: ArQ UI, the Windows app (the engine is inside). Start here.\n"
        f"- `{asset_names(tag)[1]}`: the engine only (`sd-server`).\n\n"
        "Needs Windows 11 x64 and an Intel Arc GPU. Model weights are not included; see the README.\n\n"
        f"SHA-256:\n\n```\n{sums}\n```\n"
    )


def print_plan(tag: str, snap: Snapshot, source_version: str | None, assets: list[Asset]) -> None:
    print(f"To: {GITHUB_URL} ({GITHUB_BRANCH}), release {tag}")
    print(f"Source: snapshot of {snap.rev} ({snap.commit[:12]}) as one new commit, without the internal history")
    if source_version and f"v{source_version}" != tag:
        print(f"  note: the source is version {source_version}, the release is {tag} (chosen with --version)")
    print(f"Files to send ({len(snap.files)}):")
    for f in snap.files:
        note = f"  <- {f.source}" if f.source != f.path else ""
        print(f"  {f.path}{note}")
    print(f"Files left out ({len(snap.excluded)}):")
    for p in snap.excluded:
        print(f"  - {p}")
    print(f"Assets of release {tag}:")
    for a in assets:
        print(f"  {a.path.name}  {a.path.stat().st_size:,} bytes  sha256 {a.sha256}")
        print(f"  {a.path.name}.sha256")


def gh(args: list[str], *, check: bool = True) -> subprocess.CompletedProcess:
    if shutil.which("gh") is None:
        raise ReleaseError("gh is missing (install it, then gh auth login)")
    return run(["gh", *args], check=check)


def existing_release(tag: str) -> list[str] | None:
    p = gh(["release", "view", tag, "--repo", GITHUB_REPO, "--json", "assets"], check=False)
    if p.returncode != 0:
        if "not found" in (p.stderr + p.stdout).lower():
            return None
        raise ReleaseError(f"cannot look at the release: {p.stderr.strip()}")
    return sorted(a["name"] for a in json.loads(p.stdout).get("assets", []))


def already_released(tag: str) -> bool:
    """True when GitHub has the release with the same files. Stops when it has other files (never overwritten)."""
    have = existing_release(tag)
    if have is None:
        return False
    if have != sorted(upload_names(tag)):
        raise ReleaseError(f"release {tag} already exists with other assets (never overwritten): {have}")
    return True


def check_github_access() -> None:
    """gh is logged in and may push to the repository (only reads)."""
    p = gh(["api", f"repos/{GITHUB_REPO}", "--jq", ".permissions.push"], check=False)
    if p.returncode != 0:
        raise ReleaseError(f"gh cannot use {GITHUB_REPO} (gh auth login?): {p.stderr.strip() or p.stdout.strip()}")
    if p.stdout.strip() != "true":
        raise ReleaseError(f"the account of gh may not push to {GITHUB_REPO}")


def prepare(root: Path, tag: str, dist: Path, rev: str, source: str | None) -> int:
    """Get everything ready for sending, and list all that is not ready at once. Sends nothing."""
    problems: list[str] = []

    def step(func, *args):
        try:
            return func(*args)
        except ReleaseError as e:
            problems.append(str(e))
            return None

    print(f"Prepare release {tag} in {dist}")
    print("1. Files")
    problems += step(fetch_missing, dist, tag, source) or []
    assets = []
    for name in asset_names(tag):
        # What is missing is in the list already
        if (dist / name).is_file() and (dist / f"{name}.sha256").is_file():
            asset = step(check_asset, dist, name)
            if asset:
                assets.append(asset)
                print(f"  sha256 matches: {name}  {asset.sha256}")
    print("2. GitHub")
    before = len(problems)
    step(check_github_access)
    if len(problems) == before:
        there = step(already_released, tag)
        if there is not None:
            print(f"  gh may push to {GITHUB_REPO}; release {tag} "
                  + ("is already there with the same files (sending will do nothing)" if there else "is not there yet"))
    print("3. Scan")
    snap = step(snapshot, root, rev)
    found: list[str] = []
    if snap:
        print(f"  source: {len(snap.files)} files of {snap.rev} ({snap.commit[:12]})")
        version = source_version(snap)
        if version and f"v{version}" != tag:
            print(f"  note: the source is version {version}, the release is {tag} (chosen with --version)")
        dirty = dirty_public(root, snap) if rev == "HEAD" else []
        if dirty:
            print(f"  note: uncommitted changes, not sent: {', '.join(dirty)}")
        allow = release_checks.load_allow(root)
        found = scan_public_files(root, snap.files, allow)
        found += scan_zips(root, [a.path for a in assets], known_names(snap.files), allow)
        problems += [f"cannot be sent: {x}" for x in found]
        print(f"  {len(found)} things that cannot be sent in the source and {len(assets)} zips")
    if problems:
        raise ReleaseError(f"release {tag} is not ready (nothing was sent):\n  " + "\n  ".join(problems))
    print(f"Ready: release {tag} can be sent (nothing was sent yet)")
    return 0


def write_files(repo: Path, files: list[PublicFile]) -> None:
    for f in files:
        dst = repo / f.path
        dst.parent.mkdir(parents=True, exist_ok=True)
        dst.write_bytes(f.data)
        dst.chmod(0o755 if f.mode == "100755" else 0o644)


def write_snapshot(repo: Path, files: list[PublicFile]) -> None:
    """Empty repo (except .git) and put the files of the snapshot there."""
    for p in repo.iterdir():
        if p.name != ".git":
            shutil.rmtree(p) if p.is_dir() else p.unlink()
    write_files(repo, files)


# git reads and pushes with the credentials of gh (the local git settings stay as they are)
GH_CREDENTIALS = ["-c", "credential.helper=", "-c", "credential.helper=!gh auth git-credential"]


def clone_github(repo: Path) -> bool:
    """Clone GitHub to repo with its main checked out. False when GitHub has no main yet (repo is then empty)."""
    run(["git", *GH_CREDENTIALS, "clone", "--quiet", GITHUB_URL, str(repo)])
    verify = ["git", "rev-parse", "--verify", "--quiet", f"origin/{GITHUB_BRANCH}"]
    if run(verify, cwd=repo, check=False).returncode == 0:
        run(["git", "checkout", "--quiet", "-B", GITHUB_BRANCH, f"origin/{GITHUB_BRANCH}"], cwd=repo)
        return True
    run(["git", "checkout", "--quiet", "--orphan", GITHUB_BRANCH], cwd=repo)
    return False


def commit_and_push(repo: Path, message: str) -> None:
    """Commit what is staged in the clone and push it to main (only main, never forced)."""
    name = os.environ.get("ARQ_GITHUB_NAME", DEFAULT_NAME)
    email = os.environ.get("ARQ_GITHUB_EMAIL", DEFAULT_EMAIL)
    env = {**os.environ, "TZ": "UTC", "GIT_AUTHOR_NAME": name, "GIT_AUTHOR_EMAIL": email,
           "GIT_COMMITTER_NAME": name, "GIT_COMMITTER_EMAIL": email}
    run(["git", "-c", f"user.name={name}", "-c", f"user.email={email}", "-c", "commit.gpgsign=false",
         "commit", "--quiet", "-m", message], cwd=repo, env=env)
    run(["git", *GH_CREDENTIALS, "push", "--quiet", "origin", f"HEAD:{GITHUB_BRANCH}"], cwd=repo)


def push_source(snap: Snapshot, tag: str) -> None:
    with tempfile.TemporaryDirectory(prefix="arq-github-") as tmp:
        repo = Path(tmp) / "repo"
        clone_github(repo)
        write_snapshot(repo, snap.files)
        run(["git", "add", "--all"], cwd=repo)
        if not run(["git", "status", "--porcelain"], cwd=repo).stdout.strip():
            print(f"{GITHUB_BRANCH} already has the same content (no commit)")
            return
        commit_and_push(repo, f"ArQ {tag}")
        print(f"sent to {GITHUB_BRANCH}: {len(snap.files)} files")


def choose_files(snap: Snapshot, paths: list[str]) -> list[PublicFile]:
    """The public files with these paths on GitHub. Stops at a path that is not sent in a release either."""
    public = {f.path: f for f in snap.files}
    unknown = sorted(set(paths) - set(public))
    if unknown:
        raise ReleaseError(f"not a public file of {snap.rev} (--only takes paths on GitHub): {', '.join(unknown)}")
    return [public[p] for p in sorted(set(paths))]


def broken_links(files: list[PublicFile], there: set[str]) -> list[str]:
    """Relative links of the .md files that lead to nothing. there are the paths that GitHub has afterwards."""
    known = there | {str(d) for p in there for d in PurePosixPath(p).parents}
    found = []
    for f in files:
        if not f.path.endswith(".md"):
            continue
        for link in re.findall(r"\]\(([^)#\s]+)[^)]*\)", _decode(f.data)):
            target = posixpath.normpath(posixpath.join(posixpath.dirname(f.path), link))
            if not re.match(r"[a-z][a-z0-9+.-]*:", link, re.IGNORECASE) and target not in known:
                found.append(f"{f.path}: link to a file that GitHub would not have: {link}")
    return found


def send_only(root: Path, rev: str, paths: list[str], *, dry_run: bool) -> int:
    """Put the chosen public files on top of main of GitHub, or only show the difference (dry_run).

    Does not look at releases, tags or zips.
    """
    snap = snapshot(root, rev)
    files = choose_files(snap, paths)
    print(f"To: {GITHUB_URL} ({GITHUB_BRANCH}), only these files of {snap.rev} ({snap.commit[:12]}):")
    for f in files:
        print(f"  {f.path}" + (f"  <- {f.source}" if f.source != f.path else ""))
    dirty = set(dirty_public(root, snap)) & {f.source for f in files} if rev == "HEAD" else set()
    if dirty:
        print(f"note: uncommitted changes, not sent ({rev} is sent): {', '.join(sorted(dirty))}")
    found = scan_public_files(root, snap.files)
    if found:
        raise ReleaseError("found things that cannot be sent:\n  " + "\n  ".join(found))
    print(f"Scan: nothing found in the {len(snap.files)} source files")
    with tempfile.TemporaryDirectory(prefix="arq-github-") as tmp:
        repo = Path(tmp) / "repo"
        if not clone_github(repo):
            raise ReleaseError(f"GitHub has no {GITHUB_BRANCH} yet (send a release first)")
        base = run(["git", "log", "-1", "--format=%h %s"], cwd=repo).stdout.strip()
        write_files(repo, files)
        run(["git", "add", "--force", "--", *[f.path for f in files]], cwd=repo)
        there = {p for p in run(["git", "ls-files", "-z"], cwd=repo).stdout.split("\0") if p}
        broken = broken_links(files, there)
        if broken:
            raise ReleaseError("links that would be broken (add the files with --only):\n  " + "\n  ".join(broken))
        diff = ["git", "diff", "--cached", "--no-ext-diff", "--no-color", "--no-renames"]
        changed = [p for p in run([*diff, "--name-only", "-z"], cwd=repo).stdout.split("\0") if p]
        if not changed:
            print(f"{GITHUB_BRANCH} already has the same content (nothing to do)")
            return 0
        print(f"Changes on top of {base} ({len(changed)} files):")
        print(run([*diff, "--stat", "--patch"], cwd=repo).stdout)
        if dry_run:
            print("(--dry-run: nothing was sent)")
            return 0
        commit_and_push(repo, f"Update {', '.join(changed)}")
        print(f"sent to {GITHUB_BRANCH}: {', '.join(changed)} (releases, tags and zips were not touched)")
    return 0


def create_release(tag: str, assets: list[Asset]) -> None:
    with tempfile.TemporaryDirectory(prefix="arq-notes-") as tmp:
        notes = Path(tmp) / "notes.md"
        notes.write_text(release_notes(tag, assets), encoding="utf-8")
        uploads = [str(assets[0].path.with_name(n)) for n in upload_names(tag)]
        gh(["release", "create", tag, *uploads, "--repo", GITHUB_REPO, "--target", GITHUB_BRANCH,
            "--title", f"ArQ {tag}", "--notes-file", str(notes)])
    print(f"made release {tag}: https://github.com/{GITHUB_REPO}/releases/tag/{tag}")


def source_version(snap: Snapshot) -> str | None:
    for f in snap.files:
        if f.path == "pyproject.toml":
            return tomllib.loads(f.data.decode("utf-8"))["project"]["version"]
    return None


def main(argv: list[str] | None = None, *, root: Path = ROOT) -> int:
    ap = argparse.ArgumentParser(description="Publish a snapshot of the ArQ source and the zips to GitHub")
    mode = ap.add_mutually_exclusive_group()
    mode.add_argument("--dry-run", action="store_true", help="only list and check what would be sent")
    mode.add_argument("--prepare", action="store_true",
                      help="copy the missing files, check everything, and list what is not ready (sends nothing)")
    ap.add_argument("--from", dest="source", metavar="HOST:DIR",
                    help="with --prepare: where the build machine keeps the zips (DIR/v<version>/), for scp")
    ap.add_argument("--version", help="version of the release (default: pyproject.toml), e.g. 0.15.0")
    ap.add_argument("--dist", type=Path, help="folder of the zips (default dist/windows/v<version>/)")
    ap.add_argument("--rev", default="HEAD", help="commit of the source to send (default HEAD)")
    ap.add_argument("--only", action="append", metavar="PATH",
                    help="send only this public file (its path on GitHub, can be repeated) on top of what GitHub has; "
                         "no release, tag or zip is touched. With --dry-run: show the difference")
    args = ap.parse_args(argv)
    if args.source and not args.prepare:
        ap.error("--from is only for --prepare")
    if args.only and (args.prepare or args.version or args.dist):
        ap.error("--only is about single files, not a release (no --prepare, --version or --dist)")
    try:
        if args.only:
            return send_only(root, args.rev, args.only, dry_run=args.dry_run)
        version = (args.version or read_version(root)).removeprefix("v")
        tag = f"v{version}"
        dist = args.dist or root / "dist" / "windows" / tag
        if args.prepare:
            return prepare(root, tag, dist, args.rev, args.source)
        snap = snapshot(root, args.rev)
        assets = collect_assets(dist, tag)
        print_plan(tag, snap, source_version(snap), assets)
        dirty = dirty_public(root, snap) if args.rev == "HEAD" else []
        if dirty:
            print(f"note: uncommitted changes, not sent ({args.rev} is sent): {', '.join(dirty)}")
        allow = release_checks.load_allow(root)
        found = scan_public_files(root, snap.files, allow)
        found += scan_zips(root, [a.path for a in assets], known_names(snap.files), allow)
        if found:
            raise ReleaseError("found things that cannot be sent:\n  " + "\n  ".join(found))
        print("Scan: nothing found in the source files and the zips")
        if args.dry_run:
            print("(--dry-run: nothing was sent)")
            return 0
        if already_released(tag):
            print(f"release {tag} already exists with the same assets (nothing to do)")
            return 0
        push_source(snap, tag)
        create_release(tag, assets)
        return 0
    except ReleaseError as e:
        print(f"release_github: {e}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
