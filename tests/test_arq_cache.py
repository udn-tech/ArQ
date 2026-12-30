"""Tests of the caches (modulation values, latents of the source image, prefix K/V) and of the files on disk.

Takes the headers that need no GPU out of the patches and builds them with the tests in tests/cpp/ by clang++:
arq_cache.hpp and arq_mod_file.hpp of the first runtime, arq_prefix_store.hpp, arq_uni_pc.hpp (the sampler of
Wan 2.2 5B) and arq-inputs.hpp (the 2-byte copies of activations) of the one for Qwen-Image 2.1,
arq_weights.hpp, arq_pack.hpp and arq-unpack.hpp (the precision of the weights) and arq_replaced.hpp (the models a job
replaces) of both.
Skipped without clang++.
"""

from __future__ import annotations

import json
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
def test_uni_pc_matches_comfyui(tmp_path):
    data = json.loads((ROOT / "tests" / "comfyui_uni_pc.json").read_text(encoding="utf-8"))
    numbers = [len(data["start"]), *data["start"]]
    for steps, run in data["runs"].items():
        numbers += [steps, *run["sigmas"], *run["result"]]
    path = tmp_path / "runs"
    path.write_text(" ".join(map(str, numbers)), encoding="utf-8")
    build_and_run(tmp_path, "arq_uni_pc_test.cpp", ("src/runtime/arq_uni_pc.hpp",), workflow_dgl.PATCH21, str(path))


@pytest.mark.skipif(not CXX, reason="no clang++")
@pytest.mark.parametrize("patch", [workflow_dgl.PATCH, workflow_dgl.PATCH21], ids=["25xx", "21"])
def test_weights(tmp_path, patch):
    (tmp_path / "arq-unpack.hpp").write_text(workflow_dgl.header_from_patch(GGML[patch], UNPACK), encoding="utf-8")
    build_and_run(tmp_path, "arq_weights_test.cpp", ("src/core/arq_weights.hpp", "src/core/arq_pack.hpp"), patch)


@pytest.mark.skipif(not CXX, reason="no clang++")
@pytest.mark.parametrize("patch", [workflow_dgl.PATCH, workflow_dgl.PATCH21], ids=["25xx", "21"])
def test_replaced_models(tmp_path, patch):
    build_and_run(tmp_path, "arq_replaced_test.cpp", ("src/core/arq_replaced.hpp",), patch)


@pytest.mark.parametrize("patch", [workflow_dgl.PATCH, workflow_dgl.PATCH21], ids=["25xx", "21"])
def test_replaced_models_go_before_the_new_weights_are_read(patch):
    """The release stands after the models of the job are known and before the memory is planned for their weights."""
    added = [line[1:] for line in patch.read_text(encoding="utf-8").split("diff --git a/src/dgl/run_plan.cpp ")[1]
             .split("\ndiff --git ")[0].splitlines() if line[:1] in "+ " and line[:3] != "+++"]
    text = "\n".join(added)
    release = text.index("arq_release_replaced(job, unknown)")
    assert text.index("job.push_back") < release < text.index("update_budgets();")
    context = patch.read_text(encoding="utf-8").split("diff --git a/src/dgl/context.cpp ")[1].split("\ndiff --git ")[0]
    release = context[context.index("void Context::arq_release_replaced"):]
    # the device has finished before anything goes
    assert release.index("ggml_backend_synchronize(") < release.index("resources.erase(") < release.index("LOG_INFO(")


@pytest.mark.skipif(not CXX, reason="no clang++")
def test_frame_window_and_kept_weights(tmp_path):
    """Only self-attention gets a window, also when a video has as many tokens as the text; a copy goes when safe."""
    kept = workflow_dgl.header_from_patch(GGML[workflow_dgl.PATCH21], "src/ggml-sycl/arq-kept.hpp")
    (tmp_path / "arq-kept.hpp").write_text(kept, encoding="utf-8")
    build_and_run(tmp_path, "arq_frame_window_test.cpp", ("src/model/diffusion/arq_frame_window.hpp",),
                  workflow_dgl.PATCH21)


@pytest.mark.skipif(not CXX, reason="no clang++")
def test_kept_inputs(tmp_path):
    """The 2-byte copy of an activation reaches all its readers while another thread uploads weights."""
    (tmp_path / "arq-inputs.hpp").write_text(
        workflow_dgl.header_from_patch(GGML[workflow_dgl.PATCH21], "src/ggml-sycl/arq-inputs.hpp"), encoding="utf-8")
    build_and_run(tmp_path, "arq_inputs_test.cpp", (), workflow_dgl.PATCH21)


def test_kept_inputs_live_as_long_as_one_graph():
    """No count of writes shared by all threads: an upload in the middle of a graph took copies from their readers."""
    patch = GGML[workflow_dgl.PATCH21].read_text(encoding="utf-8")
    assert "write_gen" not in patch and "arq_buffer_written" not in patch
    backend = patch.split("diff --git a/src/ggml-sycl/ggml-sycl.cpp ")[1].split("\ndiff --git ")[0]
    begin, fuse, end = (backend.index(f"+{text}") for text in (
        "    ggml_sycl_arq_piece_begin(*sycl_ctx);", "        const int arq_skip = ggml_sycl_arq_fuse(*sycl_ctx,",
        "    ggml_sycl_arq_piece_end(*sycl_ctx);"))
    assert begin < fuse < end
    fused = patch.split("diff --git a/src/ggml-sycl/arq-fused.cpp ")[1].split("\ndiff --git ")[0]
    # an entry is taken, read and given back only through arq-inputs.hpp
    assert ".arq_inputs[" not in fused and "->left" not in fused and "->t " not in fused

    # sd.cpp announces the graph around the scheduler, by the names the backend answers to
    engine = workflow_dgl.PATCH21.read_text(encoding="utf-8").split("diff --git a/src/core/execution_engine.cpp ")[1]
    engine = engine.split("\ndiff --git ")[0]
    for name in ("ggml_backend_sycl_graph_begin", "ggml_backend_sycl_graph_end"):
        assert f'(reg, "{name}")' in engine and f'strcmp(name, "{name}") == 0' in backend
    begin, run, end = (engine.index(text) for text in (
        "+        WholeGraph whole(scheduler);", "ggml_backend_sched_graph_compute_async(scheduler, graph)",
        "+        whole.end(status == GGML_STATUS_SUCCESS);"))
    assert begin < run < end


def test_new_predictor_arguments_go_last():
    """DGL takes arguments by position too: those of the frame window stay behind all that were there before."""
    lines = workflow_dgl.PATCH21.read_text(encoding="utf-8").splitlines()
    at = next(i for i, line in enumerate(lines) if line.startswith("+") and 'integer("frame_window"' in line)
    assert 'optional("transform_args", Kind::Dict)' in "".join(lines[at - 3:at])
    assert "make_predictor" in lines[at + 1]


@pytest.mark.parametrize("header", ["arq_cache.hpp", "arq_weights.hpp", "arq_pack.hpp", "arq_replaced.hpp"])
def test_both_runtimes_have_the_same_header(header):
    one, other = (workflow_dgl.header_from_patch(patch, f"src/core/{header}")
                  for patch in (workflow_dgl.PATCH, workflow_dgl.PATCH21))
    assert one == other


def test_both_runtimes_read_the_blocks_the_same_way():
    for path in (UNPACK, "src/ggml-sycl/packed.hpp"):
        one, other = (workflow_dgl.header_from_patch(patch, path) for patch in GGML.values())
        assert one == other
