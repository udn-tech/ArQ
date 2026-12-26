"""Builds the C++ that turns a workflow (ComfyUI API format) into DGL (arq_workflow.hpp) and tries it without sd.cpp.

- Takes examples/server/arq_workflow.hpp out of patches/0001 (patches/qwen21/0001 for the 2.1 runtime, --runtime 21),
  builds a small executable with clang++ and runs it
  (nlohmann's json.hpp v3.11.2 is in tools/third_party, only for this)
- Compares two DGL scripts token by token (comments and blanks are ignored, numbers are compared as float32)
- Makes a folder of fake models for tests (safetensors files with only a header)

Usage:
  python tools/workflow_dgl.py build tests/workflows/custom_qwen_image_i2i.json \
      --model-dir C:/path/to/StabilityMatrix/Data/Models
  python tools/workflow_dgl.py compare a.dgl b.dgl
  python tools/workflow_dgl.py fake-models .makimura-tmp/models
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import shutil
import struct
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
PATCH = ROOT / "patches" / "0001-sdcpp-qwen-edit-sycl.patch"
PATCH21 = ROOT / "patches" / "qwen21" / "0001-sdcpp-qwen21-sycl.patch"  # the Qwen-Image 2.1 runtime
HEADER_PATH = "examples/server/arq_workflow.hpp"
WAN_HEADER_PATH = "examples/server/arq_wan_workflow.hpp"  # Wan 2.2 videos, included by the 2.1 runtime's reader
JSON_DIR = ROOT / "tools" / "third_party"


def header_from_patch(patch: Path = PATCH, path: str = HEADER_PATH) -> str:
    """Take the content of path (default arq_workflow.hpp) out of the new-file part of a patch."""
    lines = patch.read_text(encoding="utf-8").splitlines()
    start = None
    for i, line in enumerate(lines):
        if line.startswith("diff --git ") and line.endswith(f" b/{path}"):
            start = i
            break
    if start is None:
        raise RuntimeError(f"{path} is not in {patch.name}")
    out: list[str] = []
    in_hunk = False
    for line in lines[start + 1:]:
        if line.startswith("diff --git "):
            break
        if line.startswith("@@"):
            in_hunk = True
            continue
        if in_hunk:
            if line.startswith("+"):
                out.append(line[1:])
            elif line.startswith("\\"):
                continue
            else:
                raise RuntimeError(f"{path} should be a new file with only + lines: {line[:40]!r}")
    return "\n".join(out) + "\n"


def compile_cli(header: str | None = None, runtime: str = "25xx") -> Path:
    """Build the C++ (kept by content hash, so only when it changed). runtime is 25xx or 21."""
    if header is None:
        header = header_from_patch(PATCH21 if runtime == "21" else PATCH)
    included = {Path(WAN_HEADER_PATH).name: header_from_patch(PATCH21, WAN_HEADER_PATH)} if runtime == "21" else {}
    compiler = shutil.which("clang++") or shutil.which("c++")
    if not compiler:
        raise RuntimeError("clang++ is missing")
    digest = hashlib.sha256((header + "".join(included.values()) + compiler).encode()).hexdigest()[:16]
    work = Path(tempfile.gettempdir()) / "arq-workflow" / digest
    exe = work / "arq_workflow"
    if exe.exists():
        return exe
    work.mkdir(parents=True, exist_ok=True)
    src = work / Path(HEADER_PATH).name  # the headers include each other by name
    src.write_text(header, encoding="utf-8")
    for name, text in included.items():
        (work / name).write_text(text, encoding="utf-8")
    made = exe.with_name(f"{exe.name}_{os.getpid()}")  # two test runs may build it at the same time
    cmd = [compiler, "-std=c++17", "-O1", "-Wall", "-Wextra", "-Werror", "-DARQ_WORKFLOW_CLI",
           "-isystem", str(JSON_DIR), "-x", "c++", str(src), "-o", str(made)]
    r = subprocess.run(cmd, capture_output=True, text=True)
    if r.returncode != 0:
        raise RuntimeError(f"build failed:\n{r.stderr[-4000:]}")
    os.replace(made, exe)
    return exe


def build(workflow: dict, model_dirs: list[str], options: dict | None = None, values: dict | None = None,
          exe: Path | None = None, runtime: str = "25xx") -> dict:
    """Build a workflow: {"ok": true, "source", "kind", ...} or {"ok": false, "error", "problems"}."""
    exe = exe or compile_cli(runtime=runtime)
    request = {"workflow": workflow, "model_dirs": model_dirs}
    if options is not None:
        request["options"] = options
    if values is not None:
        request["values"] = values
    r = subprocess.run([str(exe)], input=json.dumps(request, ensure_ascii=False), capture_output=True, text=True,
                       encoding="utf-8")
    if r.returncode != 0:
        raise RuntimeError(f"arq_workflow crashed ({r.returncode}): {r.stderr[-2000:]}")
    return json.loads(r.stdout)


# ---- Compare DGL ----

_TOKEN = re.compile(r'"(?:[^"\\]|\\.)*"'                        # string
                    r"|[0-9]+(?:\.[0-9]*)?(?:[eE][+-]?[0-9]+)?"      # number
                    r"|[A-Za-z_][A-Za-z_0-9]*(?:::[A-Za-z_][A-Za-z_0-9]*)*"  # name (with ::)
                    r"|\S")


def tokens(source: str) -> list[str]:
    """The tokens without comments (# to the end of the line, except in strings) and blanks."""
    out: list[str] = []
    for line in source.splitlines():
        for m in _TOKEN.finditer(line):
            tok = m.group(0)
            if tok == "#":
                break
            out.append(tok)
    return out


def _number(tok: str) -> float | None:
    if tok and (tok[0].isdigit()):
        try:
            return float(tok)
        except ValueError:
            return None
    return None


def _f32(x: float) -> bytes:
    return struct.pack("<f", x)


def compare(a: str, b: str) -> list[str]:
    """Token differences of two DGL scripts (empty: the same). Numbers compare as float32, int and float differ."""
    ta, tb = tokens(a), tokens(b)
    diffs: list[str] = []
    for i in range(max(len(ta), len(tb))):
        x = ta[i] if i < len(ta) else "<end>"
        y = tb[i] if i < len(tb) else "<end>"
        if x == y:
            continue
        nx, ny = _number(x), _number(y)
        if nx is not None and ny is not None:
            same_kind = ("." in x or "e" in x.lower()) == ("." in y or "e" in y.lower())
            if same_kind and _f32(nx) == _f32(ny):
                continue
        ctx = " ".join(ta[max(0, i - 6):i])
        diffs.append(f"token {i}: {x!r} != {y!r} (after: ...{ctx})")
        if len(diffs) >= 20:
            diffs.append("(more left out)")
            break
    return diffs


# ---- Fake models ----

def _safetensors(path: Path, tensors: dict[str, list[int]]) -> None:
    header = {k: {"dtype": "BF16", "shape": v, "data_offsets": [0, 0]} for k, v in tensors.items()}
    data = json.dumps(header).encode()
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(struct.pack("<Q", len(data)) + data)


def _dit(prefix: str = "", timestep_zero: bool = False) -> dict[str, list[int]]:
    t = {f"{prefix}img_in.weight": [3072, 64], f"{prefix}transformer_blocks.0.img_mod.1.weight": [18432, 3072],
         f"{prefix}txt_norm.weight": [3584]}
    if timestep_zero:
        t[f"{prefix}__index_timestep_zero__"] = []
    return t


def _text(prefix: str = "", vision: bool = True) -> dict[str, list[int]]:
    t = {f"{prefix}model.layers.27.self_attn.q_proj.weight": [3584, 3584],
         f"{prefix}model.embed_tokens.weight": [152064, 3584]}
    if vision:
        t[f"{prefix}visual.blocks.0.attn.qkv.weight"] = [3840, 1280]
    return t


def _vae(prefix: str = "") -> dict[str, list[int]]:
    return {f"{prefix}conv1.weight": [32, 32, 1, 1, 1], f"{prefix}decoder.head.2.weight": [3, 96, 3, 3, 3],
            f"{prefix}encoder.conv1.weight": [96, 3, 3, 3, 3]}


def _dit21(prefix: str = "") -> dict[str, list[int]]:
    return {f"{prefix}img_in.weight": [4096, 64], f"{prefix}txt_in.text_norm.weight": [4096],
            f"{prefix}transformer_blocks.0.attn.to_q.weight": [4096, 4096]}


def _text21(prefix: str = "", vision: bool = True) -> dict[str, list[int]]:
    t = {f"{prefix}model.layers.35.self_attn.q_proj.weight": [4096, 4096],
         f"{prefix}model.layers.35.self_attn.q_norm.weight": [128]}
    if vision:
        t[f"{prefix}model.visual.deepstack_merger_list.0.norm.weight"] = [4608]
    return t


def _vae21(prefix: str = "") -> dict[str, list[int]]:
    return {f"{prefix}conv1.weight": [128, 128, 1, 1, 1], f"{prefix}decoder.head.2.weight": [4, 144, 1, 3, 3]}


def _wan(dim: int, channels: int) -> dict[str, list[int]]:
    return {"patch_embedding.weight": [dim, channels, 1, 2, 2], "blocks.0.self_attn.q.weight": [dim, dim]}


def _wan_files() -> dict[str, dict[str, list[int]]]:
    """The files of the official Wan 2.2 workflows."""
    files = {
        "DiffusionModels/wan2.2_ti2v_5B_fp16.safetensors": _wan(3072, 48),
        "TextEncoders/umt5_xxl_fp8_e4m3fn_scaled.safetensors": {"shared.weight": [256384, 4096]},
        "VAE/wan_2.1_vae.safetensors": _vae(),
        "VAE/wan2.2_vae.safetensors": {"conv1.weight": [96, 96, 1, 1, 1], "decoder.head.2.weight": [12, 256, 3, 3, 3]},
    }
    for part in ("high", "low"):
        files[f"DiffusionModels/wan2.2_t2v_{part}_noise_14B_fp8_scaled.safetensors"] = _wan(5120, 16)
        files[f"DiffusionModels/wan2.2_i2v_{part}_noise_14B_fp8_scaled.safetensors"] = _wan(5120, 36)
        for lora in ("t2v_lightx2v_4steps_lora_v1.1", "i2v_lightx2v_4steps_lora_v1"):
            files[f"Lora/wan2.2_{lora}_{part}_noise.safetensors"] = {
                "diffusion_model.blocks.0.self_attn.q.lora_down.weight": [64, 5120]}
    return files


def _gguf(path: Path, tensors: dict[str, list[int]]) -> None:
    """A GGUF (v3) with only a header. Shapes are written in GGUF order (reversed)."""
    def text(v: str) -> bytes:
        return struct.pack("<Q", len(v.encode())) + v.encode()

    out = b"GGUF" + struct.pack("<IQQ", 3, len(tensors), 3)
    out += text("general.architecture") + struct.pack("<I", 8) + text("qwen_image")
    out += text("general.quantization_version") + struct.pack("<II", 4, 2)
    out += text("arq.list") + struct.pack("<IIQ", 9, 8, 2) + text("a") + text("bc")
    for name, shape in tensors.items():
        out += text(name) + struct.pack("<I", len(shape)) + b"".join(struct.pack("<Q", d) for d in reversed(shape))
        out += struct.pack("<IQ", 8, 0)
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(out)


def write_fake_models(root: Path) -> Path:
    """Make header-only files laid out and named like StabilityMatrix's Data/Models (for tests)."""
    root = Path(root)
    aio = {**_dit("model.diffusion_model."), **_text("text_encoders.qwen25_7b.transformer."), **_vae("vae.")}
    files = {
        "StableDiffusion/Qwen-Rapid-AIO-example.safetensors": aio,
        # the versions made from Qwen-Image-Edit-2511 carry its mark
        "StableDiffusion/Qwen-Rapid-AIO-example-v23.safetensors": {
            **aio, **_dit("model.diffusion_model.", timestep_zero=True)},
        "DiffusionModels/qwen_image_2512_fp8_e4m3fn.safetensors": _dit("model.diffusion_model."),
        "DiffusionModels/qwen_image_fp8_e4m3fn.safetensors": _dit("model.diffusion_model."),
        "DiffusionModels/qwen_image_edit_fp8_e4m3fn.safetensors": _dit(),
        "DiffusionModels/qwen_image_edit_2509_fp8_e4m3fn.safetensors": _dit(),
        "DiffusionModels/qwen_image_edit_2511_fp8mixed.safetensors": _dit(timestep_zero=True),
        "DiffusionModels/qwen_image_edit_2511_bf16.safetensors": _dit(timestep_zero=True),
        "DiffusionModels/qwen_image_2.1_bf16.safetensors": _dit21(),
        "DiffusionModels/qwen_image_2.1_turbo_bf16.safetensors": _dit21(),
        "StableDiffusion/qwen-image-2.1-merged-aio.safetensors": {
            **_dit21("model.diffusion_model."), **_text21("text_encoders.qwen3vl_8b.transformer."), **_vae21("vae.")},
        "DiffusionModels/z_image_turbo_bf16.safetensors": {
            "cap_embedder.0.weight": [2560], "layers.0.attention.qkv.weight": [11520, 3840]},
        "TextEncoders/qwen_2.5_vl_7b_fp8_scaled.safetensors": _text(),
        "TextEncoders/qwen_3_4b.safetensors": {"model.layers.27.self_attn.q_proj.weight": [4096, 2560],
                                               "model.layers.28.self_attn.q_proj.weight": [4096, 2560]},
        "VAE/qwen_image_vae.safetensors": _vae(),
        "VAE/ae.safetensors": {"decoder.conv_in.weight": [512, 16, 3, 3]},
        "VAE/qwen_image_2.1_vae_bf16.safetensors": _vae21(),
        "TextEncoders/qwen3vl_8b_bf16.safetensors": _text21(),
        "TextEncoders/qwen3vl_8b_no_vision.safetensors": _text21(vision=False),
        "Lora/qwen21-style.safetensors": {
            "transformer_blocks.0.attn.to_q.lora_A.default.weight": [16, 4096],
            "transformer_blocks.0.attn.to_q.lora_B.default.weight": [4096, 16],
            "transformer_blocks.0.img_mlp.out.lora_A.default.weight": [16, 12288]},
        "Lora/qwen25-to_q.safetensors": {
            "transformer_blocks.0.attn.to_q.lora_A.weight": [16, 3072]},
        "Lora/z_image_style_lora.safetensors": {
            "diffusion_model.layers.0.attention.qkv.lora_A.weight": [32, 3840]},
        "Lora/qwen_style_lora.safetensors": {
            "diffusion_model.transformer_blocks.0.attn.add_k_proj.lora_A.weight": [32, 3072]},
        "Lora/qwen-edit-detail.safetensors": {
            "diffusion_model.transformer_blocks.0.attn.add_k_proj.lora_A.weight": [16, 3072]},
    }
    for name in ["Qwen-Image-Lightning-8steps-V1.0.safetensors", "Qwen-Image-Lightning-4steps-V1.0.safetensors",
                 "Qwen-Image-2512-Lightning-4steps-V1.0-fp32.safetensors",
                 "Qwen-Image-Edit-Lightning-4steps-V1.0-bf16.safetensors",
                 "Qwen-Image-Edit-2509-Lightning-4steps-V1.0-bf16.safetensors",
                 "Qwen-Image-Edit-2511-Lightning-4steps-V1.0-bf16.safetensors"]:
        files[f"Lora/{name}"] = {"transformer_blocks.0.attn.add_k_proj.lora_down.weight": [64, 3072]}
    for rel, tensors in {**files, **_wan_files()}.items():
        _safetensors(root / rel, tensors)
    _gguf(root / "DiffusionModels/qwen-image-2.1-custom-Q8_0.gguf", _dit21())
    _gguf(root / "DiffusionModels/qwen_image_2512-Q8_0.gguf", _dit())
    return root


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    sub = ap.add_subparsers(dest="cmd", required=True)
    b = sub.add_parser("build", help="build DGL from a workflow")
    b.add_argument("workflow")
    b.add_argument("--model-dir", action="append", default=[])
    b.add_argument("--options", default=None, help="JSON (vae_tile, ref_megapixels, multi_gpu, ...)")
    b.add_argument("--values", default=None, help="JSON (prompt, negative, seed, steps, cfg, denoise)")
    b.add_argument("--runtime", default="25xx", choices=["25xx", "21"], help="which runtime's reader to use")
    b.add_argument("--source", action="store_true", help="print only the DGL")
    c = sub.add_parser("compare", help="compare two DGL scripts (SAME if equal)")
    c.add_argument("a")
    c.add_argument("b")
    f = sub.add_parser("fake-models", help="make a folder of fake models for tests")
    f.add_argument("dir")
    a = ap.parse_args(argv)
    if a.cmd == "build":
        wf = json.loads(Path(a.workflow).read_text(encoding="utf-8"))
        res = build(wf, a.model_dir, json.loads(a.options) if a.options else None,
                    json.loads(a.values) if a.values else None, runtime=a.runtime)
        if a.source and res.get("ok"):
            print(res["source"], end="")
        else:
            print(json.dumps(res, ensure_ascii=False, indent=1))
        return 0 if res.get("ok") else 1
    if a.cmd == "compare":
        diffs = compare(Path(a.a).read_text(encoding="utf-8"), Path(a.b).read_text(encoding="utf-8"))
        for d in diffs:
            print(d)
        print("SAME" if not diffs else f"DIFFERENT ({len(diffs)})")
        return 0 if not diffs else 1
    if a.cmd == "fake-models":
        print(write_fake_models(Path(a.dir)))
        return 0
    return 2


if __name__ == "__main__":
    sys.exit(main())
