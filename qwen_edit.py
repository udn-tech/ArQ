"""ArQ client: builds a DGL script from the request, sends it to sd-server (the SYCL build) and gets the image back.

The steps follow a ComfyUI workflow for Qwen-Image edit (i2i). How the nodes map:

- LoadImage -> image (passed as bytes; alpha is dropped)
- CheckpointLoaderSimple (AIO) -> load_dit / load_text_encoder / load_vae
  (the diffusion model, the text encoder and the VAE can also be separate files)
- Power Lora Loader / LoraLoaderModelOnly -> apply_lora(mode="merge") (added with loras)
- ImageScaleToTotalPixels(lanczos, megapixels) -> VAEEncode -> the output size (denoise=1, so the content is not
  used, only the size; the VAE cuts it down to a multiple of 8)
- TextEncodeQwenImageEditPlus (positive) -> encode_prompt(media=[image at 384² area]) and the reference latent
  (1024² area, multiples of 8)
- TextEncodeQwenImageEdit (negative) -> encode_prompt(media=[image]), no reference latent (ComfyUI has none on the
  negative either). Not built when cfg=1
- ModelSamplingAuraFlow(shift) + scheduler "simple" -> sigmas (computed here with ComfyUI's formula and passed in)
- CFGNorm(strength) -> cfg(norm=strength) (no effect at cfg=1)
- ClownsharKSampler_Beta(linear/euler, eta, hard) -> sample(method="euler_a", eta, extra_args="noise_mode=hard,...")
- VAEDecode -> vae_decode. Saving (Image Saver) is left out (a PNG is returned)
- MultiGPU_WorkUnits -> multi_gpu ("none" / "layer" / "cfg")

Usage (with sd-server running):
  python qwen_edit.py --server http://127.0.0.1:7861 --image in.png --prompt "..." --out out.png
  python qwen_edit.py --print-script ...   # only print the DGL script

Send a workflow as it is (sd-server's POST /arq/v1/workflow; the server reads it and builds the DGL):
  python qwen_edit.py --workflow wf.json --image in.png [--mask m.png] [--image2 b.png] [--prompt "..."] --out out.png
  python qwen_edit.py --workflow wf.json --dry-run      # only show the DGL it builds (nothing runs)
  Give the images by LoadImage node id, file name or input name (image, image2, image3, mask):
  --input KEY=PATH.
  A Wan 2.2 workflow (it saves a video) goes to the 2.1 runtime too. Change its length with
  --values '{"width": 640, "height": 352, "frames": 33}'; --out gets the type of the video (.mp4):
  python qwen_edit.py --workflow official_wan22_5b_t2v.json --prompt "..." --out out.mp4

Qwen-Image 2.1 (and turbo, derived and merged models that keep the 2.1 structure) runs on another runtime
(sd-server-qwen21), by default on port 7862 (--server21).
It is chosen by the model name or the nodes of the workflow (--runtime auto). To choose it: --runtime 21 / 25xx:
  python qwen_edit.py --runtime 21 --image in.png --prompt "..." --out out.png           # the default 2.1 weights
  python qwen_edit.py --model .../qwen-image-2.1-xxx.safetensors --sigmas turbo ...  # turbo (8 steps)
  python qwen_edit.py --runtime 21 --width 1024 --height 1024 --prompt "..." ...          # no image: text to image

Weight paths are paths on the server machine. The default folder is the environment variable ARQ_MODEL_DIR
(StabilityMatrix's Data\\Models). ARQ_AIO_MODEL sets the default 25xx checkpoint (a full path, or a path under
ARQ_MODEL_DIR).
"""

from __future__ import annotations

import argparse
import base64
import json
import math
import os
import re
import sys
import time
import urllib.error
import urllib.request
from dataclasses import dataclass, field

# Folder of the weights (a path on the server machine), from ARQ_MODEL_DIR
MODEL_DIR = os.environ.get("ARQ_MODEL_DIR", "C:/path/to/StabilityMatrix/Data/Models").replace("\\", "/").rstrip("/")


def _under_model_dir(path: str) -> str:
    """A full path as it is, another path as one under MODEL_DIR."""
    path = path.replace("\\", "/")
    return path if path.startswith("/") or ":" in path else f"{MODEL_DIR}/{path}"


# Default checkpoint of the 25xx runtime. ARQ_AIO_MODEL sets the real one; the name here is only an example
AIO_DEFAULT = _under_model_dir(os.environ.get("ARQ_AIO_MODEL") or "StableDiffusion/Qwen-Rapid-AIO-example.safetensors")
NEGATIVE_DEFAULT = ("ugly, blurry, distorted, artifacts, bad, wrong, low quality, anime, digital art, semirealistic, "
                    "cartoon, manga, drawing, fake, unreal, ")

# Qwen-Image 2.1 (another runtime)
MODEL21_DEFAULT = f"{MODEL_DIR}/DiffusionModels/qwen_image_2.1_bf16.safetensors"
TEXT21_DEFAULT = f"{MODEL_DIR}/TextEncoders/qwen3vl_8b_bf16.safetensors"
VAE21_DEFAULT = f"{MODEL_DIR}/VAE/qwen_image_2.1_vae_bf16.safetensors"
SERVER_DEFAULT = "http://127.0.0.1:7861"     # the 25xx runtime
SERVER21_DEFAULT = "http://127.0.0.1:7862"   # the 2.1 runtime
# The 8 steps of the official turbo workflow (ManualSigmas)
TURBO21_SIGMAS = (1.0, 0.978453, 0.95418, 0.926626, 0.89508, 0.845148, 0.704534, 0.414568, 0.0)
MAX_REFERENCES_21 = 10
# Up to this area the 2.1 VAE encodes without tiles (pixels; about 7 GB at 1 MP)
VAE21_WHOLE_ENCODE = 1.5 * 1048576


@dataclass
class Lora:
    path: str
    weight: float = 1.0


