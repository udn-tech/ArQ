"""Tests of the C++ that builds DGL from workflows (arq_workflow.hpp in patches/0001).

The C++ is taken out of the patch and built with clang++ (tools/workflow_dgl.py). Skipped without clang++.
The models are fake header-only files, laid out like StabilityMatrix's Models. No GPU or sd.cpp needed.
"""

from __future__ import annotations

import copy
import json
import shutil
import sys
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))
sys.path.insert(0, str(ROOT / "tools"))

import check_dgl  # noqa: E402
import qwen_t2i  # noqa: E402
import workflow_dgl  # noqa: E402

import qwen_edit  # noqa: E402

WF = ROOT / "tests" / "workflows"

pytestmark = pytest.mark.skipif(not (shutil.which("clang++") or shutil.which("c++")), reason="no clang++")


@pytest.fixture(scope="module")
def exe():
    return workflow_dgl.compile_cli()


@pytest.fixture(scope="module")
def models(tmp_path_factory):
    return str(workflow_dgl.write_fake_models(tmp_path_factory.mktemp("models")))


def load(name: str) -> dict:
    path = WF / name if (WF / name).exists() else ROOT / "bench" / name
    return json.loads(path.read_text(encoding="utf-8"))


def build(exe, models, wf, values=None, options=None):
    return workflow_dgl.build(wf, [models], options, values, exe)


def rejected_nodes(res) -> list[tuple[str, str]]:
    assert not res["ok"], res.get("kind")
    return [(p["node"], p["class_type"]) for p in res["problems"]]


# Every file in tests/workflows: (kind, image inputs) or ("rejected", [(node, class), ...])
EXPECTED = {
    "official_qwen_image_t2i.json": ("t2i", []),
    "official_qwen_image_2512_t2i.json": ("t2i", []),
    "official_qwen_image_edit.json": ("edit", ["image=78"]),
    "official_qwen_image_edit_2509.json": ("edit", ["image=78"]),
    "official_qwen_image_edit_2511.json": ("edit", ["image=41", "image2=83"]),
    "custom_qwen_image_inpaint.json": ("inpaint", ["image=78", "mask=79"]),
    "arq_qwen_image_edit_2511_inpaint.json": ("inpaint", ["image=1", "mask=2"]),
    "arq_qwen_image_2512_i2i.json": ("i2i", ["image=1"]),
    "arq_qwen_image_edit_aio_3refs.json": ("edit", ["image=1", "image2=2", "image3=3"]),
    "reject_custom_node_gguf.json": ("rejected", [("138:137", "UnetLoaderGGUF")]),
    "reject_official_qwen_image_2512_controlnet.json": (
        "rejected", [("86:129", "ControlNetApplyAdvanced"), ("122", "Canny"), ("123", "ResizeImageMaskNode"),
                     ("86:130", "ControlNetLoader"), ("125", "GetImageSize")]),
    # the seed in the workflow is negative (-12434500119097), so it is refused only when no seed is given
    "custom_qwen_image_i2i.json": ("rejected", [("138:124", "ClownsharKSampler_Beta")]),
}


def test_every_workflow_file_is_listed():
    # the Qwen-Image 2.1 ones are in test_workflow21.py (the reader of the other runtime)
    assert sorted(p.name for p in WF.glob("*.json") if "qwen_image_21_" not in p.name) == sorted(EXPECTED)


@pytest.mark.parametrize("name", sorted(EXPECTED))
def test_workflow_builds_or_is_rejected_by_name(exe, models, name):
    kind, detail = EXPECTED[name]
    res = build(exe, models, load(name))
    if kind == "rejected":
        assert rejected_nodes(res) == detail
        for node, cls in detail:
            assert f"node {node} {cls}" in res["error"]
        return
    assert res["ok"], res.get("error")
    assert res["kind"] == kind
    assert [f'{i["name"]}={i["node"]}' for i in res["images"]] == detail
    assert check_dgl.check(res["source"]) == []
    names = [i["name"] for i in res["images"]]
    assert f"fn main({', '.join(names + ['prompt', 'negative'])})" in res["source"]


def test_custom_i2i_matches_render_script(exe, models):
    wf = load("custom_qwen_image_i2i.json")
    res = build(exe, models, wf, values={"seed": 42, "prompt": "Put a red knitted wool hat on the cat."})
    assert res["ok"], res.get("error")
    assert res["kind"] == "edit"
    assert any("z_image_style_lora" in w for w in res["warnings"])  # a Z-Image LoRA is skipped
    py = qwen_edit.render_script(qwen_edit.EditParams(
        prompt="", negative=wf["138:130"]["inputs"]["prompt"], steps=8, cfg=1.0, seed=42, megapixels=1.0,
        shift=3.0, eta=0.5, sampler="res4lyf_euler", cfg_norm=1.0,
        model=f"{models}/StableDiffusion/Qwen-Rapid-AIO-example.safetensors"))
    assert workflow_dgl.compare(res["source"], py) == []
    assert res["strings"]["prompt"] == "Put a red knitted wool hat on the cat."


