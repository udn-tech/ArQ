"""Tests of the caches (modulation values, latents of the source image) and of the files on disk.

Takes the two headers that need no GPU (arq_cache.hpp, arq_mod_file.hpp) out of the patch and builds them with
tests/cpp/arq_cache_test.cpp by clang++. Skipped without clang++.
"""

from __future__ import annotations

import shutil
import subprocess
import sys
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "tools"))

import workflow_dgl  # noqa: E402

HEADERS = ("src/core/arq_cache.hpp", "src/core/arq_mod_file.hpp")
CXX = shutil.which("clang++") or shutil.which("c++")


@pytest.mark.skipif(not CXX, reason="no clang++")
def test_caches_and_files(tmp_path):
    for path in HEADERS:
        (tmp_path / Path(path).name).write_text(workflow_dgl.header_from_patch(path=path), encoding="utf-8")
    exe = tmp_path / "arq_cache_test"
    built = subprocess.run(
        [CXX, "-std=c++17", "-O1", "-Wall", "-Wextra", "-Werror", "-Wno-format-extra-args", "-Wno-format-security",
         f"-I{tmp_path}", str(ROOT / "tests" / "cpp" / "arq_cache_test.cpp"), "-o", str(exe)],
        capture_output=True, text=True)
    assert built.returncode == 0, built.stderr
    (tmp_path / "files").mkdir()
    ran = subprocess.run([str(exe), str(tmp_path / "files")], capture_output=True, text=True)
    assert ran.returncode == 0, ran.stdout + ran.stderr