@dataclass
class EditParams:
    prompt: str = ""
    negative: str = NEGATIVE_DEFAULT
    steps: int = 8
    cfg: float = 1.0
    seed: int = 0
    megapixels: float = 1.0          # ImageScaleToTotalPixels (area of the output image)
    width: int | None = None         # set both width and height to fix the size (cut down to a multiple of 8)
    height: int | None = None
    shift: float = 3.0               # ModelSamplingAuraFlow
    eta: float = 0.5                 # eta of ClownsharKSampler (0 is plain euler)
    sampler: str = "res4lyf_euler"   # res4lyf_euler (as in the workflow) / euler / euler_a
    cfg_norm: float = 1.0            # strength of CFGNorm (0 turns it off)
    model: str = AIO_DEFAULT         # diffusion model
    text_encoder: str = ""           # empty: the same file as model (AIO)
    vae: str = ""                    # empty: the same file as model (AIO)
    loras: list[Lora] = field(default_factory=list)
    ref_timestep_zero: bool = False  # zero_cond_t of Qwen-Image-Edit-2511 (true for a 2511 model)
    device: str = "SYCL0"            # GPU to compute on (ggml name)
    device2: str = ""                # second GPU (when multi_gpu is layer / cfg)
    multi_gpu: str = "none"          # none / layer (split by layers) / cfg (positive and negative on separate GPUs)
    params_backend: str = "cpu"      # where the weights stay (cpu = main memory; moved to the GPU as needed)
    # attention of the diffusion model (auto picks the faster one on a small probe; its buffer passes 10 GB at 1 MP)
    attention: str = "flash"
    ref_megapixels: float = 1.0      # area of the reference latent (1024² = 1.0 in the workflow; smaller is faster)
    # VAE tile size (pixels; 0 = no tiles; 1 MP in one go takes more than 16 GB; None: see vae_tiling)
    vae_tile: int | None = None
    save_path: str = ""              # for sd-cli: save the image to this path (empty: return a PNG)
    fast: bool = False               # fast mode: skip some steps (see fast_cache). The image changes a little
    auto_8bit: bool = False          # the name of v1.7.0 for precision "auto"
    precision: str = ""              # of the weights: one of PRECISIONS, "" for 16bit (see weight_type)


def simple_sigmas(steps: int, shift: float) -> list[float]:
    """Sigmas of ComfyUI's ModelSamplingAuraFlow (multiplier 1) + scheduler "simple"."""
    table = [shift * t / (1 + (shift - 1) * t) for t in ((i + 1) / 1000 for i in range(1000))]
    ss = len(table) / steps
    sig = [float(table[-(1 + int(x * ss))]) for x in range(steps)]
    return sig + [0.0]


def _q(s: str) -> str:
    return json.dumps(s, ensure_ascii=False)


def _num(x: float) -> str:
    r = repr(float(x))
    return r if ("." in r or "e" in r) else r + ".0"


def _bool(value: object, name: str) -> bool:
    """A true / false setting. A string such as "false" is refused, since it would count as true."""
    if not isinstance(value, bool):
        raise ValueError(f"{name} must be true or false: {value!r}")
    return value


# The precision the server holds the weights in (arq_weights.hpp). Smaller ones are made while the file is read and
# multiplied as BF16; the files never change, and weights are never made larger than in the file.
#   16bit       as they are in the file (the default)
#   auto        the same while the memory is enough for them, 8bit when it is not
#   8bit, 5bit, 4bit  always that small, for less memory. The smaller, the more the image changes
PRECISIONS = ("auto", "16bit", "8bit", "5bit", "4bit")


def pick_precision(precision: str, auto_8bit: bool = False) -> str:
    """One of PRECISIONS from the two settings. auto_8bit is the name v1.7.0 had for "auto"."""
    if precision and precision not in PRECISIONS:
        raise ValueError(f"precision must be one of {', '.join(PRECISIONS)}: {precision!r}")
    if _bool(auto_8bit, "auto_8bit"):
        if precision not in ("", "auto"):
            raise ValueError(f'auto_8bit is precision "auto": leave it out to use precision "{precision}"')
        return "auto"
    return precision or "16bit"


def weight_type(base: str, precision: str) -> str:
    """The wtype argument of load_dit() for one of PRECISIONS, or "" for the precision of the file."""
    if precision != "16bit":
        mark = "arq_auto8" if precision == "auto" else f"arq_{precision}"
        base = f"{mark}:{base}" if base else mark
    return f', wtype = "{base}"' if base else ""


# Fast mode: some steps are not computed but estimated from the ones before, with a step cache of stable-diffusion.cpp.
# With fewer steps than FAST_MIN_STEPS nothing is skipped. The first and the last steps are always computed: they decide
# the composition and the fine detail.
FAST_MIN_STEPS = 6
FAST_LONG_STEPS = 16   # from here on "taylorseer" skips two steps in a row, below one
FAST_WARMUP_STEPS = 3
FAST_SHORT_STEPS = 8   # up to here "spectrum" skips two steps in a row, above one


def fast_cache(steps: int, eta: float) -> str:
    """The step cache of the fast mode as the last argument of sample(), or "" when there are too few steps.

    A sampler that adds new noise at every step (eta > 0) needs "spectrum", which extends the denoised image. The output
    of the model, which "taylorseer" extends, still holds the noise of the step before, and that noise would stay in the
    image. Such images also change more: with many steps, two skipped in a row can turn a person into someone else.
    """
    if steps < FAST_MIN_STEPS:
        return ""
    if eta > 0:
        args = ('mode = "spectrum", spectrum_w = 0.0, '
                f"spectrum_window_size = {3 if steps <= FAST_SHORT_STEPS else 2}, spectrum_flex_window = 0.0, "
                f"spectrum_warmup_steps = {FAST_WARMUP_STEPS}, spectrum_stop_percent = 0.95")
    else:
        args = (f'mode = "taylorseer", max_warmup_steps = {FAST_WARMUP_STEPS}, '
                f"taylorseer_skip_interval = {2 if steps >= FAST_LONG_STEPS else 1}")
    return f",\n                    cache = cache({args})"


def vae_tiling(tile: int | None, fast: bool = False) -> str:
    """The tiling argument of vae_encode() and vae_decode().

    Without a size: tiles of 512, and in fast mode (25xx only) as few pieces as fit in memory
    (get_tile_sizes() in vae.hpp).
    """
    if tile is not None and tile <= 0:
        return ""
    size = 512 if tile is None else int(tile)
    pieces = ', extra_args = "arq_pieces=1"' if fast and tile is None else ""
    return f", tiling = tiling(tile_size_w = {size}, tile_size_h = {size}{pieces})"