def test_bench_t2i_matches_render_t2i_script(exe, models):
    res = build(exe, models, load("Qwen-Image-2512-t2i.json"), values={"seed": 7})
    assert res["ok"], res.get("error")
    assert res["kind"] == "t2i"
    py = qwen_t2i.render_t2i_script(qwen_t2i.T2IParams(
        prompt="", negative=qwen_edit.NEGATIVE_DEFAULT, steps=50, cfg=4.0, seed=7, width=1328, height=1328,
        shift=3.0, eta=0.5, cfg_norm=1.0, model=f"{models}/DiffusionModels/qwen_image_2512_fp8_e4m3fn.safetensors",
        text_encoder=f"{models}/TextEncoders/qwen_2.5_vl_7b_fp8_scaled.safetensors",
        vae=f"{models}/VAE/qwen_image_vae.safetensors"))
    assert workflow_dgl.compare(res["source"], py) == []


@pytest.mark.parametrize("steps", [1, 4, 8, 20, 33, 50])
@pytest.mark.parametrize("shift", [1.0, 3.0, 3.1000000000000005])
def test_sigmas_match_python_exactly(exe, models, steps, shift):
    wf = load("official_qwen_image_2512_t2i.json")
    wf["238:222"]["inputs"]["shift"] = shift
    res = build(exe, models, wf, values={"steps": steps})
    assert res["values"]["sigmas"] == qwen_edit.simple_sigmas(steps, shift)
    want = ", ".join(qwen_edit._num(x) for x in qwen_edit.simple_sigmas(steps, shift))
    assert f"sigmas = tensor::vector([{want}])" in res["source"]


@pytest.mark.parametrize("denoise", [0.6, 0.3, 0.85])
def test_i2i_denoise_keeps_the_last_sigmas(exe, models, denoise):
    res = build(exe, models, load("arq_qwen_image_2512_i2i.json"), values={"denoise": denoise})
    assert res["ok"], res.get("error")
    steps = 20
    want = qwen_edit.simple_sigmas(int(steps / denoise), 3.1)[-(steps + 1):]
    assert res["values"]["sigmas"] == want
    assert res["values"]["denoise"] == denoise
    src = res["source"]
    assert "base = vae_to_dit_latents(vae, vae_encode(" in src
    assert "add_noise(guided, base," in src
    assert "denoise_mask" not in src


def test_inpaint_uses_base_and_mask(exe, models):
    res = build(exe, models, load("arq_qwen_image_edit_2511_inpaint.json"))
    src = res["source"]
    assert res["values"]["ref_timestep_zero"] is True
    assert "mask_plane = mask_source[:, :, 0:1]" in src  # ImageToMask red
    assert "base = base, denoise_mask = denoise_mask" in src
    wf = load("arq_qwen_image_edit_2511_inpaint.json")
    wf["3"]["inputs"]["channel"] = "blue"
    assert "mask_source[:, :, 2:3]" in build(exe, models, wf)["source"]
    wf["3"]["inputs"]["channel"] = "alpha"
    assert rejected_nodes(build(exe, models, wf)) == [("3", "ImageToMask")]


def test_three_references(exe, models):
    res = build(exe, models, load("arq_qwen_image_edit_aio_3refs.json"))
    assert res["values"]["references"] == 3
    src = res["source"]
    assert "ref_latents = [ref_latent_1, ref_latent_2, ref_latent_3]" in src or src.count("ref_latent") >= 6
    assert "kontext_scale(" in src  # FluxKontextImageScale
    assert res["values"]["steps"] == 8  # from PrimitiveInt


def test_fourth_reference_is_rejected(exe, models):
    wf = load("arq_qwen_image_edit_aio_3refs.json")
    wf["8"]["inputs"]["image4"] = ["3", 0]
    assert rejected_nodes(build(exe, models, wf)) == [("8", "TextEncodeQwenImageEditPlus")]


@pytest.mark.parametrize("field,value", [("sampler_name", "dpmpp_2m"), ("scheduler", "karras")])
def test_unknown_sampler_or_scheduler_is_rejected(exe, models, field, value):
    wf = load("arq_qwen_image_2512_i2i.json")
    wf["10"]["inputs"][field] = value
    res = build(exe, models, wf)
    assert rejected_nodes(res) == [("10", "KSampler")]
    assert value in res["error"]


