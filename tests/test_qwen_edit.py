"""Tests of the DGL qwen_edit.py makes (no sd.cpp or GPU needed)."""

from __future__ import annotations

import hashlib
import json
import sys
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))
sys.path.insert(0, str(ROOT / "tools"))

import check_dgl  # noqa: E402

import qwen_edit  # noqa: E402
from qwen_edit import EditParams, Lora  # noqa: E402

CASES = {
    "default": EditParams(),
    "cfg": EditParams(cfg=2.5, steps=4),
    "size": EditParams(width=721, height=513, vae_tile=0),
    "lora": EditParams(loras=[Lora("a.safetensors", 1.0), Lora("b.safetensors", 0.5)]),
    "cfg_parallel": EditParams(cfg=2.5, multi_gpu="cfg", device2="SYCL1", loras=[Lora("a.safetensors")]),
    "layer": EditParams(multi_gpu="layer", device2="SYCL1"),
    "sdcli": EditParams(save_path="out.png", prompt='a "quoted" hat'),
    "euler": EditParams(sampler="euler", eta=0.0, ref_timestep_zero=True),
}


@pytest.mark.parametrize("name", list(CASES))
def test_dgl_syntax(name):
    assert check_dgl.check(qwen_edit.render_script(CASES[name])) == []


def test_check_dgl_catches_errors():
    assert check_dgl.check("# version: 0\nfn main(x) {\n    y = (1\n}\n")
    assert check_dgl.check("# version: 0\nfn main(x) {\n    return None\n}\n")


def test_sigmas_match_comfyui():
    sig = qwen_edit.simple_sigmas(8, 3.0)
    want = [1.0, 0.9545, 0.9, 0.8333, 0.75, 0.6429, 0.5, 0.3, 0.0]
    assert [round(s, 4) for s in sig] == want


def test_sizes_and_options():
    src = qwen_edit.render_script(CASES["size"])
    assert "out_w = 720" in src and "out_h = 512" in src and "tiling(" not in src
    assert '"SYCL0&SYCL1"' in qwen_edit.render_script(CASES["layer"])
    par = qwen_edit.render_script(CASES["cfg_parallel"])
    assert "parallel = true" in par and "neg_l1 = apply_lora" in par
    assert "prompt = \"a \\\"quoted\\\" hat\"" in qwen_edit.render_script(CASES["sdcli"])


@pytest.mark.parametrize("bad", [EditParams(multi_gpu="layer"), EditParams(multi_gpu="cfg"),
                                 EditParams(multi_gpu="xx")])
def test_bad_multi_gpu(bad):
    with pytest.raises(ValueError):
        qwen_edit.render_script(bad)


def test_cli_print_script(capsys):
    assert qwen_edit.main(["--print-script", "--lora", "x.safetensors=0.7", "--steps", "4"]) == 0
    out = capsys.readouterr().out
    assert "weight = 0.7" in out and check_dgl.check(out) == []


def _cache(src: str) -> str:
    """The cache = ... argument of the sample() call, or ""."""
    call = src[src.index("latent = sample("):src.index("pixels = vae_decode(")]
    return call.split("cache = ", 1)[1].rstrip().removesuffix(")") if "cache = " in call else ""


PIECES = ', extra_args = "arq_pieces=1"'


def test_fast_mode_adds_only_the_step_cache_and_for_25xx_larger_vae_pieces():
    """One true / false field. Without it the script is the one from before."""
    assert EditParams().fast is False and qwen_edit.Edit21Params().fast is False
    for params, render in ((EditParams, qwen_edit.render_script),
                           (qwen_edit.Edit21Params, qwen_edit.render_script_21)):
        off, on = render(params(steps=8)), render(params(steps=8, fast=True))
        assert render(params(steps=8, fast=False)) == off
        assert _cache(off) == "" and check_dgl.check(on) == []
        assert _cache(on) != "" and on.replace(qwen_edit.fast_cache(8, params().eta), "").replace(PIECES, "") == off
        assert (PIECES in on) is (params is EditParams) and PIECES not in off