FAST_GUIDED_PERCENT = 55


def fast_schedule(steps: int, cfg: float, eta: float) -> str:
    """Fast mode with a CFG above 1: the schedule as the last argument of cfg(), or "" when it does not apply.

    From 55% of the steps on the prompt alone is computed (CFG 1), which halves these steps. The composition and the
    colors are settled by then. Not with a sampler that adds noise (eta > 0): "spectrum" would start again there and
    compute a step more, so nothing is gained.
    """
    if cfg <= 1.0 or steps < FAST_MIN_STEPS or eta > 0:
        return ""
    values = [cfg if 100 * i < FAST_GUIDED_PERCENT * steps else 1.0 for i in range(steps)]
    return f", schedule = [{', '.join(_num(v) for v in values)}]"


def render_script(p: EditParams) -> str:
    """The DGL program with the request filled in (fn main(image, prompt, negative))."""
    text_path = p.text_encoder or p.model
    vae_path = p.vae or p.model
    use_negative = p.cfg != 1.0
    sigmas = simple_sigmas(p.steps, p.shift)
    fast = _bool(p.fast, "fast")
    cache = fast_cache(len(sigmas) - 1, p.eta) if fast else ""
    schedule = fast_schedule(len(sigmas) - 1, p.cfg, p.eta) if fast else ""
    wtype = weight_type("", pick_precision(p.precision, p.auto_8bit))
    if p.sampler == "res4lyf_euler":
        method, eta, extra = "euler_a", p.eta, "noise_mode=hard,normalize_noise=true"
    else:
        method, eta, extra = p.sampler, p.eta, ""
    dit_backend = p.device
    if p.multi_gpu == "layer":
        if not p.device2:
            raise ValueError("multi_gpu=layer needs device2")
        dit_backend = f"{p.device}&{p.device2}"
    parallel = p.multi_gpu == "cfg" and use_negative
    if p.multi_gpu == "cfg" and not p.device2:
        raise ValueError("multi_gpu=cfg needs device2")
    if p.multi_gpu not in ("none", "layer", "cfg"):
        raise ValueError(f"multi_gpu must be none / layer / cfg: {p.multi_gpu}")
    # For sd-cli the prompt is written into the script (@file of --dgl-input arrives as bytes)
    if p.save_path:
        main_args = "image"
        prompt_lines = f"    prompt = {_q(p.prompt)}\n    negative = {_q(p.negative)}\n"
    else:
        main_args = "image, prompt, negative"
        prompt_lines = ""
    if p.save_path:
        finish = f"    saved = image::save({_q(p.save_path)}, pixels)\n    return {{output_path = saved}}"
    else:
        finish = '    return image::encode(pixels, format = "png")'
    if p.width and p.height:
        size_lines = f"    out_w = {p.width // 8 * 8}\n    out_h = {p.height // 8 * 8}\n"
    else:
        size_lines = ("    scaled = area_size(width, height, megapixels * 1048576.0, 1)\n"
                      "    out_w = math::floor(scaled[0] / 8.0) * 8\n"
                      "    out_h = math::floor(scaled[1] / 8.0) * 8\n")

    tiling_arg = vae_tiling(p.vae_tile, p.fast)
    lora_lines = "".join(
        f'    model_l{i} = apply_lora(model_l{i - 1}, load_lora({_q(lo.path)}),\n'
        f'                            weight = {_num(lo.weight)}, mode = "merge")\n'
        for i, lo in enumerate(p.loras, start=1))
    lora_last = f"model_l{len(p.loras)}"
    if parallel:
        # CFG on two GPUs: the negative runs at the same time on the same model on the second GPU (with the same LoRAs)
        neg_lines = (f'    neg_l0 = load_dit(model_path, family = "qwen_image", backend = {_q(p.device2)}, '
                     f'params_backend = {_q(p.params_backend)}, attn_type = {_q(p.attention)}{wtype})\n')
        neg_lines += "".join(
            f'    neg_l{i} = apply_lora(neg_l{i - 1}, load_lora({_q(lo.path)}),\n'
            f'                          weight = {_num(lo.weight)}, mode = "merge")\n'
            for i, lo in enumerate(p.loras, start=1))
        neg_lines += f"    neg_model = neg_l{len(p.loras)}\n"
    else:
        neg_lines = f"    neg_model = {lora_last}\n"

    return f"""# version: 0.0.0
# ArQ: the ComfyUI Qwen-Image i2i workflow as DGL. Generated by qwen_edit.py.
# Based on the DGL and the Qwen Image Edit template of stable-diffusion.cpp (MIT).

var {{
    model_path = {_q(p.model)}
    text_path = {_q(text_path)}
    vae_path = {_q(vae_path)}
    seed = {int(p.seed)}
    cfg_scale = {_num(p.cfg)}
    cfg_norm = {_num(p.cfg_norm)}
    megapixels = {_num(p.megapixels)}
    use_negative = {"true" if use_negative else "false"}
}}

fn sqrt_step(estimate, index, value) {{
    return (estimate + value / estimate) / 2
}}

fn positive_sqrt(value) {{
    return fold(tensor::to_list(tensor::arange(0, 40)), value + 1.0, process = sqrt_step, value = value)
}}

# [width, height] scaled to an area (in pixels), ratio kept, rounded to factor (ComfyUI's round(w * scale / f) * f)
fn area_size(width, height, area, factor) {{
    scale = positive_sqrt(area / (width * height * 1.0))
    return [math::round(width * scale / factor) * factor, math::round(height * scale / factor) * factor]
}}

fn main({main_args}) {{
{prompt_lines}    source = image::to_f32(image::decode(image, channels = 3), channels = 3)
    width = tensor::shape(source)[0]
    height = tensor::shape(source)[1]

    # output size: ImageScaleToTotalPixels(megapixels, resolution_steps=1) -> VAEEncode (cut down to a multiple of 8)
{size_lines}
    model_l0 = load_dit(model_path, family = "qwen_image", backend = {_q(dit_backend)},
                        params_backend = {_q(p.params_backend)},
                        attn_type = {_q(p.attention)}{wtype})
{lora_lines}    model = {lora_last}
{neg_lines}    text = load_text_encoder(text_path, family = "qwen_image", backend = {_q(p.device)},
                             params_backend = {_q(p.params_backend)})
    vae = load_vae(vae_path, family = "qwen_image", backend = {_q(p.device)}, params_backend = {_q(p.params_backend)})

    # reference latent (the VAE side of TextEncodeQwenImageEditPlus: 1024² area, multiples of 8;
    # antialiased bilinear instead of area)
    ref_size = area_size(width, height, {_num(p.ref_megapixels * 1048576.0)}, 8)
    ref_pixels = tensor::interpolate(source, size = ref_size, mode = "bilinear", antialias = true)
    encode_rng = make_rng("cpu", seed = seed)
    ref_latent = vae_to_dit_latents(vae, vae_encode(vae, ref_pixels, rng = encode_rng, posterior = "mode"{tiling_arg}))

    # vision input (384² area; sd.cpp fits it to multiples of 28)
    vl_pixels = tensor::interpolate(source, size = area_size(width, height, 147456.0, 1), mode = "bilinear",
                                    antialias = true)
    positive = encode_prompt(text, prompt, width = out_w, height = out_h, media = [vl_pixels])
    pos = predictor(model, positive, ref_latents = [ref_latent], ref_index_mode = "increase",
                    force_ref_timestep_zero = {"true" if p.ref_timestep_zero else "false"})
    guided = if use_negative {{
        neg_cond = encode_prompt(text, negative, width = out_w, height = out_h, media = [source])
        neg = predictor(neg_model, neg_cond)
        cfg(pos, neg, scale = cfg_scale, norm = cfg_norm, parallel = {"true" if parallel else "false"}{schedule})
    }} else {{
        cfg(pos, pos, scale = 1.0, norm = cfg_norm)
    }}

    base = tensor::zeros(latent_shape(vae, width = out_w, height = out_h))
    sigmas = tensor::vector([{", ".join(_num(s) for s in sigmas)}])
    rng = make_rng("cpu", seed = seed)
    start = add_noise(guided, base, tensor::randn_like(base, rng = rng), sigma = sigmas[0])
    latent = sample(start, sigmas, predict = guided, rng = rng, method = {_q(method)}, eta = {_num(eta)},
                    extra_args = {_q(extra)}{cache})
    pixels = vae_decode(vae, dit_to_vae_latents(vae, latent){tiling_arg})
{finish}
}}
"""


