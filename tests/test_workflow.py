"""Tests of the C++ that builds DGL from workflows (arq_workflow.hpp in patches/0001).

The C++ is taken out of the patch and built with clang++ (tools/workflow_dgl.py). Skipped without clang++.
The models are fake header-only files, laid out like StabilityMatrix's Models. No GPU or sd.cpp needed.
"""

from __future__ import annotations

import copy
import json
import shutil
import struct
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
    "official_qwen_rapid_aio_edit.json": ("edit", ["image=7", "image2=8"]),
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
    # the Qwen-Image 2.1 ones are in test_workflow21.py and the Wan 2.2 ones in test_wan_workflow.py (the other runtime)
    others = ("qwen_image_21_", "_wan22_")
    assert sorted(p.name for p in WF.glob("*.json") if not any(o in p.name for o in others)) == sorted(EXPECTED)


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


def _f32(values) -> list[float]:
    return [struct.unpack("<f", struct.pack("<f", x))[0] for x in values]


@pytest.mark.parametrize("scheduler", ["beta", "simple"])
@pytest.mark.parametrize("shift", ["default", "3.0", "3.1"])
def test_sigmas_match_comfyui(exe, models, scheduler, shift):
    """Against values made by ComfyUI's own functions. A step off by one level would differ by 1e-5 or more."""
    known = json.loads((ROOT / "tests" / "comfyui_sigmas.json").read_text(encoding="utf-8"))["sigmas"]
    cases = {int(k.split("/")[2]): v for k, v in known.items() if k.startswith(f"{shift}/{scheduler}/")}
    assert {1, 4, 8, 50} <= set(cases)
    for steps, want in cases.items():
        wf = load("official_qwen_rapid_aio_edit.json")
        wf["2"]["inputs"].update(steps=steps, scheduler=scheduler)
        if shift != "default":
            wf["10"] = {"class_type": "ModelSamplingAuraFlow", "inputs": {"shift": float(shift), "model": ["1", 0]}}
            wf["2"]["inputs"]["model"] = ["10", 0]
        res = build(exe, models, wf)
        assert res["ok"], res.get("error")
        assert _f32(res["values"]["sigmas"]) == pytest.approx(want, rel=5e-7, abs=0), steps


def test_beta_drops_repeated_levels_like_comfyui():
    known = json.loads((ROOT / "tests" / "comfyui_sigmas.json").read_text(encoding="utf-8"))["sigmas"]
    assert len(known["3.0/beta/200"]) == 200  # 201 without the repeated level
    assert len(known["default/beta/200"]) == 201


def test_beta_with_denoise_keeps_the_last_sigmas(exe, models):
    wf = load("arq_qwen_image_2512_i2i.json")
    wf["10"]["inputs"].update(scheduler="beta", steps=4, denoise=0.5)
    wf["6"]["inputs"]["shift"] = 3.0
    res = build(exe, models, wf)
    known = json.loads((ROOT / "tests" / "comfyui_sigmas.json").read_text(encoding="utf-8"))["sigmas"]
    assert _f32(res["values"]["sigmas"]) == pytest.approx(known["3.0/beta/8"][-5:], rel=5e-7, abs=0)


def test_rapid_aio_v23_shape(exe, models):
    """The official workflow of the Qwen-Rapid-AIO with the settings of v23: euler_ancestral / beta, 4 steps, cfg 1.
    It has no model sampling node, so ComfyUI's default shift is used."""
    res = build(exe, models, load("official_qwen_rapid_aio_edit.json"))
    v, src = res["values"], res["source"]
    assert (v["sampler"], v["scheduler"], v["steps"], v["cfg"]) == ("KSampler euler_ancestral", "beta", 4, 1.0)
    assert (v["model_sampling"], v["shift"]) == ("ModelSamplingFlux", 1.15)
    assert v["eta"] == 1.0 and v["cfg_norm"] == 0.0 and v["size"] == [768, 768]
    assert 'method = "euler_a", eta = 1.0' in src and 'extra_args = ""' in src
    assert v["sigmas"][:2] == pytest.approx([1.0, 0.9367757], rel=1e-6)
    # the weights carry the mark of 2511, so the references are at timestep 0 without a node, as in ComfyUI
    assert v["ref_timestep_zero"] is True
    assert "force_ref_timestep_zero = true" in src