def test_unknown_node_is_rejected_before_anything(exe, models):
    wf = load("arq_qwen_image_2512_i2i.json")
    wf["6"]["class_type"] = "ModelSamplingFlux"
    wf["6"]["_meta"] = {"title": "my shift"}
    res = build(exe, models, wf)
    assert rejected_nodes(res) == [("6", "ModelSamplingFlux")]
    assert '"my shift"' in res["error"]


def test_nodes_outside_the_save_path_are_ignored(exe, models):
    wf = load("arq_qwen_image_2512_i2i.json")
    wf["99"] = {"class_type": "SomeCustomPreview", "inputs": {"images": ["11", 0]}}
    assert build(exe, models, wf)["ok"]


@pytest.mark.parametrize("node,field,value,reason", [
    ("3", "unet_name", "nope.safetensors", "not found"),
    ("3", "unet_name", "qwen_image_2.1_bf16.safetensors", "2.1"),
    ("3", "unet_name", "z_image_turbo_bf16.safetensors", "Qwen-Image"),
    ("3", "unet_name", "../qwen_image_2512_fp8_e4m3fn.safetensors", ""),
    ("3", "unet_name", "qwen_image_2512.gguf", ""),
    ("3", "weight_dtype", "fp8_e4m3fn", "weight_dtype"),
    ("5", "vae_name", "ae.safetensors", ""),
    ("5", "vae_name", "qwen_image_2.1_vae_bf16.safetensors", ""),
    ("4", "clip_name", "qwen_3_4b.safetensors", ""),
])
def test_bad_models_are_rejected_by_name(exe, models, node, field, value, reason):
    wf = load("arq_qwen_image_2512_i2i.json")
    wf[node]["inputs"][field] = value
    res = build(exe, models, wf)
    assert [n for n, _ in rejected_nodes(res)] == [node]
    assert reason in res["error"]


@pytest.mark.parametrize("options", [
    {"vae_tile": -1},
    {"vae_tile": 5000},
    {"multi_gpu": "cfg"},  # no device2
    {"multi_gpu": "layer"},
    {"multi_gpu": "both", "device2": "SYCL1"},
    {"attention": "sdpa"},
    {"unknown": 1},
])
def test_bad_options_are_rejected(exe, models, options):
    res = build(exe, models, load("arq_qwen_image_2512_i2i.json"), options=options)
    assert not res["ok"]


def test_options_reach_the_dgl(exe, models):
    wf = load("custom_qwen_image_i2i.json")
    res = build(exe, models, wf, values={"seed": 1},
                options={"vae_tile": 0, "multi_gpu": "cfg", "device2": "SYCL1", "ref_megapixels": 0.5})
    py = qwen_edit.render_script(qwen_edit.EditParams(
        prompt="", negative=wf["138:130"]["inputs"]["prompt"], steps=8, cfg=1.0, seed=1, megapixels=1.0,
        shift=3.0, eta=0.5, sampler="res4lyf_euler", cfg_norm=1.0, vae_tile=0, multi_gpu="cfg", device2="SYCL1",
        ref_megapixels=0.5, model=f"{models}/StableDiffusion/Qwen-Rapid-AIO-example.safetensors"))
    assert workflow_dgl.compare(res["source"], py) == []


@pytest.mark.parametrize("values", [{"seed": -1}, {"steps": 0}, {"cfg": "x"}, {"denoise": 1.5}, {"width": 512}])
def test_bad_values_are_rejected(exe, models, values):
    assert not build(exe, models, load("arq_qwen_image_2512_i2i.json"), values=values)["ok"]


def test_compare_sees_float32_and_kind():
    assert workflow_dgl.compare("x = 0.1  # a\n", "x = 0.10000000000000001\n") == []
    assert workflow_dgl.compare("x = 1\n", "x = 1.0\n")
    assert workflow_dgl.compare('s = "a # b"\n', 's = "a # c"\n')


def test_workflow_request_body():
    wf = load("arq_qwen_image_2512_i2i.json")
    body = qwen_edit.workflow_request(wf, {"image": b"\x89PNG"}, {"seed": 3}, {"vae_tile": 0}, dry_run=True)
    assert body == {"workflow": wf, "images": {"image": "iVBORw=="}, "values": {"seed": 3},
                    "options": {"vae_tile": 0}, "dry_run": True}
    assert qwen_edit.workflow_request(copy.deepcopy(wf)) == {"workflow": wf, "images": {}}
