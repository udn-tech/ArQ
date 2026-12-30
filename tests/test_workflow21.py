"""Tests of the workflow reader of the Qwen-Image 2.1 runtime (arq_workflow.hpp in patches/qwen21/0001).

Built like the 25xx tests (test_workflow.py), with fake header-only models. No GPU or sd.cpp needed.
"""

from __future__ import annotations

import json
import shutil
import sys
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))
sys.path.insert(0, str(ROOT / "tools"))

import check_dgl  # noqa: E402
import workflow_dgl  # noqa: E402

import qwen_edit  # noqa: E402

WF = ROOT / "tests" / "workflows"

pytestmark = pytest.mark.skipif(not (shutil.which("clang++") or shutil.which("c++")), reason="no clang++")

EXPECTED = {
    "custom_qwen_image_21_edit.json": ("edit", ["image=78"]),
    "custom_qwen_image_21_edit_gguf_lora.json": ("edit", ["image=78"]),
    "custom_qwen_image_21_inpaint.json": ("inpaint", ["image=78", "mask=79"]),
    "custom_qwen_image_21_t2i.json": ("t2i", []),
    "official_qwen_image_21_turbo_edit.json": ("edit", ["image=41", "image2=83"]),
    "arq_qwen_image_21_merged_3refs_cfg.json": ("edit", ["image=1", "image2=2", "image3=3"]),
    "arq_qwen_image_21_i2i.json": ("i2i", ["image=1"]),
}


@pytest.fixture(scope="module")
def exe():
    return workflow_dgl.compile_cli(runtime="21")


@pytest.fixture(scope="module")
def exe25():
    return workflow_dgl.compile_cli()


@pytest.fixture(scope="module")
def models(tmp_path_factory):
    return str(workflow_dgl.write_fake_models(tmp_path_factory.mktemp("models")))


def load(name: str) -> dict:
    return json.loads((WF / name).read_text(encoding="utf-8"))


def build(exe, models, wf, values=None, options=None):
    return workflow_dgl.build(wf, [models], options, values, exe)


def params(models, **kw) -> qwen_edit.Edit21Params:
    base = {"model": f"{models}/DiffusionModels/qwen_image_2.1_bf16.safetensors",
            "text_encoder": f"{models}/TextEncoders/qwen3vl_8b_bf16.safetensors",
            "vae": f"{models}/VAE/qwen_image_2.1_vae_bf16.safetensors"}
    return qwen_edit.Edit21Params(**{**base, **kw})


def test_every_21_workflow_file_is_listed():
    assert sorted(p.name for p in WF.glob("*qwen_image_21_*.json")) == sorted(EXPECTED)


@pytest.mark.parametrize("name", sorted(EXPECTED))
def test_workflow_builds(exe, models, name):
    kind, images = EXPECTED[name]
    res = build(exe, models, load(name))
    assert res["ok"], res.get("error")
    assert res["kind"] == kind
    assert res["warnings"] == []
    assert [f'{i["name"]}={i["node"]}' for i in res["images"]] == images
    assert check_dgl.check(res["source"]) == []
    assert check_dgl.check(res["preload"]) == []
    assert 'family = "qwen_image_2_1"' in res["source"]
    # --arq-preload loads with the same arguments as the job
    for line in res["preload"].splitlines():
        if "backend =" in line:
            assert line.strip().split(" = ", 1)[-1] in res["source"]


@pytest.mark.parametrize("name", sorted(EXPECTED))
def test_the_25xx_runtime_refuses_21(exe25, models, name):
    assert not build(exe25, models, load(name))["ok"]


@pytest.mark.parametrize("name", ["official_qwen_image_2512_t2i.json", "official_qwen_image_edit_2511.json",
                                  "custom_qwen_image_i2i.json"])
def test_the_21_runtime_refuses_25xx(exe, models, name):
    res = build(exe, models, load(name), values={"seed": 1})
    assert not res["ok"]
    assert "25xx" in res["error"] or "2.1" in res["error"]


def test_edit_matches_the_client(exe, models):
    res = build(exe, models, load("custom_qwen_image_21_edit.json"), values={"seed": 7})
    assert workflow_dgl.compare(res["source"], qwen_edit.render_script_21(params(models, seed=7))) == []


def test_t2i_matches_the_client(exe, models):
    res = build(exe, models, load("custom_qwen_image_21_t2i.json"))
    assert workflow_dgl.compare(res["source"], qwen_edit.render_script_21(params(models, images=0))) == []