# ---- Qwen-Image 2.1 ----


@dataclass
class Edit21Params:
    """A 2.1 request. The defaults follow the ComfyUI Qwen-Image-2.1-edit workflow (25 steps, CFG 1, euler, simple)."""

    prompt: str = ""
    negative: str = ""
    steps: int = 25
    cfg: float = 1.0
    seed: int = 0
    megapixels: float = 1.0          # ImageScaleToTotalPixels (area of image 1 = output size)
    width: int | None = None         # set both to fix the size (rounded to 32; keep the ratio of the source)
    height: int | None = None
    shift: float = 0.69              # mu of 2.1 (as ComfyUI's ModelSamplingFlux; does not depend on the size)
    sigmas: list[float] = field(default_factory=list)  # used as they are when given (turbo; steps is ignored)
    sampler: str = "euler"
    eta: float = 0.0
    images: int = 1                  # number of reference images (0: text to image)
    model: str = MODEL21_DEFAULT
    text_encoder: str = TEXT21_DEFAULT  # empty: the same file as model (merged)
    vae: str = VAE21_DEFAULT            # empty: the same file as model (merged)
    loras: list[Lora] = field(default_factory=list)
    device: str = "SYCL0"
    params_backend: str = "cpu"
    attention: str = "flash"
    # VAE tile size (pixels; 0 = no tiles). Decoding 1 MP in one go takes 24 GB.
    # References are encoded in one go up to VAE21_WHOLE_ENCODE (the same latent as ComfyUI)
    vae_tile: int = 512
    save_path: str = ""
    fast: bool = False               # fast mode: skip some steps, load a GGUF as BF16. The image changes a little
    auto_8bit: bool = False          # the name of v1.7.0 for precision "auto"
    precision: str = ""              # of the weights: one of PRECISIONS, "" for 16bit (see weight_type)


def flux_simple_sigmas(steps: int, mu: float = 0.69) -> list[float]:
    """Sigmas of ComfyUI's ModelSamplingFlux (10000 steps) + scheduler "simple". 2.1 always uses mu = 0.69."""
    e = math.exp(mu)
    n = 10000
    return [e / (e + (1.0 / ((n - int(x * n / steps)) / n) - 1.0)) for x in range(steps)] + [0.0]


def parse_sigmas(text: str) -> list[float]:
    """--sigmas: "turbo", or comma-separated values going down from 1.0 to 0.0."""
    if not text:
        return []
    if text.lower() == "turbo":
        return list(TURBO21_SIGMAS)
    sigmas = [float(x) for x in text.replace(" ", "").split(",") if x]
    if len(sigmas) < 2 or any(b >= a for a, b in zip(sigmas, sigmas[1:], strict=False)) or sigmas[-1] < 0:
        raise ValueError("sigmas must be two or more decreasing numbers (e.g. 1.0,0.9,0.5,0.0)")
    return sigmas


def is_21_name(name: str) -> bool:
    """Whether a file name is a Qwen-Image 2.1 one (qwen_image_2.1_..., qwen-image-2.1-..., qwen_image_21_...)."""
    file = re.split(r"[\\/]", name)[-1]
    return bool(re.search(r"qwen[-_ ]?image[-_ ]?(edit[-_ ]?)?v?2[._]?1(?!\d)", file, re.IGNORECASE))


def workflow_is_21(workflow: dict) -> bool:
    """Whether a workflow runs on the 2.1 runtime (a 2.1-only node, a 2.1 model name, or a video: Wan 2.2)."""
    for node in workflow.values():
        if not isinstance(node, dict):
            continue
        if node.get("class_type") in ("TextEncodeQwenImage21", "QwenImage21Cache", "SaveVideo"):
            return True
        inputs = node.get("inputs") or {}
        if any(isinstance(inputs.get(k), str) and is_21_name(inputs[k]) for k in ("unet_name", "ckpt_name")):
            return True
    return False


