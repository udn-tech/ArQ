"""Tests of the caches (modulation values, latents of the source image, prefix K/V) and of the files on disk.

Takes the headers that need no GPU out of the patches and builds them with the tests in tests/cpp/ by clang++:
arq_cache.hpp and arq_mod_file.hpp of the first runtime, arq_prefix_store.hpp of the one for Qwen-Image 2.1.
Skipped without clang++.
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

CXX = shutil.which("clang++") or shutil.which("c++")


def build_and_run(tmp_path: Path, source: str, headers: tuple[str, ...], patch: Path, *args: str) -> None:
    for path in headers:
        (tmp_path / Path(path).name).write_text(workflow_dgl.header_from_patch(patch, path), encoding="utf-8")
    exe = tmp_path / Path(source).stem
    built = subprocess.run(
        [CXX, "-std=c++17", "-O1", "-Wall", "-Wextra", "-Werror", "-Wno-format-extra-args", "-Wno-format-security",
         f"-I{tmp_path}", str(ROOT / "tests" / "cpp" / source), "-o", str(exe)],
        capture_output=True, text=True)
    assert built.returncode == 0, built.stderr
    ran = subprocess.run([str(exe), *args], capture_output=True, text=True)
    assert ran.returncode == 0, ran.stdout + ran.stderr


@pytest.mark.skipif(not CXX, reason="no clang++")
def test_caches_and_files(tmp_path):
    (tmp_path / "files").mkdir()
    build_and_run(tmp_path, "arq_cache_test.cpp", ("src/core/arq_cache.hpp", "src/core/arq_mod_file.hpp"),
                  workflow_dgl.PATCH, str(tmp_path / "files"))


@pytest.mark.skipif(not CXX, reason="no clang++")
def test_prefix_store(tmp_path):
    build_and_run(tmp_path, "arq_prefix_store_test.cpp", ("src/core/arq_prefix_store.hpp",), workflow_dgl.PATCH21)


def test_both_runtimes_have_the_same_cache():
    one, other = (workflow_dgl.header_from_patch(patch, "src/core/arq_cache.hpp")
                  for patch in (workflow_dgl.PATCH, workflow_dgl.PATCH21))
    assert one == other