@pytest.mark.parametrize("tile", [0, 512, 768])
def test_a_given_vae_tile_is_kept_in_fast_mode(tile):
    on = qwen_edit.render_script(EditParams(steps=8, fast=True, vae_tile=tile))
    assert PIECES not in on and (f"tile_size_w = {tile}, tile_size_h = {tile})" in on) is (tile > 0)
    assert qwen_edit.vae_tiling(None, False) == qwen_edit.vae_tiling(512, True)


def test_fast_mode_follows_the_sampler():
    """taylorseer would leave the noise an ancestral sampler adds in the image (seen with euler_ancestral)."""
    taylor = 'cache(mode = "taylorseer", max_warmup_steps = 3, taylorseer_skip_interval = 1)'
    assert _cache(qwen_edit.render_script_21(qwen_edit.Edit21Params(steps=8, fast=True))) == taylor
    assert _cache(qwen_edit.render_script(EditParams(steps=8, sampler="euler", eta=0.0, fast=True))) == taylor
    for p in (EditParams(steps=8, fast=True), EditParams(steps=8, sampler="euler_a", eta=1.0, fast=True)):
        assert _cache(qwen_edit.render_script(p)).startswith('cache(mode = "spectrum", ')


def test_fast_mode_strength_follows_the_steps():
    assert [qwen_edit.fast_cache(n, eta) for n in (1, 4, 5) for eta in (0.0, 0.5)] == [""] * 6
    assert all("skip_interval = 1)" in qwen_edit.fast_cache(n, 0.0) for n in (6, 15))
    assert all("skip_interval = 2)" in qwen_edit.fast_cache(n, 0.0) for n in (16, 25, 50))
    assert all("window_size = 3," in qwen_edit.fast_cache(n, 0.5) for n in (6, 7, 8))
    assert all("window_size = 2," in qwen_edit.fast_cache(n, 0.5) for n in (9, 15, 16, 50))
    # 2.1 with its own sigmas: the length of the list counts, not steps
    turbo = qwen_edit.Edit21Params(sigmas=list(qwen_edit.TURBO21_SIGMAS), fast=True)
    assert "skip_interval = 1)" in _cache(qwen_edit.render_script_21(turbo))


@pytest.mark.parametrize("bad", ["false", "true", 1, None])
def test_fast_must_be_a_boolean(bad):
    """A settings file may hold "false" by mistake; as a string it would count as true."""
    with pytest.raises(ValueError, match="fast"):
        qwen_edit.render_script(EditParams(fast=bad))
    with pytest.raises(ValueError, match="fast"):
        qwen_edit.render_script_21(qwen_edit.Edit21Params(fast=bad))


def test_fast_21_loads_a_gguf_as_bf16():
    def load(**kw) -> str:
        src = qwen_edit.render_script_21(qwen_edit.Edit21Params(**kw))
        assert check_dgl.check(src) == []
        return src[src.index("load_dit("):src.index("model = model_l")]

    assert 'wtype = "bf16"' in load(model="D:/m/qwen-image-2.1-custom-Q8_0.gguf", fast=True)
    assert "wtype" not in load(model="D:/m/qwen-image-2.1-custom-Q8_0.gguf")
    assert "wtype" not in load(model="D:/m/qwen-image-2.1-custom.safetensors", fast=True)


RENDERERS = ((qwen_edit.render_script, EditParams), (qwen_edit.render_script_21, qwen_edit.Edit21Params))
MARKS = {"auto": "arq_auto8", "8bit": "arq_8bit", "5bit": "arq_5bit", "4bit": "arq_4bit"}


@pytest.mark.parametrize("precision", MARKS)
def test_precision_adds_only_the_weight_type(precision):
    mark = f', wtype = "{MARKS[precision]}"'
    for render, params in RENDERERS:
        for extra in ({}, {"fast": True}):
            off, on = render(params(**extra)), render(params(precision=precision, **extra))
            assert render(params(precision="16bit", **extra)) == off and "wtype" not in off
            assert on.count(mark) == 1 and on.replace(mark, "") == off
    # both copies of the model take the same type, or they would be read twice
    split = qwen_edit.render_script(EditParams(cfg=4.0, multi_gpu="cfg", device2="SYCL1", precision=precision))
    assert split.count(mark) == split.count("load_dit(") == 2