def render_script_21(p: Edit21Params) -> str:
    """The 2.1 DGL (fn main(image, ..., prompt, negative)). How the ComfyUI nodes map:

    - ImageScaleToTotalPixels(lanczos, megapixels, resolution_steps 32) -> lanczos to the size of area_size(..., 32)
    - TextEncodeQwenImage21 -> the same pixels go to encode_prompt(media=...) and the reference latents.
      The size of image 1 is the output size
    - the VAE is RGBA, so alpha 1 is added to the pixels
    - KSampler(euler, simple) -> flux_simple_sigmas (ComfyUI's formula)
    """
    if not 0 <= p.images <= MAX_REFERENCES_21:
        raise ValueError(f"0 to {MAX_REFERENCES_21} reference images")
    if bool(p.width) != bool(p.height):
        raise ValueError("set both width and height")
    use_negative = p.cfg != 1.0
    sigmas = p.sigmas or flux_simple_sigmas(p.steps, p.shift)
    fast = _bool(p.fast, "fast")
    cache = fast_cache(len(sigmas) - 1, p.eta) if fast else ""
    schedule = fast_schedule(len(sigmas) - 1, p.cfg, p.eta) if fast else ""
    # quantized weights are multiplied as BF16, which the matrix units of the GPU take as it is
    wtype = weight_type("bf16" if fast and p.model.lower().endswith(".gguf") else "",
                        pick_precision(p.precision, p.auto_8bit))
    names = [f"image{i}" if i > 1 else "image" for i in range(1, p.images + 1)]
    if p.save_path:
        main_args = ", ".join(names)
        prompt_lines = f"    prompt = {_q(p.prompt)}\n    negative = {_q(p.negative)}\n"
        finish = f"    saved = image::save({_q(p.save_path)}, pixels)\n    return {{output_path = saved}}"
    else:
        main_args = ", ".join([*names, "prompt", "negative"])
        prompt_lines = ""
        finish = '    return image::encode(pixels, format = "png")'
    tiling_arg = vae_tiling(p.vae_tile)
    # Area of the references. With a fixed output size they get the same area (another size shifts the edit a little)
    pixel_count = float(p.width * p.height) if p.width and p.height else p.megapixels * 1048576.0
    encode_tiling = tiling_arg if pixel_count > VAE21_WHOLE_ENCODE else ""
    sources = [n.replace("image", "source") for n in names]
    decode_lines = "".join(f"    {v} = image::to_f32(image::decode({n}, channels = 3), channels = 3)\n"
                           for n, v in zip(names, sources, strict=True))
    scale_lines = "".join(f"    pixels_{i} = scale_total_pixels({v}, {_num(pixel_count)}, 32)\n"
                          for i, v in enumerate(sources, start=1))
    if p.width and p.height:
        size_lines = f"    out_w = {_round32(p.width)}\n    out_h = {_round32(p.height)}\n"
    elif names:
        size_lines = "    out_w = tensor::shape(pixels_1)[0]\n    out_h = tensor::shape(pixels_1)[1]\n"
    else:
        side = _round32(math.sqrt(pixel_count))
        size_lines = f"    out_w = {side}\n    out_h = {side}\n"
    ref_lines = '    encode_rng = make_rng("cpu", seed = seed)\n' if names else ""
    ref_lines += "".join(
        f"    ref_latent{i} = vae_to_dit_latents(vae, vae_encode(vae, image::to_f32(pixels_{i}, channels = 4), "
        f"rng = encode_rng,\n"
        f'                                                  posterior = "mode"{encode_tiling}))\n'
        for i in range(1, len(names) + 1))
    media = ", media = [" + ", ".join(f"pixels_{i}" for i in range(1, len(names) + 1)) + "]" if names else ""
    refs = (", ref_latents = [" + ", ".join(f"ref_latent{i}" for i in range(1, len(names) + 1)) +
            '], ref_index_mode = "increase"') if names else ""
    lora_lines = "".join(
        f'    model_l{i} = apply_lora(model_l{i - 1}, load_lora({_q(lo.path)}),\n'
        f'                            weight = {_num(lo.weight)}, mode = "merge")\n'
        for i, lo in enumerate(p.loras, start=1))
    if use_negative:
        guide_lines = (f"    neg_cond = encode_prompt(text, negative, width = out_w, height = out_h{media})\n"
                       f"    neg = predictor(model, neg_cond{refs})\n"
                       f"    guided = cfg(pos, neg, scale = {_num(p.cfg)}{schedule})\n")
    else:
        guide_lines = "    guided = pos\n"
    helpers = _HELPERS_21 if names else ""
    return f"""# version: 0.0.0
# ArQ: the ComfyUI Qwen-Image-2.1 workflow as DGL. Generated by qwen_edit.py.
# Based on the DGL of stable-diffusion.cpp (MIT).

var {{
    model_path = {_q(p.model)}
    text_path = {_q(p.text_encoder or p.model)}
    vae_path = {_q(p.vae or p.model)}
    seed = {int(p.seed)}
}}

{helpers}fn main({main_args}) {{
{prompt_lines}{decode_lines}{scale_lines}{size_lines}
    model_l0 = load_dit(model_path, family = "qwen_image_2_1", backend = {_q(p.device)},
                        params_backend = {_q(p.params_backend)}, attn_type = {_q(p.attention)}{wtype})
{lora_lines}    model = model_l{len(p.loras)}
    text = load_text_encoder(text_path, family = "qwen_image_2_1", backend = {_q(p.device)},
                             params_backend = {_q(p.params_backend)})
    vae = load_vae(vae_path, family = "qwen_image_2_1", backend = {_q(p.device)},
                   params_backend = {_q(p.params_backend)})

{ref_lines}    positive = encode_prompt(text, prompt, width = out_w, height = out_h{media})
    pos = predictor(model, positive{refs})
{guide_lines}
    base = tensor::zeros(latent_shape(vae, width = out_w, height = out_h))
    sigmas = tensor::vector([{", ".join(_num(x) for x in sigmas)}])
    rng = make_rng("cpu", seed = seed)
    start = add_noise(guided, base, tensor::randn_like(base, rng = rng), sigma = sigmas[0])
    latent = sample(start, sigmas, predict = guided, rng = rng, method = {_q(p.sampler)}, eta = {_num(p.eta)}{cache})
    pixels = vae_decode(vae, dit_to_vae_latents(vae, latent){tiling_arg})
{finish}
}}
"""