def test_reference_method_comes_from_the_node_or_the_weights(exe, models):
    wf = load("official_qwen_rapid_aio_edit.json")
    wf["1"]["inputs"]["ckpt_name"] = "Qwen-Rapid-AIO-example.safetensors"  # not made from 2511
    assert build(exe, models, wf)["values"]["ref_timestep_zero"] is False
    for method, want in [("index", False), ("index_timestep_zero", True)]:
        for ckpt in ("Qwen-Rapid-AIO-example.safetensors", "Qwen-Rapid-AIO-example-v23.safetensors"):
            wf["1"]["inputs"]["ckpt_name"] = ckpt
            wf["10"] = {"class_type": "FluxKontextMultiReferenceLatentMethod",
                        "inputs": {"reference_latents_method": method, "conditioning": ["3", 0]}}
            wf["2"]["inputs"]["positive"] = ["10", 0]
            assert build(exe, models, wf)["values"]["ref_timestep_zero"] is want


def test_clownshark_takes_only_simple(exe, models):
    wf = load("custom_qwen_image_i2i.json")
    wf["138:124"]["inputs"].update(scheduler="beta", seed=1)
    res = build(exe, models, wf)
    assert rejected_nodes(res) == [("138:124", "ClownsharKSampler_Beta")]
    assert "beta" in res["error"]


@pytest.mark.parametrize("field,value", [("sampler_name", "dpmpp_2m"), ("sampler_name", "sa_solver"),
                                         ("scheduler", "karras"), ("scheduler", "sgm_uniform")])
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
    {"fast": "true"},
    {"fast": 1},
    {"auto_8bit": "true"},
    {"auto_8bit": 1},
    {"precision": "3bit"},
    {"precision": 8},
    {"precision": "4bit", "auto_8bit": True},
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


@pytest.mark.parametrize("steps", [1, 5, 6, 8, 15, 16, 20])
def test_fast_matches_the_client(exe, models, steps):
    wf = load("custom_qwen_image_i2i.json")
    p = qwen_edit.EditParams(
        prompt="", negative=wf["138:130"]["inputs"]["prompt"], steps=steps, cfg=1.0, seed=1, megapixels=1.0,
        shift=3.0, eta=0.5, sampler="res4lyf_euler", cfg_norm=1.0, fast=True,
        model=f"{models}/StableDiffusion/Qwen-Rapid-AIO-example.safetensors")
    res = build(exe, models, wf, values={"seed": 1, "steps": steps}, options={"fast": True})
    assert res["values"]["fast"] is True
    assert workflow_dgl.compare(res["source"], qwen_edit.render_script(p)) == []
    # off, or left out: the script from before
    p.fast = False
    for options in (None, {"fast": False}):
        res = build(exe, models, wf, values={"seed": 1, "steps": steps}, options=options)
        assert res["values"]["fast"] is False
        assert workflow_dgl.compare(res["source"], qwen_edit.render_script(p)) == []


@pytest.mark.parametrize("eta, steps, guided", [
    (0.0, 5, None), (0.0, 8, 5), (0.0, 20, 11), (0.5, 8, None), (0.5, 20, None)])
def test_fast_drops_the_negative_prompt_at_the_end(exe, models, eta, steps, guided):
    """With a CFG above 1 the steps from 55% on are computed at CFG 1, as in the client; not where noise is added."""
    script = qwen_edit.render_script(qwen_edit.EditParams(
        steps=steps, cfg=4.0, eta=eta, sampler="euler" if eta == 0 else "res4lyf_euler", fast=True))
    row = ", ".join(["4.0"] * (guided or 0) + ["1.0"] * (steps - (guided or 0)))
    assert (f", schedule = [{row}])" in script) is (guided is not None) and check_dgl.check(script) == []
    name = "arq_qwen_image_edit_2511_inpaint.json" if eta == 0 else "custom_qwen_image_i2i.json"
    values = {"steps": steps, "cfg": 4.0, "seed": 1}
    on, off = (build(exe, models, load(name), values=values, options={"fast": f})["source"] for f in (True, False))
    assert (f", schedule = [{row}])" in on) is (guided is not None) and "schedule" not in off
    for cfg in (1.0, 0.8):  # a CFG below 1 is not raised to 1
        low = build(exe, models, load(name), values={**values, "cfg": cfg}, options={"fast": True})["source"]
        assert "schedule" not in low and f"cfg_scale = {cfg}" in low
        p = qwen_edit.EditParams(steps=steps, cfg=cfg, eta=0, sampler="euler", fast=True)
        assert "schedule" not in qwen_edit.render_script(p)


