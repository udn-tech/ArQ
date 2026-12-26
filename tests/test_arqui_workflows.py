"""Builds the workflows ArQ UI sends to sd-server (tests/arqui/*.json) with the reader sd-server uses
(arq_workflow.hpp).

The workflows come from the C# of ArQ UI (ui/ArQ.UI.Core/WorkflowBuilder.cs). The C# tests
(WorkflowBuilderTests.GoldenWorkflows in ui/ArQ.UI.Tests) check that they still match these files.
Here we check that sd-server accepts them and that the DGL has the expected kind, size, LoRAs and sigmas.
The C++ is taken out of the patch and built with clang++ (tools/workflow_dgl.py). Skipped without clang++.
"""

from __future__ import annotations

import json
import re
import shutil
import sys
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "tools"))

import check_dgl  # noqa: E402
import workflow_dgl  # noqa: E402

ARQUI = ROOT / "tests" / "arqui"

pytestmark = pytest.mark.skipif(not (shutil.which("clang++") or shutil.which("c++")), reason="no clang++")

# file -> (kind, size (edits: W x H from the long side in the window, only the area counts), LoRA names and weights,
#          steps, cfg, image inputs)
EXPECTED = {
    "t2i_2512.json": ("t2i", [1024, 1024], [], 20, 4.0, []),
    "t2i_2512_lightning_lora.json": (
        "t2i", [1344, 768],
        [("Qwen-Image-2512-Lightning-4steps-V1.0-fp32.safetensors", 1.0), ("qwen_style_lora.safetensors", 0.7)],
        4, 1.0, []),
    "edit_aio_lora.json": ("edit", [1024, 768], [("qwen_style_lora.safetensors", 0.7)], 8, 1.0, ["image"]),
    "edit_aio_v23.json": ("edit", [1024, 768], [("qwen_style_lora.safetensors", 0.7)], 4, 1.0, ["image"]),
    "edit_2511.json": ("edit", [768, 1024], [], 40, 4.0, ["image"]),
    # with a negative prompt: the CFG goes up from 1 where it was 1
    "edit_aio_negative.json": ("edit", [1024, 768], [], 8, 2.0, ["image"]),
    "edit_aio_v23_negative.json": ("edit", [1024, 768], [], 4, 2.0, ["image"]),
    "edit_2511_lightning_negative.json": (
        "edit", [768, 1024], [("Qwen-Image-Edit-2511-Lightning-4steps-V1.0-bf16.safetensors", 1.0)], 4, 2.0, ["image"]),
    "t2i_2512_negative.json": ("t2i", [1024, 1024], [], 20, 4.0, []),
    # what sd-server --arq-preload gets (WorkflowBuilder.PreloadBody); only the model names are used
    "preload_edit_aio.json": ("edit", [1024, 1024], [], 8, 1.0, ["image"]),
    "preload_edit_aio_v23.json": ("edit", [1024, 1024], [], 8, 1.0, ["image"]),
    "preload_t2i_2512.json": ("t2i", [1024, 1024], [], 8, 4.0, []),
}

# Sent to the 2.1 runtime (the reader in patches/qwen21). Same form
EXPECTED_21 = {
    "edit_21.json": ("edit", [1024, 768], [], 25, 1.0, ["image"]),
    "edit_21_turbo_lora.json": ("edit", [1024, 1024], [("qwen21-style.safetensors", 0.8)], 8, 1.0, ["image"]),
    "edit_21_merged.json": ("edit", [768, 1024], [], 25, 1.0, ["image"]),
    "t2i_21_gguf.json": ("t2i", [1152, 864], [], 25, 1.0, []),
    "edit_21_negative.json": ("edit", [1024, 768], [], 25, 4.0, ["image"]),
    "t2i_21_turbo_negative.json": ("t2i", [1024, 1024], [], 8, 2.0, []),
    "preload_21.json": ("edit", [1024, 1024], [], 8, 1.0, ["image"]),
}
TURBO_21 = [1.0, 0.978453, 0.95418, 0.926626, 0.89508, 0.845148, 0.704534, 0.414568, 0.0]


@pytest.fixture(scope="module")
def exe():
    return workflow_dgl.compile_cli()


@pytest.fixture(scope="module")
def exe21():
    return workflow_dgl.compile_cli(runtime="21")


@pytest.fixture(scope="module")
def models(tmp_path_factory):
    return str(workflow_dgl.write_fake_models(tmp_path_factory.mktemp("models")))


def test_every_file_is_listed():
    # the videos (video_*.json) are in test_wan_workflow.py
    found = [p.name for p in ARQUI.glob("*.json") if not p.name.startswith("video_")]
    assert sorted(found) == sorted([*EXPECTED, *EXPECTED_21])