# Functions at the top of the 2.1 DGL (the same as helper_functions in the 2.1 arq_workflow.hpp)
_HELPERS_21 = """fn sqrt_step(estimate, index, value) {
    return (estimate + value / estimate) / 2
}

fn positive_sqrt(value) {
    return fold(tensor::to_list(tensor::arange(0, 40)), value + 1.0, process = sqrt_step, value = value)
}

# [width, height] scaled to an area (in pixels), ratio kept, rounded to factor (ComfyUI's round(w * scale / f) * f)
fn area_size(width, height, area, factor) {
    scale = positive_sqrt(area / (width * height * 1.0))
    return [math::round(width * scale / factor) * factor, math::round(height * scale / factor) * factor]
}

fn resize(pixels, size) {
    out = tensor::interpolate(pixels, size = size, mode = "lanczos", antialias = true)
    return tensor::clamp(out, min = 0.0, max = 1.0)
}

# ImageScaleToTotalPixels (lanczos)
fn scale_total_pixels(pixels, area, factor) {
    shape = tensor::shape(pixels)
    return resize(pixels, area_size(shape[0], shape[1], area, factor))
}

# Round the sides to multiples of 32 (one latent patch)
fn fit_32(pixels) {
    shape = tensor::shape(pixels)
    w = math::max(1, math::round(shape[0] / 32.0)) * 32
    h = math::max(1, math::round(shape[1] / 32.0)) * 32
    return resize(pixels, [w, h])
}

"""


def _round32(value: float) -> int:
    return max(32, math.floor(value / 32 + 0.5) * 32)


def run_21(server: str, images: list[bytes], params: Edit21Params, poll: float = 1.0, log=print) -> tuple[bytes, dict]:
    """Send a job to the 2.1 runtime and wait for it."""
    params.images = len(images)
    inputs: dict = {f"image{i}" if i > 1 else "image": {"type": "bytes", "value": base64.b64encode(b).decode()}
                    for i, b in enumerate(images, start=1)}
    inputs["prompt"] = {"type": "string", "value": params.prompt}
    inputs["negative"] = {"type": "string", "value": params.negative}
    job = _request(server.rstrip("/") + "/sdcpp/v1/dgl/jobs", {"source": render_script_21(params), "inputs": inputs})
    return wait_job(server, job, poll, log)


def _request(url: str, body: dict | None = None, timeout: float = 60) -> dict:
    data = json.dumps(body).encode() if body is not None else None
    req = urllib.request.Request(url, data=data, headers={"Content-Type": "application/json"} if data else {})
    with urllib.request.urlopen(req, timeout=timeout) as r:
        return json.loads(r.read())


def run(server: str, image: bytes, params: EditParams, poll: float = 1.0, log=print) -> tuple[bytes, dict]:
    """Send a job, wait for it, and return the PNG bytes and the job status."""
    source = render_script(params)
    body = {"source": source, "inputs": {
        "image": {"type": "bytes", "value": base64.b64encode(image).decode()},
        "prompt": {"type": "string", "value": params.prompt},
        "negative": {"type": "string", "value": params.negative},
    }}
    job = _request(server.rstrip("/") + "/sdcpp/v1/dgl/jobs", body)
    return wait_job(server, job, poll, log)


def workflow_request(workflow: dict, images: dict[str, bytes] | None = None, values: dict | None = None,
                     options: dict | None = None, dry_run: bool = False) -> dict:
    """Body of POST /arq/v1/workflow. The server (arq_workflow.hpp) reads the workflow; this only packs it."""
    body: dict = {"workflow": workflow,
                  "images": {k: base64.b64encode(v).decode() for k, v in (images or {}).items()}}
    if values:
        body["values"] = values
    if options:
        body["options"] = options
    if dry_run:
        body["dry_run"] = True
    return body


def _post_json(url: str, body: dict, timeout: float = 120) -> dict:
    """Also reads the body of a 400 (why it was refused)."""
    req = urllib.request.Request(url, data=json.dumps(body).encode(), headers={"Content-Type": "application/json"})
    try:
        with urllib.request.urlopen(req, timeout=timeout) as r:
            return json.loads(r.read())
    except urllib.error.HTTPError as e:
        try:
            detail = json.loads(e.read())
        except ValueError:
            detail = {"error": str(e)}
        raise WorkflowRejected(e.code, detail) from None


class WorkflowRejected(RuntimeError):
    """The server refused the workflow (400 etc.). detail has problems (node id, class_type, title, reason)."""

    def __init__(self, status: int, detail: dict):
        super().__init__(f"HTTP {status}: {detail.get('error')}")
        self.status = status
        self.detail = detail


def run_workflow(server: str, workflow: dict, images: dict[str, bytes] | None = None, values: dict | None = None,
                 options: dict | None = None, dry_run: bool = False, poll: float = 1.0,
                 log=print) -> tuple[bytes | None, dict]:
    """Send a workflow. Returns (None, what was built) with dry_run, else (PNG or video, job status)."""
    body = workflow_request(workflow, images, values, options, dry_run)
    res = _post_json(server.rstrip("/") + "/arq/v1/workflow", body)
    if dry_run:
        return None, res
    for w in res.get("warnings") or []:
        if log:
            log(f"[warning] {w}")
    return wait_job(server, res, poll, log)