def test_turbo_with_two_images_matches_the_client(exe, models):
    res = build(exe, models, load("official_qwen_image_21_turbo_edit.json"))
    p = params(models, images=2, seed=424242, sigmas=qwen_edit.parse_sigmas("turbo"),
               model=f"{models}/DiffusionModels/qwen_image_2.1_turbo_bf16.safetensors")
    assert workflow_dgl.compare(res["source"], qwen_edit.render_script_21(p)) == []
    assert res["values"]["steps"] == 8


def test_merged_checkpoint_with_cfg_matches_the_client(exe, models):
    res = build(exe, models, load("arq_qwen_image_21_merged_3refs_cfg.json"))
    path = f"{models}/StableDiffusion/qwen-image-2.1-merged-aio.safetensors"
    p = params(models, images=3, seed=5, steps=30, cfg=4.0, megapixels=768 * 768 / 1048576.0,
               model=path, text_encoder="", vae="")
    assert workflow_dgl.compare(res["source"], qwen_edit.render_script_21(p)) == []


def test_lora_matches_the_client(exe, models):
    res = build(exe, models, load("custom_qwen_image_21_edit_gguf_lora.json"))
    p = params(models, model=f"{models}/DiffusionModels/qwen-image-2.1-custom-Q8_0.gguf",
               loras=[qwen_edit.Lora(f"{models}/Lora/qwen21-style.safetensors", 1.0)])
    assert workflow_dgl.compare(res["source"], qwen_edit.render_script_21(p)) == []


@pytest.mark.parametrize("steps", [1, 4, 8, 20, 25, 33, 50])
def test_sigmas_match_python_exactly(exe, models, steps):
    res = build(exe, models, load("custom_qwen_image_21_t2i.json"), values={"steps": steps})
    assert res["values"]["sigmas"] == qwen_edit.flux_simple_sigmas(steps)


def test_i2i_keeps_the_last_sigmas(exe, models):
    res = build(exe, models, load("arq_qwen_image_21_i2i.json"))
    assert res["values"]["sigmas"] == qwen_edit.flux_simple_sigmas(int(20 / 0.6))[-21:]
    assert "base = vae_to_dit_latents(" in res["source"]


def test_aura_flow_shift_is_used_when_the_workflow_has_it(exe, models):
    wf = load("custom_qwen_image_21_t2i.json")
    wf["90"] = {"class_type": "ModelSamplingAuraFlow", "inputs": {"shift": 3.0, "model": ["4", 0]}}
    wf["13"]["inputs"]["model"] = ["90", 0]
    assert build(exe, models, wf)["values"]["sigmas"] == qwen_edit.simple_sigmas(25, 3.0)


def test_inpaint_reuses_the_reference_as_its_base(exe, models):
    src = build(exe, models, load("custom_qwen_image_21_inpaint.json"))["source"]
    assert "base = ref_latent1" in src
    assert "mask_plane = mask_source[:, :, 0:1]" in src
    assert "base = base, denoise_mask = denoise_mask" in src
    assert src.count("vae_encode(") == 1


def test_cache_node_can_turn_the_cache_off(exe, models):
    wf = load("custom_qwen_image_21_edit.json")
    wf["4"]["inputs"].update(device="off", dtype="int8")
    res = build(exe, models, wf)
    assert 'model_args = "qwen_image_2_1_prefix_cache=false"' in res["source"]
    assert "int8" in res["warnings"][0]


def test_sizes_are_rounded_to_32(exe, models):
    wf = load("custom_qwen_image_21_t2i.json")
    wf["12"]["inputs"].update(width=1000, height=528)
    res = build(exe, models, wf)
    assert res["values"]["size"] == [992, 544]
    assert "992x544" in res["warnings"][0]


def test_large_references_are_encoded_in_tiles(exe, models):
    wf = load("custom_qwen_image_21_edit.json")
    assert build(exe, models, wf)["source"].count("tiling(") == 1  # only the decode
    wf["10"]["inputs"]["megapixels"] = 2.0
    assert build(exe, models, wf)["source"].count("tiling(") == 2
    assert build(exe, models, wf, options={"vae_tile": 0})["source"].count("tiling(") == 0