def test_fast_with_the_ancestral_sampler(exe, models):
    """The settings of the Qwen-Rapid-AIO v23 (euler_ancestral): none of 4 steps is skipped."""
    wf = load("official_qwen_rapid_aio_edit.json")
    assert "cache(" not in build(exe, models, wf, options={"fast": True})["source"]
    src = build(exe, models, wf, values={"steps": 8}, options={"fast": True})["source"]
    assert qwen_edit.fast_cache(8, 1.0).strip(", \n") in src and check_dgl.check(src) == []


def test_fast_keeps_the_mask_of_an_inpaint(exe, models):
    res = build(exe, models, load("arq_qwen_image_edit_2511_inpaint.json"), values={"steps": 8}, options={"fast": True})
    call = " ".join(res["source"].split())
    assert "denoise_mask = denoise_mask, cache = cache(" in call and check_dgl.check(res["source"]) == []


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


@pytest.mark.parametrize("precision", ["auto", "8bit", "5bit", "4bit"])
@pytest.mark.parametrize("name", [
    "custom_qwen_image_i2i.json", "arq_qwen_image_2512_i2i.json", "arq_qwen_image_edit_2511_inpaint.json",
])
@pytest.mark.parametrize("extra", [{}, {"fast": True}, {"multi_gpu": "cfg", "device2": "SYCL1"}],
                         ids=["plain", "fast", "two_gpus"])
def test_precision_marks_every_load_of_the_model(exe, models, name, extra, precision):
    """The jobs and --arq-preload, and nothing else in the script."""
    values = {"seed": 1, **({"cfg": 4.0} if "multi_gpu" in extra else {})}
    on = build(exe, models, load(name), values=values, options={**extra, "precision": precision})
    off = build(exe, models, load(name), values=values, options={**extra, "precision": "16bit"})
    assert (on["values"]["precision"], off["values"]["precision"]) == (precision, "16bit")
    assert (on["values"]["auto_8bit"], off["values"]["auto_8bit"]) == (precision == "auto", False)
    assert off["source"] == build(exe, models, load(name), values=values, options=extra or None)["source"]
    mark = qwen_edit.weight_type("", precision)
    for part in ("source", "preload"):
        assert on[part].count(mark) == on[part].count("load_dit(") > 0
        assert on[part].replace(mark, "") == off[part] and "wtype" not in off[part]
    assert check_dgl.check(on["source"]) == []


def test_auto_8bit_is_the_old_name_of_auto(exe, models):
    wf = load("custom_qwen_image_i2i.json")
    source = lambda **options: build(exe, models, wf, values={"seed": 1}, options=options)["source"]  # noqa: E731
    assert source(auto_8bit=True) == source(precision="auto") == source(precision="auto", auto_8bit=True)
    assert source(auto_8bit=False) == source() == source(precision="16bit", auto_8bit=False)
    assert "arq_4bit" in source(precision="4bit", auto_8bit=False)


@pytest.mark.parametrize("precision", qwen_edit.PRECISIONS)
def test_precision_matches_the_client(exe, models, precision):
    wf = load("custom_qwen_image_i2i.json")
    p = qwen_edit.EditParams(
        prompt="", negative=wf["138:130"]["inputs"]["prompt"], steps=8, cfg=1.0, seed=1, megapixels=1.0,
        shift=3.0, eta=0.5, sampler="res4lyf_euler", cfg_norm=1.0, precision=precision,
        model=f"{models}/StableDiffusion/Qwen-Rapid-AIO-example.safetensors")
    res = build(exe, models, wf, values={"seed": 1, "steps": 8}, options={"precision": precision})
    assert workflow_dgl.compare(res["source"], qwen_edit.render_script(p)) == []