def wait_job(server: str, job: dict, poll: float = 1.0, log=print) -> tuple[bytes, dict]:
    """Wait for the job and return the bytes of the PNG (or of the video) and the job status."""
    poll_url = job.get("poll_url") or f"/sdcpp/v1/jobs/{job['id']}"
    if poll_url.startswith("/"):
        poll_url = server.rstrip("/") + poll_url
    last = None
    while True:
        st = _request(poll_url)
        status = st.get("status")
        prog = st.get("progress")
        if prog != last and log:
            log(f"[{status}] {json.dumps(prog, ensure_ascii=False)}")
            last = prog
        if status in ("completed", "failed", "cancelled"):
            break
        time.sleep(poll)
    if status != "completed":
        raise RuntimeError(f"job {status}: {json.dumps(st.get('error'), ensure_ascii=False)}")
    media = result_media(st)
    if "b64_json" not in media:
        raise RuntimeError(f"no image came back: {json.dumps(st.get('result'), ensure_ascii=False)[:500]}")
    return base64.b64decode(media["b64_json"]), st


def result_media(st: dict) -> dict:
    """What a job made: the video if there is one (its first frame comes along as a PNG), else the image."""
    media = (st.get("result") or {}).get("media") or [{}]
    return next((m for m in media if str(m.get("mime_type", "")).startswith("video/")), media[0])


def out_path(out: str, st: dict) -> str:
    """--out with the ending of the video: the server picks the container (MP4, or AVI where it cannot encode one)."""
    kind = str(result_media(st).get("mime_type", ""))
    if not kind.startswith("video/"):
        return out
    ending = {"video/mp4": ".mp4", "video/webm": ".webm"}.get(kind, ".avi")
    return out if out.lower().endswith(ending) else os.path.splitext(out)[0] + ending


def _pick_server(a: argparse.Namespace, runtime: str) -> str:
    """Where to send: --server if given, else the default of the runtime."""
    return a.server or (a.server21 if runtime == "21" else SERVER_DEFAULT)


def _workflow_main(a: argparse.Namespace) -> int:
    """--workflow: only sends the workflow, the inputs and the options (knows nothing about nodes)."""
    with open(a.workflow, encoding="utf-8") as f:
        workflow = json.load(f)
    images: dict[str, bytes] = {}
    for key, path in [("image", a.image), ("image2", a.image2), ("image3", a.image3), ("mask", a.mask)]:
        if path:
            with open(path, "rb") as f:
                images[key] = f.read()
    for spec in a.input:
        key, sep, path = spec.partition("=")
        if not sep:
            raise SystemExit(f"--input must be KEY=PATH: {spec}")
        with open(path, "rb") as f:
            images[key] = f.read()
    runtime = a.runtime if a.runtime != "auto" else ("21" if workflow_is_21(workflow) else "25xx")
    server = _pick_server(a, runtime)
    values = json.loads(a.values) if a.values else {}
    for key in ("prompt", "negative", "seed", "steps", "cfg"):
        if getattr(a, key) is not None:
            values[key] = getattr(a, key)
    options = {"ref_megapixels": a.ref_megapixels, "multi_gpu": a.multi_gpu,
               "device": a.device, "device2": a.device2, "params_backend": a.params_backend, "attention": a.attention}
    if a.vae_tile is not None:
        options["vae_tile"] = a.vae_tile
    if a.fast:
        options["fast"] = True
    if a.precision or a.auto_8bit:
        options["precision"] = pick_precision(a.precision, a.auto_8bit)
    t0 = time.time()
    try:
        png, st = run_workflow(server, workflow, images, values, options, dry_run=a.dry_run)
    except WorkflowRejected as e:
        print(json.dumps(e.detail, ensure_ascii=False, indent=1), file=sys.stderr)
        return 1
    if a.dry_run:
        if a.print_script:
            print(st.get("source", ""), end="")
        else:
            print(json.dumps(st, ensure_ascii=False, indent=1))
        return 0
    a.out = out_path(a.out, st)
    _finish(a, png, st, t0)
    return 0


def _parse_loras(specs: list[str]) -> list[Lora]:
    loras = []
    for spec in specs:
        path, _, w = spec.rpartition("=") if "=" in spec else (spec, "", "")
        loras.append(Lora(path, float(w) if w else 1.0))
    return loras


def _main_21(a: argparse.Namespace) -> int:
    """Send to the 2.1 runtime. Values not given use the defaults of the 2.1 workflow."""
    names = [n for n, v in (("--ref-timestep-zero", a.ref_timestep_zero), ("--cfg-norm", a.cfg_norm is not None),
                            ("--device2", a.device2), ("--multi-gpu", a.multi_gpu != "none"),
                            ("--mask", a.mask)) if v]
    if names:
        raise SystemExit(f"not available for 2.1: {' '.join(names)} (for a mask use --workflow)")
    d = Edit21Params()
    pick = {"prompt": a.prompt, "negative": a.negative, "steps": a.steps, "cfg": a.cfg, "seed": a.seed,
            "width": a.width, "height": a.height, "shift": a.shift, "eta": a.eta, "sampler": a.sampler,
            "model": a.model, "text_encoder": a.text_encoder, "vae": a.vae, "vae_tile": a.vae_tile}
    for key, value in pick.items():
        if value is not None:
            setattr(d, key, value)
    d.megapixels = a.megapixels
    d.fast, d.precision, d.auto_8bit = a.fast, a.precision, a.auto_8bit
    d.loras = _parse_loras(a.lora)
    d.device, d.params_backend, d.attention, d.save_path = a.device, a.params_backend, a.attention, a.save_path
    try:
        d.sigmas = parse_sigmas(a.sigmas)
    except ValueError as e:
        raise SystemExit(str(e)) from None
    paths = [path for path in (a.image, a.image2, a.image3) if path]
    paths += [spec.partition("=")[2] or spec for spec in a.input]
    d.images = len(paths) or (0 if d.width and d.height else 1 if a.print_script else 0)
    if a.print_script:
        print(render_script_21(d))
        return 0
    images = []
    for path in paths:
        with open(path, "rb") as f:
            images.append(f.read())
    t0 = time.time()
    png, st = run_21(_pick_server(a, "21"), images, d)
    _finish(a, png, st, t0)
    return 0


def _report(a: argparse.Namespace, st: dict, t0: float) -> None:
    report = {"out": a.out, "seconds": round(time.time() - t0, 2), "job": st.get("id"), "timings": st.get("timings")}
    weights = (st.get("result") or {}).get("weights")
    if weights:  # the precision the server held the weights in, and why
        report["weights"] = weights
    print(json.dumps(report, ensure_ascii=False))


