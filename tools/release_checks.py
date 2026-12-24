"""Checks of text that goes to GitHub: language, model names, file names, URLs and addresses, folder paths.

tools/release_github.py runs these on every public file and on the documents in the zips. What may appear is listed
in tools/release_allow.toml. Anything else is reported as "file:line: what", and nothing is sent. Whether to fix the
text or to allow a new name is decided by a person.
"""

from __future__ import annotations

import ipaddress
import re
import tomllib
from collections.abc import Iterable, Iterator
from dataclasses import dataclass, field
from fnmatch import fnmatchcase
from pathlib import Path, PurePosixPath

ALLOW_FILE = "tools/release_allow.toml"

# Kana, CJK characters, CJK punctuation and full-width forms
CJK_RE = re.compile("[\u3000-\u30ff\u3400-\u4dbf\u4e00-\u9fff\uf900-\ufaff\uff00-\uffef]")
MODEL_RE = re.compile(r"[A-Za-z0-9_.+*-]*\.(?:safetensors|gguf|ckpt|pth|sft)(?![A-Za-z0-9_])", re.IGNORECASE)
FILE_EXTS = ("py|cs|csproj|sln|slnx|json|ps1|bat|cmd|sh|cmake|md|txt|patch|diff|hpp|cpp|cxx|cc|h|toml|lock|yaml|yml|"
             "ini|xml|dgl|exe|dll|pdb|zip|log|csv|html|htm|rtf|pdf|png|jpg|jpeg|webp|gif|bmp|ico")
# In lower or upper case only (Mixed case, as in image.Png, is C# code)
FILE_RE = re.compile(rf"(?<![A-Za-z0-9_$*])[A-Za-z0-9_.+*-]*[A-Za-z0-9_*]\.(?:{FILE_EXTS}|TXT|MD|JSON|PNG|DLL|EXE)"
                     r"(?![A-Za-z0-9_]|\.[A-Za-z0-9])")
PLACEHOLDER_RE = re.compile(r"<[A-Za-z_ ]+>|\{[^{}\s]*\}")
URL_RE = re.compile(r"(?<![A-Za-z0-9])[a-z][a-z0-9+.-]*://[^\s\"'`<>)\\]+", re.IGNORECASE)
IPV4_RE = re.compile(r"(?<![\w.])(\d{1,3}(?:\.\d{1,3}){3})(?![\w]|\.\d)")
LOCAL_HOST_RE = re.compile(r"(?<![\w.-])[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*"
                           r"\.(?:local|lan|internal|home\.arpa|ts\.net)(?![\w.-])")
DRIVE_PATH_RE = re.compile(r"(?<![A-Za-z0-9])[A-Za-z]:(?:\\{1,2}|/)[A-Za-z0-9_%.][^\"'`|,;\r\n]*")
UNC_PATH_RE = re.compile(r"(?<![\w\\:.<>()\[\]{}%*/^$|?+-])\\\\[A-Za-z0-9][A-Za-z0-9._-]*\\[A-Za-z0-9$][^\s\"'`]*")
UNIX_PATH_RE = re.compile(r"(?<![A-Za-z0-9_.:/}\])*%~$-])/(?:Users|home|Volumes|mnt|media|opt|tmp|var|private|root|"
                          r"srv|data|etc|usr|Applications|Library|System|proc|dev)/[A-Za-z0-9_.][^\s\"'`|,;)]*")
HOME_REL_RE = re.compile(r"(?<![\w/\\.])(?:~[/\\]|%USERPROFILE%[/\\]|\$HOME/)[A-Za-z0-9_.][^\s\"'`|,;)]*",
                         re.IGNORECASE)
# Documentation addresses (RFC 5737) and names (RFC 2606)
DOC_NETS = [ipaddress.ip_network(n) for n in ("192.0.2.0/24", "198.51.100.0/24", "203.0.113.0/24")]
DOC_HOSTS = ("example.com", "example.org", "example.net")


@dataclass
class Allow:
    """The lists of release_allow.toml. used collects the entries that matched something."""

    japanese: dict[str, list] = field(default_factory=dict)
    models: list[str] = field(default_factory=list)
    files: list[str] = field(default_factory=list)
    zip_files: list[str] = field(default_factory=list)  # only in the documents of the zips
    urls: list[str] = field(default_factory=list)
    addresses: list[str] = field(default_factory=list)
    paths: list[str] = field(default_factory=list)
    others: list[str] = field(default_factory=list)
    used: set[tuple[str, str]] = field(default_factory=set)

    def match(self, kind: str, entries: Iterable[str], test) -> bool:
        for e in entries:
            if test(e):
                self.used.add((kind, e))
                return True
        return False


def load_allow(root: Path) -> Allow:
    path = root / ALLOW_FILE
    if not path.is_file():
        return Allow()
    d = tomllib.loads(path.read_text(encoding="utf-8"))
    return Allow(japanese=d.get("japanese", {}), models=d.get("models", {}).get("names", []),
                 files=[n for group, names in d.get("files", {}).items() if group != "zip" for n in names],
                 zip_files=d.get("files", {}).get("zip", []),
                 urls=d.get("urls", {}).get("prefixes", []), addresses=d.get("urls", {}).get("addresses", []),
                 paths=d.get("paths", {}).get("prefixes", []), others=d.get("others", {}).get("prefixes", []))