def test_auto_8bit_is_the_old_name_of_auto():
    for render, params in RENDERERS:
        assert params().auto_8bit is False and params().precision == ""
        auto = render(params(precision="auto"))
        assert render(params(auto_8bit=True)) == render(params(auto_8bit=True, precision="auto")) == auto
        assert render(params(auto_8bit=False)) == render(params())
        assert "arq_4bit" in render(params(auto_8bit=False, precision="4bit"))
        with pytest.raises(ValueError, match="auto_8bit"):
            render(params(auto_8bit=True, precision="4bit"))


def test_precision_with_a_gguf():
    # the fast mode multiplies a GGUF as BF16: the server keeps it smaller when asked to, or when that does not fit
    gguf = "D:/m/qwen-image-2.1-custom-Q8_0.gguf"
    render = lambda **k: qwen_edit.render_script_21(qwen_edit.Edit21Params(model=gguf, **k))  # noqa: E731
    for precision, mark in MARKS.items():
        assert f'wtype = "{mark}:bf16")' in render(fast=True, precision=precision)
        assert f'wtype = "{mark}")' in render(precision=precision)


@pytest.mark.parametrize("bad", ["false", "true", 1, None])
def test_auto_8bit_must_be_a_boolean(bad):
    for render, params in RENDERERS:
        with pytest.raises(ValueError, match="auto_8bit"):
            render(params(auto_8bit=bad))


@pytest.mark.parametrize("bad", ["3bit", "16", "Auto", 8, True])
def test_unknown_precision(bad):
    for render, params in RENDERERS:
        with pytest.raises(ValueError, match="precision must be one of auto, 16bit"):
            render(params(precision=bad))


def test_precision_arguments(capsys):
    for runtime in ((), ("--runtime", "21")):
        for precision, mark in MARKS.items():
            assert f'"{mark}"' in _printed(capsys, "--precision", precision, *runtime)
        assert '"arq_auto8"' in _printed(capsys, "--auto-8bit", *runtime)
        assert _printed(capsys, "--precision", "16bit", *runtime) == _printed(capsys, *runtime)
        assert "wtype" not in _printed(capsys, *runtime)


def test_fast_argument(capsys):
    assert "cache(" in _printed(capsys, "--fast") and "cache(" not in _printed(capsys)
    assert "cache(" in _printed(capsys, "--fast", "--runtime", "21")


# ---- Qwen-Image 2.1 ----

def _printed(capsys, *argv: str) -> str:
    assert qwen_edit.main(["--print-script", *argv]) == 0
    return capsys.readouterr().out


def test_21_is_chosen_by_the_model_name(capsys):
    assert 'family = "qwen_image"' in _printed(capsys)
    assert 'family = "qwen_image"' in _printed(capsys, "--model", "D:/m/qwen_image_edit_2511_bf16.safetensors")
    assert 'family = "qwen_image_2_1"' in _printed(capsys, "--model", "D:/m/qwen-image-2.1-custom.safetensors")
    assert 'family = "qwen_image_2_1"' in _printed(capsys, "--runtime", "21")
    assert 'family = "qwen_image_2_1"' in _printed(capsys, "--runtime", "21", "--model", "D:/m/merged.safetensors")


def test_the_25xx_script_did_not_change():
    """The 25xx DGL is the same as in v0.18.0 except for the comments, now in English (sha256 with the defaults)."""
    src = qwen_edit.render_script(qwen_edit.EditParams(model="M"))
    digest = hashlib.sha256(src.encode()).hexdigest()
    assert digest == "84e8555c30d84c8f0bf522d3e305f5dc6124853b5595335f51f6bed2df0128ea"


def test_21_defaults_follow_the_workflow():
    p = qwen_edit.Edit21Params()
    assert (p.steps, p.cfg, p.sampler, p.eta, p.megapixels, p.negative) == (25, 1.0, "euler", 0.0, 1.0, "")
    sigmas = qwen_edit.flux_simple_sigmas(25)
    assert len(sigmas) == 26
    assert sigmas[0] == 1.0 and sigmas[-1] == 0.0
    # from the table of ComfyUI's ModelSamplingFlux (shift 0.69)
    assert sigmas[1] == pytest.approx(0.97952882, abs=1e-7)


