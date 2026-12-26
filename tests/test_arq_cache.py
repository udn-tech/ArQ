"""Tests of the caches (modulation values, latents of the source image, prefix K/V) and of the files on disk.

Takes the headers that need no GPU out of the patches and builds them with the tests in tests/cpp/ by clang++:
arq_cache.hpp and arq_mod_file.hpp of the first runtime, arq_prefix_store.hpp of the one for Qwen-Image 2.1,
arq_weights.hpp, arq_pack.hpp and arq-unpack.hpp (the precision of the weights) of both.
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


# the ggml patches of the two runtimes
GGML = {workflow_dgl.PATCH: workflow_dgl.PATCH.with_name("0002-ggml-sycl-fp8-e4m3.patch"),
        workflow_dgl.PATCH21: workflow_dgl.PATCH21.with_name("0002-ggml-sycl-qwen21.patch")}
UNPACK = "src/ggml-sycl/arq-unpack.hpp"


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


@pytest.mark.skipif(not CXX, reason="no clang++")
@pytest.mark.parametrize("patch", [workflow_dgl.PATCH, workflow_dgl.PATCH21], ids=["25xx", "21"])
def test_weights(tmp_path, patch):
    (tmp_path / "arq-unpack.hpp").write_text(workflow_dgl.header_from_patch(GGML[patch], UNPACK), encoding="utf-8")
    build_and_run(tmp_path, "arq_weights_test.cpp", ("src/core/arq_weights.hpp", "src/core/arq_pack.hpp"), patch)


@pytest.mark.parametrize("header", ["arq_cache.hpp", "arq_weights.hpp", "arq_pack.hpp"])
def test_both_runtimes_have_the_same_header(header):
    one, other = (workflow_dgl.header_from_patch(patch, f"src/core/{header}")
                  for patch in (workflow_dgl.PATCH, workflow_dgl.PATCH21))
    assert one == other


def test_both_runtimes_read_the_blocks_the_same_way():
    for path in (UNPACK, "src/ggml-sycl/packed.hpp"):
        one, other = (workflow_dgl.header_from_patch(patch, path) for patch in GGML.values())
        assert one == other