@pytest.mark.parametrize("node,field,value,reason", [
    ("1", "unet_name", "qwen_image_2512_fp8_e4m3fn.safetensors", "25xx"),
    ("1", "unet_name", "z_image_turbo_bf16.safetensors", "not a Qwen-Image 2.1"),
    ("1", "unet_name", "nope.safetensors", "not found"),
    ("1", "unet_name", "../qwen_image_2.1_bf16.safetensors", "folders"),
    ("2", "clip_name", "qwen_2.5_vl_7b_fp8_scaled.safetensors", "25xx"),
    ("2", "clip_name", "qwen_3_4b.safetensors", "Qwen3-VL"),
    ("2", "clip_name", "qwen3vl_8b_no_vision.safetensors", "vision"),
    ("3", "vae_name", "qwen_image_vae.safetensors", "25xx"),
    ("3", "vae_name", "ae.safetensors", "VAE"),
    ("13", "sampler_name", "dpmpp_2m", "dpmpp_2m"),
    ("13", "scheduler", "karras", "karras"),
])
def test_bad_values_in_the_workflow_are_rejected_by_name(exe, models, node, field, value, reason):
    wf = load("custom_qwen_image_21_edit.json")
    wf[node]["inputs"][field] = value
    res = build(exe, models, wf)
    assert not res["ok"]
    assert [p["node"] for p in res["problems"]] == [node]
    assert reason in res["error"]


def test_a_text_encoder_without_vision_is_enough_for_t2i(exe, models):
    wf = load("custom_qwen_image_21_t2i.json")
    wf["2"]["inputs"]["clip_name"] = "qwen3vl_8b_no_vision.safetensors"
    assert build(exe, models, wf)["ok"]


def test_a_25xx_gguf_is_rejected(exe, models):
    wf = load("custom_qwen_image_21_edit_gguf_lora.json")
    wf["1"]["inputs"]["unet_name"] = "qwen_image_2512-Q8_0.gguf"
    assert "25xx" in build(exe, models, wf)["error"]


@pytest.mark.parametrize("name,reason", [("qwen25-to_q.safetensors", "25xx"),
                                         ("z_image_style_lora.safetensors", "no Qwen-Image")])
def test_other_loras_are_skipped_with_a_warning(exe, models, name, reason):
    wf = load("custom_qwen_image_21_edit_gguf_lora.json")
    wf["80"]["inputs"]["lora_name"] = name
    res = build(exe, models, wf)
    assert res["ok"]
    assert reason in res["warnings"][0]
    assert "apply_lora" not in res["source"]


def test_images_need_the_vae(exe, models):
    wf = load("custom_qwen_image_21_edit.json")
    del wf["11"]["inputs"]["vae"]
    assert "vae" in build(exe, models, wf)["error"]


def test_eleven_references_are_too_many(exe, models):
    wf = load("custom_qwen_image_21_edit.json")
    for i in range(2, 11):
        wf["11"]["inputs"][f"images.image_{i}"] = ["10", 0]
    assert build(exe, models, wf)["ok"]
    wf["11"]["inputs"]["images.image_11"] = ["10", 0]
    assert "too many" in build(exe, models, wf)["error"]


def test_values_sigmas_and_steps(exe, models):
    turbo = load("official_qwen_image_21_turbo_edit.json")
    assert build(exe, models, turbo, values={"steps": 8})["ok"]
    assert "ManualSigmas" in build(exe, models, turbo, values={"steps": 20})["error"]
    res = build(exe, models, load("custom_qwen_image_21_edit.json"), values={"sigmas": [1.0, 0.5, 0.0]})
    assert res["values"]["sigmas"] == [1.0, 0.5, 0.0]
    assert res["values"]["steps"] == 2
    for bad in ([1.0], [0.5, 0.6], "turbo", [1.0, "x"]):
        assert not build(exe, models, load("custom_qwen_image_21_edit.json"), values={"sigmas": bad})["ok"]


@pytest.mark.parametrize("options,ok", [
    ({"vae_tile": 0, "ref_megapixels": 1.0, "multi_gpu": "none", "attention": "flash"}, True),
    ({"multi_gpu": "layer", "device2": "SYCL1"}, True),
    ({"fast": True}, True), ({"fast": "true"}, False),
    ({"auto_8bit": True}, True), ({"auto_8bit": "true"}, False),
    ({"precision": "4bit"}, True), ({"precision": "4bit", "auto_8bit": False}, True), ({"precision": "4"}, False),
    ({"precision": "4bit", "auto_8bit": True}, False),
    ({"multi_gpu": "layer"}, False), ({"multi_gpu": "cfg", "device2": "SYCL1"}, False), ({"unknown": 1}, False)])
