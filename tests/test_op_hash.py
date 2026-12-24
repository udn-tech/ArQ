"""Tests of tools/op_hash.py (no GPU needed)."""

from __future__ import annotations

import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "tools"))

import op_hash  # noqa: E402

LOG = """[I] arq ophash graph 0: 22 nodes
[I] arq ophash 16-16 MUL_MAT f32 3072x5540x1x1 07d87eef727904f1
[I] arq ophash 0-0 NORM f32 3072x219x1x1 -
[I] arq ophash 4-4 UNARY f32 3072x1x1x1 000000046b04952a
[I] arq ophash 9-10 ADD f32 18432x1x1x1 00000098fc99bb20
[I] arq ophash 20-21 ADD f32 3072x219x1x1 {txt}
[I] qwen_image arq hash: t=1000 x=811a91dca4d6dae4 c=ea04 out={out} --- qwen_image.hpp:1
"""


def test_parse_keeps_only_large_written_outputs():
    runs = op_hash.parse(LOG.format(txt="00033bda97d810f0", out="37b1e1d0c8943e55"))
    assert len(runs) == 1
    assert runs[0].t == "1000" and runs[0].x == "811a91dca4d6dae4"
    assert [op for op, _, _ in runs[0].ops] == ["MUL_MAT", "ADD"]


def test_compare_counts_differences():
    a = op_hash.parse(LOG.format(txt="00033bda97d810f0", out="aa"))[0]
    b = op_hash.parse(LOG.format(txt="00033bda97d810f0", out="aa"))[0]
    c = op_hash.parse(LOG.format(txt="0003378a1b2d8541", out="bb"))[0]
    assert op_hash.compare(a, b) == (2, 0, "")
    n, diff, first = op_hash.compare(a, c)
    assert (n, diff) == (2, 1) and first.startswith("#1:")


def test_compare_aligns_the_ends():
    a = op_hash.parse(LOG.format(txt="00033bda97d810f0", out="aa"))[0]
    b = op_hash.parse(LOG.format(txt="00033bda97d810f0", out="aa"))[0]
    b.ops.insert(0, ("IM2COL", "f16 27x512x512x1", "0000000000000001"))  # a graph before the model
    assert op_hash.compare(a, b) == (2, 0, "")