@pytest.mark.parametrize("name", sorted(EXPECTED))
def test_sd_server_builds_it(exe, models, name):
    kind, size, loras, steps, cfg, inputs = EXPECTED[name]
    wf = json.loads((ARQUI / name).read_text(encoding="utf-8"))
    res = workflow_dgl.build(wf, [models], exe=exe)
    assert res["ok"], res
    v = res["values"]
    assert res["kind"] == kind
    assert v["steps"] == steps
    assert v["cfg"] == cfg
    assert [(lo["name"], lo["weight"]) for lo in v["loras"]] == loras
    assert [im["name"] for im in res["images"]] == inputs
    assert res["warnings"] == []
    if kind == "t2i":
        # the size of EmptySD3LatentImage as it is
        assert f"out_w = {size[0]}" in res["source"] and f"out_h = {size[1]}" in res["source"]
        assert v["size"] == size
    else:
        # edits scale the source with ImageScaleToTotalPixels -> VAEEncode to the area from the long side in the window
        # (W * H / 1024²); the content is not used (denoise 1), only the size
        assert f"megapixels = {size[0] * size[1] / 1048576!r}" in res["source"]
        assert "scaled = area_size(width, height, megapixels * 1048576.0, 1)" in res["source"]
        assert "out_w = math::floor(scaled[0] / 8.0) * 8" in res["source"]
    assert v["sigmas"][0] == 1.0 and v["sigmas"][-1] == 0.0 and len(v["sigmas"]) == steps + 1
    assert check_dgl.check(res["source"]) == []


@pytest.mark.parametrize("name", [n for n, e in sorted(EXPECTED.items()) if e[0] == "edit"])
def test_edit_reference_has_the_output_area(exe, models, name):
    # The reference of TextEncodeQwenImageEditPlus is about 1 MP (1024²) by default. The output area comes from the long
    # side in the window, so away from 1 MP the two sizes differ and the output is zoomed and cropped. ArQ UI sets
    # options.ref_megapixels to the area of ImageScaleToTotalPixels (WorkflowBuilder.RefMegapixels) so that they match
    size = EXPECTED[name][1]
    area = size[0] * size[1]
    wf = json.loads((ARQUI / name).read_text(encoding="utf-8"))
    one_mp = workflow_dgl.build(wf, [models], exe=exe)
    assert "ref_size = area_size(width, height, 1048576.0, 8)" in one_mp["source"]
    res = workflow_dgl.build(wf, [models], {"ref_megapixels": area / 1048576}, exe=exe)
    assert res["ok"], res
    assert f"ref_size = area_size(width, height, {area}.0, 8)" in res["source"]
    assert f"megapixels = {area / 1048576!r}" in res["source"]
    assert check_dgl.check(res["source"]) == []


def test_aio_edit_uses_the_custom_sampler(exe, models):
    res = workflow_dgl.build(json.loads((ARQUI / "edit_aio_lora.json").read_text(encoding="utf-8")), [models], exe=exe)
    v = res["values"]
    assert v["sampler"] == "ClownsharKSampler_Beta linear/euler"
    assert v["eta"] == 0.5 and v["shift"] == 3.0 and v["cfg_norm"] == 1.0
    assert v["model"].endswith("StableDiffusion/Qwen-Rapid-AIO-example.safetensors")
    assert v["references"] == 1


def test_new_aio_edit_uses_the_official_settings(exe, models):
    """The Qwen-Rapid-AIO after v11: the settings of tests/workflows/official_qwen_rapid_aio_edit.json."""
    res = workflow_dgl.build(json.loads((ARQUI / "edit_aio_v23.json").read_text(encoding="utf-8")), [models], exe=exe)
    v = res["values"]
    assert (v["sampler"], v["scheduler"], v["eta"]) == ("KSampler euler_ancestral", "beta", 1.0)
    assert (v["model_sampling"], v["shift"], v["cfg_norm"]) == ("ModelSamplingFlux", 1.15, 0.0)
    assert v["ref_timestep_zero"] is True  # from the weights
    path = ROOT / "tests" / "workflows" / "official_qwen_rapid_aio_edit.json"
    official = json.loads(path.read_text(encoding="utf-8"))
    assert v["sigmas"] == workflow_dgl.build(official, [models], exe=exe)["values"]["sigmas"]


def test_2511_uses_timestep_zero(exe, models):
    res = workflow_dgl.build(json.loads((ARQUI / "edit_2511.json").read_text(encoding="utf-8")), [models], exe=exe)
    assert res["values"]["ref_timestep_zero"] is True
    assert res["values"]["shift"] == pytest.approx(3.1)


def _load_calls(source: str) -> dict[str, list[str]]:
    """The load_dit, load_text_encoder and load_vae calls of a DGL script, as arguments with blanks squeezed."""
    flat = " ".join(source.split())
    calls: dict[str, list[str]] = {}
    for fn, args in re.findall(r"\b(load_dit|load_text_encoder|load_vae)\(([^()]*)\)", flat):
        calls.setdefault(fn, []).append(", ".join(a.strip() for a in args.split(",")))
    return calls


def _vars(source: str) -> dict[str, str]:
    return dict(re.findall(r"^\s*(model_path|text_path|vae_path) = (\".*\")$", source, re.M))