def test_options(exe, models, options, ok):
    assert build(exe, models, load("custom_qwen_image_21_edit.json"), options=options)["ok"] is ok


@pytest.mark.parametrize("gguf", [False, True])
def test_fast_matches_the_client(exe, models, gguf):
    """The step cache, and a GGUF loaded as BF16 (also by --arq-preload, or the job would read it again)."""
    p, name = params(models, seed=7, fast=True), "custom_qwen_image_21_edit.json"
    if gguf:
        name = "custom_qwen_image_21_edit_gguf_lora.json"
        p.model = f"{models}/DiffusionModels/qwen-image-2.1-custom-Q8_0.gguf"
        p.loras = [qwen_edit.Lora(f"{models}/Lora/qwen21-style.safetensors", 1.0)]
    on = build(exe, models, load(name), values={"seed": 7}, options={"fast": True})
    off = build(exe, models, load(name), values={"seed": 7})
    assert (on["values"]["fast"], off["values"]["fast"]) == (True, False)
    assert workflow_dgl.compare(on["source"], qwen_edit.render_script_21(p)) == []
    for part in ("source", "preload"):
        assert ('wtype = "bf16"' in on[part]) is gguf
        assert "wtype" not in off[part]


@pytest.mark.parametrize("steps", [5, 6, 8, 20, 25])
def test_fast_drops_the_negative_prompt_at_the_end(exe, models, steps):
    """With a CFG above 1 the steps from 55% on are computed at CFG 1, as in the client. Only in fast mode."""
    p, wf = params(models, seed=7, fast=True, steps=steps, cfg=4.0), load("custom_qwen_image_21_edit.json")
    values = {"seed": 7, "steps": steps, "cfg": 4.0}
    on, off = (build(exe, models, wf, values=values, options={"fast": fast}) for fast in (True, False))
    assert workflow_dgl.compare(on["source"], qwen_edit.render_script_21(p)) == []
    assert "schedule" not in off["source"] and off["source"].count("scale = 4.0)") == 1
    guided = {6: 4, 8: 5, 20: 11, 25: 14}.get(steps)
    if guided is None:
        assert on["source"] == off["source"]
    else:
        row = ", ".join(["4.0"] * guided + ["1.0"] * (steps - guided))
        assert f"cfg(pos, neg, scale = 4.0, schedule = [{row}])" in on["source"]
        assert check_dgl.check(on["source"]) == []


def test_fast_does_not_raise_a_cfg_below_1(exe, models):
    p = params(models, seed=7, fast=True, steps=20, cfg=0.8)
    values = {"seed": 7, "steps": 20, "cfg": 0.8}
    on = build(exe, models, load("custom_qwen_image_21_edit.json"), values=values, options={"fast": True})
    assert workflow_dgl.compare(on["source"], qwen_edit.render_script_21(p)) == []
    assert "scale = 0.8)" in on["source"] and "schedule" not in on["source"]


@pytest.mark.parametrize("precision", ["auto", "8bit", "5bit", "4bit"])
@pytest.mark.parametrize("fast", [False, True])
@pytest.mark.parametrize("gguf", [False, True])
def test_precision_matches_the_client(exe, models, gguf, fast, precision):
    """The type of the weights is all that changes, and --arq-preload asks for the same."""
    p, name = params(models, seed=7, fast=fast, precision=precision), "custom_qwen_image_21_edit.json"
    if gguf:
        name = "custom_qwen_image_21_edit_gguf_lora.json"
        p.model = f"{models}/DiffusionModels/qwen-image-2.1-custom-Q8_0.gguf"
        p.loras = [qwen_edit.Lora(f"{models}/Lora/qwen21-style.safetensors", 1.0)]
    on = build(exe, models, load(name), values={"seed": 7}, options={"fast": fast, "precision": precision})
    off = build(exe, models, load(name), values={"seed": 7}, options={"fast": fast})
    assert (on["values"]["precision"], off["values"]["precision"]) == (precision, "16bit")
    assert workflow_dgl.compare(on["source"], qwen_edit.render_script_21(p)) == []
    base = "bf16" if gguf and fast else ""
    for part in ("source", "preload"):
        assert on[part] != off[part]
        assert on[part].replace(qwen_edit.weight_type(base, precision), base and f', wtype = "{base}"') == off[part]
