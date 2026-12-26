"""Tests of the text to image DGL tools/qwen_t2i.py makes (no sd.cpp or GPU needed)."""

from __future__ import annotations

import sys
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))
sys.path.insert(0, str(ROOT / "tools"))

import check_dgl  # noqa: E402
import qwen_t2i  # noqa: E402
from qwen_t2i import T2IParams  # noqa: E402

CASES = {
    "default": T2IParams(prompt="a cat"),
    "cfg1": T2IParams(cfg=1.0, steps=8),
    "sdcli": T2IParams(save_path="out.png", prompt='a "quoted" hat'),
    "euler_notile": T2IParams(sampler="euler", eta=0.0, vae_tile=0, width=1024, height=768),
}


@pytest.mark.parametrize("name", list(CASES))
def test_dgl_syntax(name):
    assert check_dgl.check(qwen_t2i.render_t2i_script(CASES[name])) == []


def test_no_image_dependency():
    src = qwen_t2i.render_t2i_script(CASES["default"])
    assert "fn main(prompt, negative)" in src
    assert "image::decode" not in src and "vae_encode" not in src and "media" not in src and "ref_latents" not in src


def test_defaults_follow_official_and_workflow():
    p = T2IParams()
    assert (p.steps, p.cfg, p.width, p.height) == (50, 4.0, 1328, 1328)
    src = qwen_t2i.render_t2i_script(p)
    assert "qwen_image_2512_fp8_e4m3fn.safetensors" in src
    assert "qwen_2.5_vl_7b_fp8_scaled.safetensors" in src and "qwen_image_vae.safetensors" in src
    assert "use_negative = true" in src and "neg = predictor(model, neg_cond)" in src
    assert src.count("1.0, ") >= 1 and "0.0])" in src  # sigmas go from 1.0 to 0.0


def test_cfg1_and_sdcli():
    assert "use_negative = false" in qwen_t2i.render_t2i_script(CASES["cfg1"])
    src = qwen_t2i.render_t2i_script(CASES["sdcli"])
    assert "fn main()" in src and 'prompt = "a \\"quoted\\" hat"' in src and "image::save" in src
    src = qwen_t2i.render_t2i_script(CASES["euler_notile"])
    assert "out_w = 1024" in src and "out_h = 768" in src and "tiling(" not in src and 'method = "euler"' in src


def test_fast_mode_adds_only_the_step_cache():
    on, off = (qwen_t2i.render_t2i_script(T2IParams(steps=20, fast=f)) for f in (True, False))
    assert "spectrum_window_size = 2" in on and check_dgl.check(on) == []
    assert on.replace(qwen_t2i.fast_cache(20, 0.5), "") == off


def test_bad_size():
    with pytest.raises(ValueError):
        qwen_t2i.render_t2i_script(T2IParams(width=1000))


@pytest.mark.parametrize("extra,mark", [
    ({"auto_8bit": True}, "arq_auto8"), ({"precision": "auto"}, "arq_auto8"), ({"precision": "8bit"}, "arq_8bit"),
    ({"precision": "5bit"}, "arq_5bit"), ({"precision": "4bit"}, "arq_4bit"),
])
def test_precision_adds_only_the_weight_type(extra, mark):
    on, off = (qwen_t2i.render_t2i_script(T2IParams(**e)) for e in (extra, {"precision": "16bit"}))
    assert on.count(f', wtype = "{mark}"') == 1 and on.replace(f', wtype = "{mark}"', "") == off
    assert off == qwen_t2i.render_t2i_script(T2IParams())
