"""Checks that the fast VAE paths (v0.10.0) give the same values as the old ones.

With GGML_SYCL_ARQ_CONV=2 and GGML_SYCL_ARQ_VAE_RMS=2, sd-cli computes every op that ggml fused by
both the fast path and the old one (IM2COL + MUL_MAT, CONT + RMS_NORM + MUL + CONT) and logs
lines `arq conv cmp ...` / `arq vae_rms cmp ...` (the image uses the values of the old path).

Usage:
    python tools/vae_check.py dgl [--model PATH] [--size 1024] [--tile 512] [--save-path out.png] > vae_check.dgl
            print DGL for the VAE only (encode, then decode). On Windows run scripts\\vae_check.bat vae_check.dgl IMAGE
    python tools/vae_check.py log LOG [...]
            sum up the cmp lines; exits with 1 if any breaks the rules

Rules:
    - vae_rms is bit-identical (differ=0)
    - conv differs only by the order of additions (max_abs / max_ref up to 1e-4). No NaN or inf
"""

from __future__ import annotations

import argparse
import math
import re
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))

from qwen_edit import AIO_DEFAULT, _q  # noqa: E402

CONV_REL_MAX = 1e-4

LINE = re.compile(
    r"arq (?P<kind>conv|vae_rms) cmp (?P<shape>.+?): n=(?P<n>\d+) differ=(?P<differ>\d+) "
    r"max_abs=(?P<max_abs>\S+) mean_abs=(?P<mean_abs>\S+) max_ref=(?P<max_ref>\S+)"
)


def render_vae_script(model: str = AIO_DEFAULT, size: int = 1024, tile: int = 512,
                      save_path: str = "output/vae_check.png") -> str:
    tiling_arg = f", tiling = tiling(tile_size_w = {int(tile)}, tile_size_h = {int(tile)})" if tile > 0 else ""
    return f"""# version: 0.0.0
# ArQ: VAE only (encode then decode at {int(size)}x{int(size)}) for tools/vae_check.py
var {{
    vae_path = {_q(model)}
}}

fn main(image) {{
    source = image::to_f32(image::decode(image, channels = 3), channels = 3)
    vae = load_vae(vae_path, family = "qwen_image", backend = "SYCL0", params_backend = "cpu")
    pixels = tensor::interpolate(source, size = [{int(size)}, {int(size)}], mode = "bilinear", antialias = true)
    lat = vae_encode(vae, pixels, rng = make_rng("cpu", seed = 1), posterior = "mode"{tiling_arg})
    out = vae_decode(vae, lat{tiling_arg})
    saved = image::save({_q(save_path)}, out)
    return {{output_path = saved}}
}}
"""


def _f(s: str) -> float:
    try:
        return float(s)
    except ValueError:
        return math.nan


def parse(text: str) -> list[dict]:
    rows = []
    for m in LINE.finditer(text):
        d = m.groupdict()
        rows.append({
            "kind": d["kind"], "shape": d["shape"], "n": int(d["n"]), "differ": int(d["differ"]),
            "max_abs": _f(d["max_abs"]), "mean_abs": _f(d["mean_abs"]), "max_ref": _f(d["max_ref"]),
        })
    return rows


def judge(row: dict) -> str | None:
    """The reason if a row breaks the rules."""
    vals = (row["max_abs"], row["mean_abs"], row["max_ref"])
    if any(not math.isfinite(v) for v in vals):
        return "NaN or inf"
    if row["kind"] == "vae_rms":
        return None if row["differ"] == 0 else f"differ={row['differ']} (not bit-identical)"
    rel = row["max_abs"] / row["max_ref"] if row["max_ref"] > 0 else row["max_abs"]
    return None if rel <= CONV_REL_MAX else f"max_abs/max_ref={rel:.2e} > {CONV_REL_MAX:g}"


def summarize(rows: list[dict]) -> tuple[list[str], int]:
    lines, bad = [], 0
    for kind in ("conv", "vae_rms"):
        rs = [r for r in rows if r["kind"] == kind]
        if not rs:
            lines.append(f"{kind}: no lines")
            bad += 1
            continue
        n = sum(r["n"] for r in rs)
        differ = sum(r["differ"] for r in rs)
        rel = max((r["max_abs"] / r["max_ref"] if r["max_ref"] > 0 else r["max_abs"]) for r in rs)
        mean_rel = max((r["mean_abs"] / r["max_ref"] if r["max_ref"] > 0 else r["mean_abs"]) for r in rs)
        lines.append(f"{kind}: {len(rs)} runs, {n} values, {differ} differ ({differ / n:.1%}), "
                     f"max_abs/max_ref up to {rel:.2e}, mean_abs/max_ref up to {mean_rel:.2e}")
        for r in rs:
            why = judge(r)
            if why:
                bad += 1
                lines.append(f"  NG: {kind} {r['shape']}: {why}")
    return lines, bad


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = ap.add_subparsers(dest="cmd", required=True)
    d = sub.add_parser("dgl", help="print DGL for the VAE only")
    d.add_argument("--model", default=AIO_DEFAULT)
    d.add_argument("--size", type=int, default=1024)
    d.add_argument("--tile", type=int, default=512)
    d.add_argument("--save-path", default="output/vae_check.png")
    lg = sub.add_parser("log", help="sum up the cmp lines and check them against the rules")
    lg.add_argument("logs", nargs="+")
    a = ap.parse_args(argv)
    if a.cmd == "dgl":
        sys.stdout.write(render_vae_script(a.model, a.size, a.tile, a.save_path))
        return 0
    rows = []
    for p in a.logs:
        rows += parse(Path(p).read_text(encoding="utf-8", errors="replace"))
    lines, bad = summarize(rows)
    print("\n".join(lines))
    print("VAE_CHECK_OK" if not bad else f"VAE_CHECK_NG ({bad})")
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