def test_21_script_options():
    src = qwen_edit.render_script_21(qwen_edit.Edit21Params(images=2, cfg=3.0, width=1000, height=520, vae_tile=0))
    assert check_dgl.check(src) == []
    assert "fn main(image, image2, prompt, negative)" in src
    assert "out_w = 992" in src and "out_h = 512" in src
    assert "scale_total_pixels(source, 520000.0, 32)" in src
    assert "cfg(pos, neg, scale = 3.0)" in src
    assert "tiling" not in src
    with pytest.raises(ValueError):
        qwen_edit.render_script_21(qwen_edit.Edit21Params(images=11))
    with pytest.raises(ValueError):
        qwen_edit.render_script_21(qwen_edit.Edit21Params(width=512))


def test_21_sigmas_argument(capsys):
    assert qwen_edit.parse_sigmas("turbo") == list(qwen_edit.TURBO21_SIGMAS)
    assert "0.978453, 0.95418" in _printed(capsys, "--runtime", "21", "--sigmas", "turbo")
    assert qwen_edit.parse_sigmas("1.0, 0.5,0") == [1.0, 0.5, 0.0]
    for bad in ("1.0", "0.5,0.9", "1.0,-1"):
        with pytest.raises(ValueError):
            qwen_edit.parse_sigmas(bad)
    with pytest.raises(SystemExit):
        qwen_edit.main(["--print-script", "--sigmas", "turbo"])  # not for 25xx


def test_21_goes_to_its_own_server(monkeypatch, tmp_path, capsys):
    asked = []

    def fake_request(url, body=None, timeout=60):
        asked.append((url, body))
        if body is not None:
            return {"id": "j"}
        return {"status": "completed", "result": {"media": [{"b64_json": "iVBORw=="}]}}

    monkeypatch.setattr(qwen_edit, "_request", fake_request)
    image, out = tmp_path / "a.png", tmp_path / "o.png"
    image.write_bytes(b"x")
    args = ["--image", str(image), "--out", str(out), "--prompt", "p"]
    assert qwen_edit.main(["--runtime", "21", *args]) == 0
    assert asked[0][0].startswith(qwen_edit.SERVER21_DEFAULT)
    assert set(asked[0][1]["inputs"]) == {"image", "prompt", "negative"}
    asked.clear()
    assert qwen_edit.main(args) == 0
    assert asked[0][0].startswith(qwen_edit.SERVER_DEFAULT)
    asked.clear()
    assert qwen_edit.main(["--runtime", "21", "--server", "http://h:1", *args]) == 0
    assert asked[0][0].startswith("http://h:1/")


def test_21_workflows_are_told_apart():
    wf = Path(__file__).resolve().parent / "workflows"
    for path in wf.glob("*.json"):
        data = json.loads(path.read_text(encoding="utf-8"))
        # the i2i one has no 2.1-only node, but the model name tells; the Wan 2.2 videos run on the same runtime
        assert qwen_edit.workflow_is_21(data) is ("qwen_image_21_" in path.name or "_wan22_" in path.name), path.name


@pytest.mark.parametrize("kind, ending", [("video/mp4", ".mp4"), ("video/x-msvideo", ".avi")])
def test_a_video_is_saved_with_its_ending(monkeypatch, tmp_path, kind, ending):
    asked = []

    def fake_post(url, body, timeout=120):
        asked.append(url)
        return {"id": "j", "warnings": []}

    media = [{"name": "poster", "mime_type": "image/png", "b64_json": "UE5H"},
             {"name": "video", "mime_type": kind, "b64_json": "VklERU8="}]
    monkeypatch.setattr(qwen_edit, "_post_json", fake_post)
    monkeypatch.setattr(qwen_edit, "_request", lambda url: {"status": "completed", "result": {"media": media}})
    wf = Path(__file__).resolve().parent / "workflows" / "official_wan22_5b_t2v.json"
    assert qwen_edit.main(["--workflow", str(wf), "--out", str(tmp_path / "o.png")]) == 0
    assert asked == [qwen_edit.SERVER21_DEFAULT + "/arq/v1/workflow"]
    assert (tmp_path / f"o{ending}").read_bytes() == b"VIDEO"
    assert not (tmp_path / "o.png").exists()
