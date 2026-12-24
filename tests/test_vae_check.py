"""Tests of tools/vae_check.py (no GPU needed)."""

from __future__ import annotations

import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "tools"))

import check_dgl  # noqa: E402
import vae_check  # noqa: E402

GOOD = """\
[I] ggml: arq conv cmp 3->96 k3 s1 512x512 +bias: n=100 differ=60 max_abs=2.38e-07 mean_abs=3.13e-09 max_ref=0.822
[I] ggml: arq vae_rms cmp C96 P262144: n=100 differ=0 max_abs=0 mean_abs=0 max_ref=3.38
"""


def test_dgl_is_well_formed():
    src = vae_check.render_vae_script(size=720, tile=512)
    assert check_dgl.check(src) == []
    assert "size = [720, 720]" in src and src.count("tiling(tile_size_w = 512") == 2
    assert "tiling(" not in vae_check.render_vae_script(tile=0)


def test_good_log_passes():
    rows = vae_check.parse(GOOD)
    assert [r["kind"] for r in rows] == ["conv", "vae_rms"]
    lines, bad = vae_check.summarize(rows)
    assert bad == 0 and "60 differ (60.0%)" in lines[0]


def test_bad_logs_fail():
    rms_off = GOOD.replace("differ=0", "differ=1")
    conv_off = GOOD.replace("max_abs=2.38e-07", "max_abs=1e-3")
    nan = GOOD.replace("max_abs=2.38e-07", "max_abs=nan")
    for text in (rms_off, conv_off, nan):
        assert vae_check.summarize(vae_check.parse(text))[1] == 1
    assert vae_check.summarize(vae_check.parse(GOOD.splitlines()[0]))[1] == 1  # no vae_rms line


def test_cli_log(tmp_path, capsys):
    p = tmp_path / "a.log"
    p.write_text(GOOD, encoding="utf-8")
    assert vae_check.main(["log", str(p)]) == 0
    assert "VAE_CHECK_OK" in capsys.readouterr().out