@pytest.mark.parametrize("name", sorted(EXPECTED))
def test_preload_dgl_loads_what_the_job_loads(exe, models, name):
    """The --arq-preload DGL loads with the job's arguments (then the job uses the weights already loaded)."""
    wf = json.loads((ARQUI / name).read_text(encoding="utf-8"))
    res = workflow_dgl.build(wf, [models], exe=exe)
    assert res["ok"], res
    job, preload = res["source"], res["preload"]
    assert _vars(preload) == _vars(job)
    job_calls, pre_calls = _load_calls(job), _load_calls(preload)
    assert set(pre_calls) == {"load_dit", "load_text_encoder", "load_vae"}
    for fn, calls in pre_calls.items():
        assert len(calls) == 1
        assert set(calls) == set(job_calls[fn]), fn
    # the diffusion model comes first (used every step); no LoRA (merged inside the job)
    assert "return arq::preload(model = model, vae = vae, text = text)" in preload
    assert "lora" not in preload
    assert preload.splitlines()[0] == "# version: 0.0.0"


@pytest.mark.parametrize("preload,job", [("preload_edit_aio.json", "edit_aio_lora.json"),
                                         ("preload_edit_aio_v23.json", "edit_aio_v23.json"),
                                         ("preload_t2i_2512.json", "t2i_2512.json")])
def test_arqui_preload_matches_the_tab_job(exe, models, preload, job):
    """The models sd-server loads for ArQ UI's preload.json (no LoRA, no source image) are those of a job
    from the same tab (with a LoRA)."""
    pre = workflow_dgl.build(json.loads((ARQUI / preload).read_text(encoding="utf-8")), [models], exe=exe)
    res = workflow_dgl.build(json.loads((ARQUI / job).read_text(encoding="utf-8")), [models], exe=exe)
    assert pre["ok"] and res["ok"]
    assert _vars(pre["preload"]) == _vars(res["source"])
    for fn, calls in _load_calls(pre["preload"]).items():
        assert set(calls) == set(_load_calls(res["source"])[fn]), fn


@pytest.mark.parametrize("name", sorted(EXPECTED_21))
def test_sd_server_21_builds_it(exe21, models, name):
    kind, size, loras, steps, cfg, inputs = EXPECTED_21[name]
    res = workflow_dgl.build(json.loads((ARQUI / name).read_text(encoding="utf-8")), [models], exe=exe21)
    assert res["ok"], res
    v, src = res["values"], res["source"]
    assert res["kind"] == kind and res["warnings"] == []
    assert v["steps"] == steps and v["cfg"] == cfg
    assert [(lo["name"], lo["weight"]) for lo in v["loras"]] == loras
    assert [im["name"] for im in res["images"]] == inputs
    if kind == "t2i":
        assert f"out_w = {size[0]}" in src and f"out_h = {size[1]}" in src
    else:
        # the reference and the output have one size (the area from the long side in the window, multiples of 32)
        assert f"scale_total_pixels(source, {size[0] * size[1]}.0, 32)" in src
        assert "out_w = tensor::shape(pixels_1)[0]" in src
    if "turbo" in name:
        assert v["sigmas"] == TURBO_21
    assert len(v["sigmas"]) == steps + 1
    assert check_dgl.check(src) == []


@pytest.mark.parametrize("name", sorted(EXPECTED_21))
def test_preload_21_loads_what_the_job_loads(exe21, models, name):
    res = workflow_dgl.build(json.loads((ARQUI / name).read_text(encoding="utf-8")), [models], exe=exe21)
    assert _vars(res["preload"]) == _vars(res["source"])
    job = _load_calls(res["source"])
    for fn, calls in _load_calls(res["preload"]).items():
        assert set(calls) == set(job[fn]), fn


@pytest.mark.parametrize("name", sorted([*EXPECTED, *EXPECTED_21]))
def test_the_negative_prompt_is_used_above_cfg_1(exe, exe21, models, name):
    """What was written in the box is computed (and an edit gives it the source image too); at cfg 1 it is not."""
    is21 = name in EXPECTED_21
    wf = json.loads((ARQUI / name).read_text(encoding="utf-8"))
    res = workflow_dgl.build(wf, [models], exe=exe21 if is21 else exe)
    src, cfg = res["source"], (EXPECTED_21 if is21 else EXPECTED)[name][4]
    used = "guided = cfg(pos, neg, scale = " in src if is21 else "use_negative = true" in src
    assert used == (cfg != 1.0)
    if "negative" in name:
        assert used and res["strings"]["negative"] == "plants, lamp"
        if name.startswith("edit"):
            line = next(ln for ln in src.splitlines() if ln.strip().startswith("neg_cond = "))
            assert "media = [" in line
            assert len(re.findall(r"ref_latents = \[ref_latent1?\]", src)) == 2


@pytest.mark.parametrize("name", ["edit_21.json", "t2i_2512.json"])
def test_each_runtime_refuses_the_other(exe, exe21, models, name):
    """The 25xx runtime refuses 2.1 and the 2.1 runtime refuses 25xx before running anything."""
    wf = json.loads((ARQUI / name).read_text(encoding="utf-8"))
    res = workflow_dgl.build(wf, [models], exe=exe if name == "edit_21.json" else exe21)
    assert not res["ok"]