def _finish(a: argparse.Namespace, png: bytes, st: dict, t0: float) -> None:
    with open(a.out, "wb") as f:
        f.write(png)
    _report(a, st, t0)


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--runtime", default="auto", choices=["auto", "25xx", "21"],
                    help="which runtime to send to (auto: by the model name or the workflow)")
    ap.add_argument("--server", default="", help=f"server URL (default {SERVER_DEFAULT} for 25xx, --server21 for 2.1)")
    ap.add_argument("--server21", default=SERVER21_DEFAULT, help=f"URL of the 2.1 runtime (default {SERVER21_DEFAULT})")
    ap.add_argument("--image")
    ap.add_argument("--out", default="out.png")
    ap.add_argument("--prompt", default=None, help="(default empty) with --workflow it overrides only when given")
    ap.add_argument("--negative", default=None, help="(default: the negative prompt of the workflow)")
    ap.add_argument("--steps", type=int, default=None, help="(default 8; 25 for 2.1)")
    ap.add_argument("--cfg", type=float, default=None, help="(default 1.0)")
    ap.add_argument("--seed", type=int, default=None, help="(default 0)")
    ap.add_argument("--megapixels", type=float, default=1.0)
    ap.add_argument("--width", type=int)
    ap.add_argument("--height", type=int)
    ap.add_argument("--shift", type=float, default=None, help="(default 3.0; mu 0.69 for 2.1)")
    ap.add_argument("--eta", type=float, default=None, help="(default 0.5; 0 for 2.1)")
    ap.add_argument("--sampler", default=None, help="(default res4lyf_euler; euler for 2.1)")
    ap.add_argument("--sigmas", default="", help="2.1 only: turbo (the official 8 steps) or values like 1.0,...,0.0")
    ap.add_argument("--cfg-norm", type=float, default=None, help="(default 1.0; 25xx only)")
    ap.add_argument("--model", default=None,
                    help="diffusion model (default: ARQ_AIO_MODEL; with --runtime 21 qwen_image_2.1_bf16)")
    ap.add_argument("--text-encoder", default=None, help="(empty string: the same file as the model)")
    ap.add_argument("--vae", default=None, help="(empty string: the same file as the model)")
    ap.add_argument("--lora", action="append", default=[], help="PATH or PATH=WEIGHT (repeatable)")
    ap.add_argument("--ref-timestep-zero", action="store_true")
    ap.add_argument("--device", default="SYCL0")
    ap.add_argument("--device2", default="")
    ap.add_argument("--multi-gpu", default="none", choices=["none", "layer", "cfg"])
    ap.add_argument("--params-backend", default="cpu")
    ap.add_argument("--attention", default="flash", choices=["auto", "flash", "off"])
    ap.add_argument("--ref-megapixels", type=float, default=1.0, help="area of the reference latent (workflow: 1.0)")
    ap.add_argument("--vae-tile", type=int, default=None,
                    help="VAE tile (pixels; 0 = no tiles; default 512, and larger pieces with --fast for 25xx)")
    ap.add_argument("--fast", action="store_true",
                    help="fast mode: some steps are estimated from the ones before (the image changes a little)")
    ap.add_argument("--precision", default="", choices=PRECISIONS,
                    help="of the weights: 16bit (default) as in the file, auto: 8bit when memory is short, "
                         "8bit / 5bit / 4bit: always that small (less memory; the image changes more)")
    ap.add_argument("--auto-8bit", action="store_true", help="the same as --precision auto")
    ap.add_argument("--print-script", action="store_true")
    ap.add_argument("--save-path", default="", help="with --print-script: path to save the image to (for sd-cli)")
    ap.add_argument("--workflow", help="a ComfyUI workflow in API format (sd-server reads it as it is)")
    ap.add_argument("--image2")
    ap.add_argument("--image3")
    ap.add_argument("--mask")
    ap.add_argument("--input", action="append", default=[],
                    help="image for --workflow: KEY=PATH (KEY is a LoadImage id or file name)")
    ap.add_argument("--values", default="",
                    help="JSON of values to override with --workflow (prompt, negative, seed, steps, cfg, denoise; "
                         "for a video also width, height, frames, fps)")
    ap.add_argument("--dry-run", action="store_true",
                    help="do not run --workflow, print what was built (with --print-script only the DGL)")
    a = ap.parse_args(argv)
    if a.workflow:
        return _workflow_main(a)
    if a.runtime == "21" or (a.runtime == "auto" and a.model and is_21_name(a.model)):
        return _main_21(a)
    if a.sigmas:
        ap.error("--sigmas is only for 2.1 (--runtime 21)")

    def value(x, default):
        return default if x is None else x

    p = EditParams(prompt=value(a.prompt, ""), negative=value(a.negative, NEGATIVE_DEFAULT),
                   steps=value(a.steps, 8), cfg=value(a.cfg, 1.0), seed=value(a.seed, 0),
                   megapixels=a.megapixels, width=a.width, height=a.height, shift=value(a.shift, 3.0),
                   eta=value(a.eta, 0.5), sampler=value(a.sampler, "res4lyf_euler"), cfg_norm=value(a.cfg_norm, 1.0),
                   model=value(a.model, AIO_DEFAULT), text_encoder=value(a.text_encoder, ""), vae=value(a.vae, ""),
                   loras=_parse_loras(a.lora), ref_timestep_zero=a.ref_timestep_zero, device=a.device,
                   device2=a.device2, multi_gpu=a.multi_gpu, params_backend=a.params_backend, attention=a.attention,
                   vae_tile=a.vae_tile, ref_megapixels=a.ref_megapixels,
                   save_path=a.save_path, fast=a.fast, precision=a.precision, auto_8bit=a.auto_8bit)
    if a.print_script:
        print(render_script(p))
        return 0
    if not a.image:
        ap.error("--image is required")
    with open(a.image, "rb") as f:
        img = f.read()
    t0 = time.time()
    png, st = run(_pick_server(a, "25xx"), img, p)
    _finish(a, png, st, t0)
    return 0


if __name__ == "__main__":
    sys.exit(main())
