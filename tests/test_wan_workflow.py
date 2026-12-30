"""Wan 2.2 workflows (videos): the reader in arq_wan_workflow.hpp of the runtime that also runs Qwen-Image 2.1.

tests/workflows/official_wan22_*.json are ComfyUI's templates in the API form (the "4steps" ones with the switch of the
4 step LoRA on). tests/arqui/video_*.json are what ArQ UI sends. Skipped without clang++.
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

TESTS = ROOT / "tests"

pytestmark = pytest.mark.skipif(not (shutil.which("clang++") or shutil.which("c++")), reason="no clang++")

# file -> (kind, models, size, frames, fps, steps, step where the second model takes over, cfg, shift, LoRAs)
EXPECTED = {
    "workflows/official_wan22_5b_t2v.json": ("t2v", 1, [1280, 704], 121, 24, 20, None, 5.0, 8.0, 0),
    "workflows/official_wan22_5b_i2v.json": ("i2v", 1, [1280, 704], 121, 24, 20, None, 5.0, 8.0, 0),
    "workflows/official_wan22_14b_t2v.json": ("t2v", 2, [640, 640], 81, 16, 20, 10, 3.5, 5.0, 0),
    "workflows/official_wan22_14b_t2v_4steps.json": ("t2v", 2, [640, 640], 81, 16, 4, 2, 1.0, 5.0, 2),
    "workflows/official_wan22_14b_i2v.json": ("i2v", 2, [640, 640], 81, 16, 20, 10, 3.5, 5.0, 0),
    "workflows/official_wan22_14b_i2v_4steps.json": ("i2v", 2, [640, 640], 81, 16, 4, 2, 1.0, 5.0, 2),
    "arqui/video_5b_t2v.json": ("t2v", 1, [1280, 704], 121, 24, 20, None, 5.0, 8.0, 0),
    "arqui/video_5b_i2v.json": ("i2v", 1, [736, 544], 73, 24, 20, None, 5.0, 8.0, 0),
    "arqui/video_14b_4steps_t2v.json": ("t2v", 2, [832, 480], 81, 16, 4, 2, 1.0, 5.0, 2),
    "arqui/video_14b_4steps_i2v.json": ("i2v", 2, [736, 560], 81, 16, 4, 2, 1.0, 5.0, 2),
    "arqui/video_14b_20steps_t2v.json": ("t2v", 2, [640, 368], 49, 16, 20, 10, 3.5, 5.0, 0),
    "arqui/video_14b_20steps_i2v.json": ("i2v", 2, [560, 416], 33, 16, 20, 10, 3.5, 5.0, 0),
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
    return json.loads((TESTS / name).read_text(encoding="utf-8"))


def official(name: str) -> dict:
    return load(f"workflows/official_wan22_{name}.json")


def build(exe, models, wf, values=None, options=None):
    return workflow_dgl.build(wf, [models], options, values, exe)


def node(wf: dict, class_type: str) -> dict:
    """The inputs of the first node of the class."""
    return next(n for n in wf.values() if n["class_type"] == class_type)["inputs"]


def simple(steps: int, shift: float) -> list[float]:
    """ComfyUI's scheduler simple on the 1000 levels of ModelSamplingSD3."""
    levels = [1 - (1000 * i // steps) / 1000 for i in range(steps)]
    return [*(shift * t / (1 + (shift - 1) * t) for t in levels), 0.0]


def test_every_video_workflow_is_listed():
    found = [*TESTS.glob("workflows/official_wan22_*.json"), *TESTS.glob("arqui/video_*.json")]
    assert sorted(p.relative_to(TESTS).as_posix() for p in found) == sorted(EXPECTED)


@pytest.mark.parametrize("name", sorted(EXPECTED))
def test_workflow_builds(exe, models, name):
    kind, count, size, frames, fps, steps, switch, cfg, shift, loras = EXPECTED[name]
    res = build(exe, models, load(name))
    assert res["ok"], res.get("error")
    v, src = res["values"], res["source"]
    assert res["kind"] == kind and res["warnings"] == []
    assert len(v["models"]) == count and len(v["loras"]) == loras
    assert (v["size"], v["frames"], v["fps"]) == (size, frames, fps)
    assert (v["steps"], v.get("switch_step"), v["cfg"], v["shift"]) == (steps, switch, cfg, shift)
    assert [i["name"] for i in res["images"]] == (["image"] if kind == "i2v" else [])
    args = "image, prompt, negative" if kind == "i2v" else "prompt, negative"
    assert f"fn main({args})" in src
    # the prompts travel as strings of the job, never inside the script
    assert res["strings"]["prompt"] and res["strings"]["prompt"] not in src
    # the negative prompt is computed only when the CFG uses it
    assert ("encode_prompt(text, negative" in src) == (cfg != 1.0)
    assert "return {video = video::encode(" in src and 'poster = image::encode(poster, format = "png")' in src
    assert check_dgl.check(src) == []
    assert check_dgl.check(res["preload"]) == []
    # --arq-preload loads with the same arguments as the job
    for line in res["preload"].splitlines():
        if "load_" in line:
            assert line.strip().split(" = ", 1)[-1] in src


@pytest.mark.parametrize("name", ["14b_t2v", "14b_t2v_4steps", "14b_i2v", "14b_i2v_4steps"])
def test_the_two_models_share_the_steps(exe, models, name):
    res = build(exe, models, official(name))
    v = res["values"]
    high, low = v["sigmas"]
    switch = v["switch_step"]
    assert [*high, *low[1:]] == pytest.approx(simple(v["steps"], v["shift"]), abs=1e-6)
    assert high[-1] == low[0] and len(high) == switch + 1
    assert ["high_noise" in m for m in v["models"]] == [True, False]
    # only the first model gets noise; each model has the LoRA with its name
    assert res["source"].count("add_noise(") == 1
    assert [("high_noise" in lora["name"], lora["weight"]) for lora in v["loras"]] == [(True, 1.0), (False, 1.0)][
        :len(v["loras"])]
    # not merged into the fp8 weights: the rounding would lose it
    assert res["source"].count('mode = "forward"') == len(v["loras"])


def test_the_5b_sigmas_are_those_of_comfyui(exe, models):
    runs = json.loads((TESTS / "comfyui_uni_pc.json").read_text(encoding="utf-8"))["runs"]
    for steps, run in runs.items():
        wf = official("5b_t2v")
        node(wf, "ModelSamplingSD3")["shift"] = run["shift"]
        res = build(exe, models, wf, values={"steps": int(steps)})
        assert res["ok"], res.get("error")
        assert res["values"]["sigmas"][0] == pytest.approx(run["sigmas"], abs=1e-6)


def test_values_replace_those_of_the_workflow(exe, models):
    values = {"width": 640, "height": 352, "frames": 33, "steps": 6, "seed": 3, "cfg": 2.0,
              "prompt": "p", "negative": "n"}
    res = build(exe, models, official("5b_t2v"), values=values)
    v = res["values"]
    assert (v["size"], v["frames"], v["steps"], v["seed"], v["cfg"]) == ([640, 352], 33, 6, 3, 2.0)
    assert res["strings"] == {"prompt": "p", "negative": "n"}


def test_odd_sizes_and_lengths_are_rounded_with_a_warning(exe, models):
    res = build(exe, models, official("5b_t2v"), values={"frames": 40, "width": 650})
    assert res["ok"]
    assert res["values"]["frames"] == 37 and res["values"]["size"][0] % 32 == 0
    assert len(res["warnings"]) == 2 and any("40 frames are cut to 37" in w for w in res["warnings"])


@pytest.mark.parametrize("name, width, height, pieces, fast_pieces", [
    ("14b_t2v", 640, 640, None, None),  # decoded whole
    ("5b_t2v", 640, 640, "enabled = false, ", "enabled = false, "),  # only in time
    ("14b_t2v", 736, 560, "enabled = true, tile_size_w = 416, tile_size_h = 560, target_overlap = 0.2308, ", None),
    ("5b_t2v", 1280, 704, "enabled = true, tile_size_w = 512, tile_size_h = 704, target_overlap = 0.2500, ",
     "enabled = true, tile_size_w = 448, tile_size_h = 704, target_overlap = 0.0714, "),
    ("5b_t2v", 704, 1280, "enabled = true, tile_size_w = 704, tile_size_h = 512, target_overlap = 0.2500, ",
     "enabled = true, tile_size_w = 704, tile_size_h = 448, target_overlap = 0.0714, "),
    ("14b_t2v", 1280, 720, "enabled = true, tile_size_w = 512, tile_size_h = 720, target_overlap = 0.2500, ",
     "enabled = true, tile_size_w = 448, tile_size_h = 720, target_overlap = 0.0714, "),
    # too large for pieces along one side: squares
    ("5b_t2v", 2048, 2048, "enabled = true, tile_size_w = 640, tile_size_h = 640, target_overlap = 0.1500, ",
     "enabled = true, tile_size_w = 640, tile_size_h = 640, target_overlap = 0.0500, "),
])
@pytest.mark.parametrize("fast", [False, True])
def test_the_vae_divides_only_the_longer_side(exe, models, name, width, height, pieces, fast_pieces, fast):
    """In fast mode the pieces overlap less, and a slightly larger one is allowed."""
    res = build(exe, models, official(name), values={"width": width, "height": height}, options={"fast": fast})
    pieces = fast_pieces if fast else pieces
    assert res["ok"], res.get("error")
    call = re.sub(r"\s+", " ", re.search(r"frames = vae_decode\(.*?\)\n", res["source"], re.S)[0]).strip()
    tiling = "" if pieces is None else (
        f', tiling = tiling({pieces}temporal_tiling = true, extra_args = "temporal_tile_frames=1")')
    assert call == f"frames = vae_decode(vae, dit_to_vae_latents(vae, latent){tiling})"


def test_the_i2v_source_is_cut_to_the_shape_of_the_video(exe, models):
    src = build(exe, models, official("14b_i2v"))["source"]
    assert "cut = tensor::crop(source" in src
    assert re.search(r"tensor::interpolate\(cut, size = \[640, 640\]", src)


def test_the_options_of_the_client_are_accepted(exe, models):
    """What qwen_edit.py --workflow always sends."""
    res = build(exe, models, official("14b_t2v_4steps"), options={
        "vae_tile": 512, "ref_megapixels": 1.0, "multi_gpu": "none", "device": "SYCL0", "device2": "",
        "params_backend": "cpu", "attention": "flash"})
    assert res["ok"], res.get("error")
    assert res["warnings"] == []


def skipped(source: str) -> list[list[int]]:
    """The steps each sample() leaves out."""
    return [[k for k, v in enumerate(m.split(",")) if v == "0"] for m in re.findall(r'scm_mask = "([01,]+)"', source)]


def guidance(source: str, steps: int) -> list[list[float]]:
    """The CFG of each step of each cfg() with a schedule, [] for one without."""
    out = []
    for m in re.finditer(r"= cfg\(.*?scale = [\d.]+(?:, schedule = \[([^\]]*)\])?\)", source):
        out.append([float(v) for v in m[1].split(",")] if m[1] else [])
        assert len(out[-1]) in (0, steps)
    # a pass before the last steps keeps its one value
    if any(out):
        out = [row or [float(re.search(r"scale = ([\d.]+)", source)[1])] * steps for row in out]
    return out


FRAMES = re.compile(r", frame_window = 2, frame_stride = 2, frame_window_from = (\d+)")


def without_tiling(source: str) -> str:
    """test_the_vae_divides_only_the_longer_side has the numbers of the pieces."""
    return re.sub(r"tile_size_w = \d+, tile_size_h = \d+,\s+target_overlap = [\d.]+", "", source)


# ArQ.UI.Tests has the same numbers for Videos.Skipped, which the estimate of the time uses
@pytest.mark.parametrize("name, steps, full, skips", [
    ("5b_t2v", 12, 4, []),
    ("5b_t2v", 20, 6, [[6, 7, 9, 10, 12, 13, 15, 16, 18]]),
    ("5b_i2v", 30, 9, [[9, 10, 12, 13, 15, 16, 18, 19, 21, 22, 24, 25, 27, 28]]),
    ("14b_t2v", 20, 7, [[7, 8], [1, 2, 4, 5, 7, 8]]),  # the second model counts its own steps
])
def test_fast_mode_leaves_out_steps_in_the_middle(exe, models, name, steps, full, skips):
    wf = official(name)
    plain = build(exe, models, wf, values={"steps": steps})
    fast = build(exe, models, wf, values={"steps": steps}, options={"fast": True})
    assert fast["ok"], fast.get("error")
    assert skipped(fast["source"]) == skips
    assert (fast["values"]["fast"], fast["values"]["skipped_steps"]) == (True, sum(map(len, skips)))
    assert check_dgl.check(fast["source"]) == []
    # the last computed steps (14B: 3, 5B: 2) use the prompt alone; once at CFG 1, it stays there
    cfg = [float(v) for v in re.findall(r"scale = ([\d.]+)", plain["source"])]
    guided = guidance(fast["source"], steps // len(cfg))
    if skips:
        flat = [v for row in guided for v in row]
        left_out = {k + i * len(guided[i]) for i, row in enumerate(skips) for k in row}
        done = [k for k in range(steps) if k not in left_out]
        first = done[-3 if len(cfg) > 1 else -2]
        assert flat == [cfg[0]] * first + [1.0] * (steps - first)
    else:
        assert guided == [[]] * len(cfg)
    # the steps before the first one that can be left out see all frames; both sides of the CFG do the same
    starts = [int(v) for v in FRAMES.findall(fast["source"])]
    assert starts == [full + 1] * 2 + [1, 1] * (len(cfg) - 1) and not FRAMES.search(plain["source"])
    # nothing else changes, and what is loaded stays the same
    bare = FRAMES.sub("", re.sub(r",\n +cache = cache\(.*?\)\)", ")", fast["source"], flags=re.S))
    assert without_tiling(re.sub(r", schedule = \[[^\]]*\]", "", bare)) == without_tiling(plain["source"])
    assert fast["preload"] == plain["preload"]
    off = build(exe, models, wf, values={"steps": steps}, options={"fast": False})
    assert off["source"] == plain["source"] and "cache(" not in plain["source"]


@pytest.mark.parametrize("name", ["5b_t2v", "14b_t2v"])
def test_fast_mode_does_not_raise_a_cfg_below_1(exe, models, name):
    wf = official(name)
    for n in wf.values():
        if "cfg" in n["inputs"]:
            n["inputs"]["cfg"] = 0.8
    fast = build(exe, models, wf, options={"fast": True})
    assert fast["ok"], fast.get("error")
    assert "scale = 0.8)" in fast["source"] and "schedule" not in fast["source"]


@pytest.mark.parametrize("name", ["14b_t2v_4steps", "14b_i2v_4steps"])
def test_fast_mode_computes_all_of_4_steps(exe, models, name):
    """Only the LoRA and the attention over the frames are computed in another way."""
    plain = build(exe, models, official(name))
    fast = build(exe, models, official(name), options={"fast": True})
    assert fast["values"]["skipped_steps"] == 0
    assert plain["source"].count('mode = "forward"') == 2
    assert [int(v) for v in FRAMES.findall(fast["source"])] == [2, 1]
    assert FRAMES.sub("", fast["source"]) == plain["source"].replace('mode = "forward"', 'mode = "joined"')
    assert check_dgl.check(fast["source"]) == []


@pytest.mark.parametrize("options", [{"precision": "8bit"}, {"auto_8bit": True}])
def test_image_options_are_refused(exe, models, options):
    res = build(exe, models, official("5b_t2v"), options=options)
    assert not res["ok"] and "options" in res["error"]


@pytest.mark.parametrize("class_type, field, value, reason", [
    ("KSampler", "sampler_name", "dpmpp_2m", "unknown sampler dpmpp_2m"),
    ("KSampler", "scheduler", "beta", "unknown scheduler beta"),
    ("KSampler", "steps", 0, "steps must be"),
    ("UNETLoader", "unet_name", "nope.safetensors", "nope.safetensors"),
    ("UNETLoader", "weight_dtype", "fp8_e4m3fn", "weight_dtype must be default"),
    ("CLIPLoader", "type", "qwen_image", "type must be wan"),
    ("VAELoader", "vae_name", "wan_2.1_vae.safetensors", "VAE"),
    ("CreateVideo", "fps", 0, "fps must be"),
    ("Wan22ImageToVideoLatent", "length", 100000, "length must be"),
    ("Wan22ImageToVideoLatent", "batch_size", 2, "batch_size must be 1"),
])
def test_what_arq_cannot_run_is_named(exe, models, class_type, field, value, reason):
    wf = official("5b_t2v")
    node(wf, class_type)[field] = value
    res = build(exe, models, wf)
    assert not res["ok"]
    assert reason in res["error"]


def test_a_gap_between_the_two_samplers_is_refused(exe, models):
    wf = load("arqui/video_14b_20steps_t2v.json")
    second = [n for n in wf.values() if n["class_type"] == "KSamplerAdvanced"][1]
    second["inputs"]["start_at_step"] = 12
    assert not build(exe, models, wf)["ok"]


def test_the_25xx_runtime_refuses_videos(exe25, models):
    res = build(exe25, models, official("5b_t2v"))
    assert not res["ok"]