def _starts(text: str, prefix: str) -> bool:
    """text starts with prefix, and the prefix ends at a name boundary."""
    if not text.lower().startswith(prefix.lower()):
        return False
    rest = text[len(prefix):]
    return prefix[-1] in "/." or not rest or not (rest[0].isalnum() or rest[0] in "_-")


def file_names(paths: Iterable[str], patches: Iterable[str]) -> set[str]:
    """Lower-case names of the public files, and of the upstream files that the patches change or add."""
    names = {PurePosixPath(p).name.lower() for p in paths}
    for text in patches:
        names |= {PurePosixPath(m).name.lower() for m in re.findall(r"^(?:\+\+\+|---) [ab]/(\S+)", text, re.MULTILINE)}
    return names


def _japanese(name: str, lines: list[str], allow: Allow) -> Iterator[tuple[int, str]]:
    rules = allow.japanese.get(name, [])
    section: dict | None = None
    for no, line in enumerate(lines, 1):
        if section is not None and section["to"] in line:
            section = None
        for r in rules:
            if isinstance(r, dict) and line.strip() == r["from"] and any(r["to"] in later for later in lines[no:]):
                section = r
                allow.used.add(("japanese", name))
        m = CJK_RE.search(line)
        if not m or section is not None:
            continue
        texts = [r for r in rules if isinstance(r, str)]
        if allow.match("japanese " + name, texts, lambda r, ln=line: r == "*" or r in ln):
            continue
        yield no, f"Japanese or Chinese text: {line.strip()[:60]}"


def _model_ok(tok: str, allow: Allow) -> bool:
    return tok.startswith("*.") or tok.startswith(".") or allow.match("models", allow.models, lambda e: e == tok)


def _file_ok(tok: str, names: set[str], allow: Allow) -> bool:
    low = tok.lower().lstrip("+")
    if re.fullmatch(r"\*?\.\w+", low) or low in names:
        return True
    if "*" in low and any(fnmatchcase(n, low) for n in names):
        return True
    return allow.match("files", [*allow.files, *allow.zip_files], lambda e: fnmatchcase(low, e.lower()))


def _ip_ok(text: str) -> bool:
    try:
        ip = ipaddress.ip_address(text)
    except ValueError:
        return True  # a version number, not an address
    return ip.is_loopback or ip.is_unspecified or any(ip in n for n in DOC_NETS)


def _url_ok(url: str, allow: Allow) -> bool:
    host = re.split(r"[/?#]", url.split("://", 1)[1], maxsplit=1)[0].rsplit("@", 1)[-1]
    host = host if host.startswith("{") else host.split(":")[0]
    if host.startswith("{") or host.lower() == "localhost":
        return True
    if host.lower().endswith(".example") or host.lower() in DOC_HOSTS:
        return True
    if re.fullmatch(r"[\d.]+", host):
        return _ip_ok(host)
    return allow.match("urls", allow.urls, lambda e: _starts(url, e))


def _path_ok(path: str, allow: Allow) -> bool:
    norm = re.sub(r"/+", "/", path.replace("\\", "/"))
    return allow.match("paths", allow.paths, lambda e: _starts(norm, e))


def check_text(name: str, text: str, names: set[str], allow: Allow, *, key: str | None = None) -> list[str]:
    """Everything in a text that is not allowed, as "name:line: what".

    names are the file names that exist. key is the name in release_allow.toml when it is not name (files in a zip).
    """
    key = key or name
    if any(key.startswith(p) for p in allow.others):
        return []
    lines = text.splitlines()
    found = list(_japanese(key, lines, allow))
    is_patch = name.endswith((".patch", ".diff"))
    for no, line in enumerate(lines, 1):
        if is_patch and not line.startswith("+"):
            continue  # upstream's own lines
        plain = PLACEHOLDER_RE.sub("*", line.replace("%~dp0", " "))
        urls = [m.group(0) for m in URL_RE.finditer(line)]
        found += [(no, f"URL that is not allowed: {u}") for u in urls if not _url_ok(u, allow)]
        rest = URL_RE.sub(" ", plain)
        found += [(no, f"model name that is not allowed: {t}")
                  for t in MODEL_RE.findall(rest) if not _model_ok(t, allow)]
        found += [(no, f"file that is not in the source: {t}")
                  for t in FILE_RE.findall(rest) if not _file_ok(t, names, allow)]
        bare = URL_RE.sub(" ", line)
        hosts = [*IPV4_RE.findall(bare), *LOCAL_HOST_RE.findall(bare)]
        found += [(no, f"address that is not allowed: {t}") for t in hosts
                  if not (re.fullmatch(r"[\d.]+", t) and _ip_ok(t))
                  and not allow.match("addresses", allow.addresses, lambda e, t=t: e == t)]
        for rx in (DRIVE_PATH_RE, UNC_PATH_RE, UNIX_PATH_RE, HOME_REL_RE):
            found += [(no, f"path that is not allowed: {t.strip()[:80]}") for t in rx.findall(bare)
                      if not _path_ok(t, allow)]
    return [f"{name}:{no}: {what}" for no, what in sorted(found)]
