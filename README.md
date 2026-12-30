# ArQ

Intel Arc engine for Qwen-Image image generation and editing (25xx and 2.1) and Wan 2.2 videos, with a Windows app.

ArQ runs the Qwen-Image models on an Intel Arc GPU through SYCL (oneAPI). It is built from
[stable-diffusion.cpp](https://github.com/leejet/stable-diffusion.cpp) and ggml with ArQ's own patches.
It makes pictures from text (Qwen-Image-2512, Qwen-Image 2.1) and edits pictures (Qwen-Image-Edit-2509 / 2511,
Qwen-Image 2.1). Since v1.14.0 it also makes short [videos](#videos) from text or from a picture (Wan 2.2).
The weights are used as they are, in the same files and the same precision as the ComfyUI templates
(FP8 stays FP8; ArQ adds no quantization).

Since v1.0.0 ArQ has two engines side by side, because Qwen-Image 2.1 is built differently from the older models:

| Engine | Models | Built from |
|---|---|---|
| `sd-server.exe` | Qwen-Image-2512, Qwen-Image-Edit-2509 / 2511 and the Qwen-Rapid-AIO checkpoints | stable-diffusion.cpp `571e42f` |
| `sd-server-qwen21.exe` | Qwen-Image 2.1 and models with the same structure: fine-tunes, turbo versions, all-in-one files, LoRAs. Wan 2.2 videos | stable-diffusion.cpp `43c763e` |

ArQ UI and `qwen_edit.py` choose the engine from the model. `RUNTIMES.json` in the zips records the exact commits and patches.

This repository has the source of ArQ: the patches to stable-diffusion.cpp and ggml, the Python client,
the Windows build scripts and the Windows app. Ready-to-run builds are on
[Releases](https://github.com/udn-tech/ArQ/releases). To build it yourself, see
[Build from source](#build-from-source).

## Downloads

Each release has two zip files, each with a `.sha256` file next to it.

| File | What it is |
|---|---|
| `ArQ-UI-v<version>-windows-x64.zip` | **ArQ UI**, the Windows app. The engine is inside. Start here. |
| `ArQ-v<version>-windows-x64-sycl.zip` | The engines only (`sd-server.exe`, `sd-server-qwen21.exe`, the matching `sd-cli` programs and the runtime DLLs), for use from other apps. |

Check a download (PowerShell):

```powershell
Get-FileHash .\ArQ-UI-v<version>-windows-x64.zip -Algorithm SHA256
```

The hash must match the one in the `.sha256` file.

## Requirements

- Windows 11 x64
- An Intel Arc GPU (tested on Intel Arc Pro B50, 16 GB) and a recent Intel GPU driver.
  The driver provides Level Zero, which ArQ uses. Other GPUs are not supported.
- RAM: 48 GB or more. The model weights (about 28 GB for the edit AIO or for Qwen-Image-2512, 30 GB for Qwen-Image 2.1) stay in RAM.
  ArQ UI sets the RAM limit each time it starts the engine: the memory free at that moment, less 2 GB the engine
  uses outside the limit. The engine then reads the weights of the open tab's models up to that limit right away
  and keeps that memory.
  Less RAM also works: weights that do not fit are read from disk again, which is slower. The BF16 edit model
  (`qwen_image_edit_2511_bf16.safetensors`, 47 GB with its text encoder and VAE) runs its steps at full speed with about 28 GB free.
  A video with Wan 2.2 14B needs about 30 GB free: the two models take turns, 14 GB each.
- You do not need Python, oneAPI, Visual Studio or .NET. The zips contain the runtimes they need.

## Speed

![Time to edit one image at 1024x1024, first and second run. RTX 5080 with ComfyUI: 2.1 44.3 s and 23.1 s, 25xx 41.2 s and 18.9 s. Arc Pro B50 with ArQ: 2.1 84.2 s and 61.0 s, 25xx 65.5 s and 39.3 s. Arc Pro B50 with ComfyUI: 25xx 103.1 s, second run not measured (crashed).](docs/edit-time.svg)

- **1st run**: the first edit right after the server starts, with the weights read from the disk.
- **2nd run**: the next edit with another prompt, while the server keeps running.
- **Steps**: Qwen-Image 2.1 (BF16) runs 25 steps, 25xx (an AIO checkpoint) 8 steps. Both at CFG 1, no LoRA, fast mode off.
- The time is for the whole edit, until the picture is saved. In parentheses: one step, on average from the second step on.
- 25xx in ComfyUI on the Arc Pro B50 crashed in the 2nd run, so there is no time for it.

Measured once each with the engine of ArQ v1.8.0 and ComfyUI 0.50.0. The RTX 5080 is here for comparison only; ArQ does not run on it.

## Models

**The model weights are not included. Download them yourself** and follow each model's license.
ArQ reads `.safetensors` files with the names that the Comfy-Org (ComfyUI) templates use:

| Role | Example file | StabilityMatrix folder | ComfyUI folder |
|---|---|---|---|
| Text to image | `qwen_image_2512_fp8_e4m3fn.safetensors` | `DiffusionModels` | `diffusion_models` |
| Edit | `qwen_image_edit_2511_fp8mixed.safetensors` (the BF16 file and 2509 also work) | `DiffusionModels` | `diffusion_models` |
| Text encoder | `qwen_2.5_vl_7b_fp8_scaled.safetensors` | `TextEncoders` | `text_encoders` |
| VAE | `qwen_image_vae.safetensors` | `VAE` | `vae` |
| Qwen-Image 2.1 (text to image and edit) | `qwen_image_2.1_bf16.safetensors`, or a `.gguf` file | `DiffusionModels` | `diffusion_models` |
| Text encoder for 2.1 | `qwen3vl_8b_bf16.safetensors` | `TextEncoders` | `text_encoders` |
| VAE for 2.1 | `qwen_image_2.1_vae_bf16.safetensors` | `VAE` | `vae` |
| LoRA (optional) | a LoRA made for the same generation (25xx or 2.1) | `Lora` | `loras` |

All-in-one edit checkpoints (Qwen-Rapid-AIO) in `StableDiffusion` / `checkpoints` also work. ArQ UI reads the version in the
file name: after v11 (up to the current v23) it uses the settings the author gives, `euler_ancestral` / `beta` at CFG 1, starting at
4 steps. v11 and older, and files without a version in the name, keep the earlier settings. So keep the version in the name.
Models derived from Qwen-Image 2.1 work when their structure is unchanged; ArQ tells them apart by the file itself, not by its name.
GGUF files work for the 2.1 main model only. Other model families (SD 1.5, Flux, Z-Image) are not supported.
The files for videos are listed under [Videos](#videos).

## Install and use ArQ UI

1. Unzip `ArQ-UI-v<version>-windows-x64.zip` anywhere and double-click `ArQ-UI.exe` in the folder `ArQ-UI`.
   You can move or rename that folder.
   The app starts the bundled engine on `127.0.0.1` only.
2. Click "Browse…" next to "Model folder" and choose your StabilityMatrix `Data\Models` folder
   or your ComfyUI `models` folder. Missing files are listed with their names and folders.
   The app only reads this folder; it never downloads, moves or deletes models.
3. Choose a tab:
   - **Text to image**: write a prompt and pick a size.
   - **Edit**: choose a source picture, write what to change, and pick the long side (512–1536).
   - **Video**: write a prompt, or choose a picture that should start to move, or both. See [Videos](#videos).

   The tabs for pictures both list Qwen-Image 2.1. When you change between 25xx and 2.1, the app stops its engine and starts the other one
   (one engine at a time).
   Below the prompt there is a box for a **negative prompt**: what should not be in the picture. See [Negative prompt](#negative-prompt).
4. Add LoRAs, set the steps, the number of images and the seed (empty for random), then click "Generate".
   Pictures are saved as PNG in the output folder.
   They also stand in the column at the right side of the window, the newest at the bottom.
   Click a picture to see it larger; for an edit you can show the result only, the source and the result side by side,
   or both under a divider you drag. The left and right keys, or the round arrow that comes up when the mouse is near
   a side, go to the picture made before or after it. Photos taken upright on a phone or camera (EXIF orientation) are turned upright
   before they are sent to the engine.
   **Fast mode (the image changes a little)** is a check box under the tabs, off at first. See [Fast mode](#fast-mode).
   **Weight precision** next to it is 16-bit at first; 8-bit, 5-bit and 4-bit need less memory. See
   [Weight precision](#weight-precision).
5. Optional: on the **API and MCP** tab, open an HTTP API and an MCP server so that other apps and AI agents
   can make pictures while ArQ UI is open. Requests from other PCs need the key shown in the window.

The window speaks English and Japanese.

### Where ArQ UI keeps its files

Everything ArQ UI writes, apart from the pictures you make, is in the folder `data` next to `ArQ-UI.exe` (since v1.13.0):
the settings (`settings.json`), the logs (the engine's log takes at most 10 MB) and the caches of the engine and of the Intel driver.

- **To uninstall**, close ArQ UI and delete its folder. Your pictures stay in the output folder.
- `data\settings.json` contains the key of the API. Do not share it.
- Up to v1.12.2 the settings were in `%LOCALAPPDATA%\ArQ-UI`. The first start takes them over and deletes the files ArQ UI made there.
- The caches are made again once, so the first pictures after that take a little longer. Up to v1.13.0 the engine kept one of them in
  `%LOCALAPPDATA%\ArQ\mod-cache`. ArQ UI deletes the files the engine made there, and the folders when they are empty (since v1.13.1).
- If ArQ UI cannot write to its folder (in the Program Files folder of Windows, for example), the window says so. You can still make pictures, but settings,
  logs and caches are not kept.

### Update ArQ UI

ArQ UI can update itself. The version is shown under "This PC", next to **Check for updates**.

1. Click **Check for updates**. ArQ UI asks GitHub for the newest release and says whether there is a newer version.
   Nothing is downloaded yet.
2. Click **Update**. ArQ UI downloads `ArQ-UI-v<version>-windows-x64.zip`, checks it against its `.sha256`, closes,
   replaces its files and opens again. You can make images during the download, and cancel it. If images are still being
   made when the download is ready, the update waits for them.

- ArQ UI contacts GitHub only when you click one of these two buttons. There is no automatic check, and nothing about you or your PC is
  added to the request.
- The folder `data` (settings, logs, caches), images and files that are not in the zip stay as they are. The folder of ArQ UI keeps its name, also one you gave it.
- If the check or the download fails, or the sha256 does not match, nothing is changed and the window says why.
  If a file cannot be replaced or the new version does not start, the files of the version before are put back and that version opens.
- The folder of ArQ UI must be writable. While it updates, the new and the old files are in `.arq-update` in that folder; ArQ UI
  deletes it afterwards.
- **From v1.12.1 or earlier, update once by hand**: unzip the new zip and use its `ArQ-UI` folder. Your settings are kept.
  (From v1.13.0 on, copy the folder `data` too when you unzip a version by hand into another folder.)
  Since v1.12.2 the folder in the zip is `ArQ-UI`, without the version. The **Update** button of v1.10.0 to v1.12.1 does not know that name:
  it says that the zip could not be read and leaves your version as it is. Versions before v1.10.0 do not have the button.

## Videos

Since v1.14.0. ArQ makes videos of 2 to 5 seconds, without sound, with Wan 2.2: from a prompt, or from a
picture that starts to move.

In ArQ UI, open the **Video** tab, write a prompt or choose a start image, and click "Generate". One of the two is enough. The tab shows
the model, the length (2, 3 or 5 seconds), the shape, the size and about how many minutes the video takes. With a start image the video has the shape of the image.
A negative prompt, the number of videos and the seed are under "More settings". The finished video is saved as an MP4 (H.264) in the output
folder and stands in the column at the right side; click it to play it in the app.

The steps, CFG, shift and frames a second are those of ComfyUI's official Wan 2.2 workflows:

| Model | Steps | CFG | Frames a second | Size "standard" (wide) | Size "small" (wide) |
|---|---|---|---|---|---|
| 14B with the 4-step LoRAs (at first) | 4 | 1 | 16 | 832 x 480 | 640 x 368 |
| 14B | 20 | 3.5 | 16 | 832 x 480 | 640 x 368 |
| 5B | 20 | 5 | 24 | 1280 x 704 | 832 x 480 |

Time for one video from text, 5 seconds long, on a PC with 64 GB of RAM (measured with v1.17.0; v1.17.1 fixes a bug and is as fast):

![Time to make one video of 5 seconds from text, first and second run. 14B, 4 steps at 832×480, 81 frames: Arc Pro B50 with ArQ, fast mode off 281 s and 249 s; Arc Pro B50 with ArQ, fast mode on 222 s and 192 s; RTX 5080 with ComfyUI 73 s and 56 s. 14B, 20 steps at 832×480, 81 frames: Arc Pro B50 with ArQ, fast mode off 2013 s and 1991 s; Arc Pro B50 with ArQ, fast mode on 1011 s and 993 s; RTX 5080 with ComfyUI 491 s and 476 s. 5B, 20 steps at 1280×704, 121 frames: Arc Pro B50 with ArQ, fast mode off 763 s and 748 s; Arc Pro B50 with ArQ, fast mode on 410 s and 395 s; RTX 5080 with ComfyUI 236 s and 226 s.](docs/video-time.svg)

| Time on an Arc Pro B50 | Fast mode off: 1st run | 2nd run | Fast mode on: 1st run | 2nd run |
|---|---|---|---|---|
| 14B, 4 steps (832×480, 81 frames) | 4.7 min (281 s) | 4.2 min (249 s) | 3.7 min (222 s) | 3.2 min (192 s) |
| 14B, 20 steps (832×480, 81 frames) | 33.5 min (2013 s) | 33.2 min (1991 s) | 16.9 min (1011 s) | 16.5 min (993 s) |
| 5B, 20 steps (1280×704, 121 frames) | 12.7 min (763 s) | 12.5 min (748 s) | 6.8 min (410 s) | 6.6 min (395 s) |

- **1st run**: the first video right after the start, with the weights read from the disk. **2nd run**: the next video with another prompt, while ArQ keeps running.
- The time is for the whole video, until the file is saved. With 4 steps, each time is one of 2 to 4 runs, which were within 1 % of each other; with 20 steps, each time is from one run.
- The RTX 5080 is here for comparison only; ArQ does not run on it. It ran ComfyUI 0.50.0 with the same model files, steps, CFG, size and length.

Other sizes, 1st run on the Arc Pro B50 (the average of two runs):

| Model | Video | Fast mode off | Fast mode on |
|---|---|---|---|
| 14B, 4 steps, from an image | 736 x 560, 81 frames (5 s) | 5.1 min (305 s) | 3.9 min (233 s) |
| 14B, 20 steps, from text | 640 x 368, 49 frames (3 s) | 8.6 min (518 s) | 4.6 min (279 s) |
| 5B, 20 steps, from text | 640 x 352, 33 frames (1.4 s) | 47 s | 34 s |

With fast mode off, v1.17.0 gave the same videos as v1.16.0, with every pixel of every frame equal, in the four cases compared: 14B in 4 steps from text (832 x 480)
and from an image (736 x 560), 14B in 20 steps (832 x 480) and 5B in 20 steps (1280 x 704). Older versions were not compared again.
v1.17.1 was compared with v1.17.0 in the same way, with fast mode off and on: 14B in 4 steps from text (832 x 480) and 5B in 20 steps (1280 x 704) are the same.

**Fixed in v1.17.1**: from v1.15.0 to v1.17.0, now and then a video came out as another, slightly coarse scene, although nothing in the request had changed.
It could happen while the weights were still being read from the disk, so mostly to the first video after the start. If you have such a video, make it again with the same seed.

Shorter and smaller videos are much faster: 2 seconds at the size "small" take 70 seconds with 14B in 4 steps, also right after the start and with fast mode off.

**Fast mode (the video changes a little)** is a check box in the Video tab, off at first (since v1.15.0):

- With 20 steps, 9 of them (5B) or 8 (14B) are left out: they take the result of the step before. The first 6 (5B) or 7 (14B) steps, the last one and
  the first one of the second 14B model are always computed. Since v1.16.0 the last computed steps (2 with 5B, 3 with 14B) also leave out the negative prompt.
- With 4 steps no step is left out, because each one counts too much. The LoRA and the decoding are computed in a shorter way.
- Since v1.17.0, once the scene is settled (after the first step of 4, or after the first 6 or 7 of 20), most layers look only at the nearby frames and at every
  second one of the others, instead of at all of them. This is what shortens the 4-step videos.
- The people, the scene and the motion stay close. Clothes, signs, trees and people in the background can come out differently, and fine hair can look a little softer.

Download the files yourself, from [Comfy-Org/Wan_2.2_ComfyUI_Repackaged](https://huggingface.co/Comfy-Org/Wan_2.2_ComfyUI_Repackaged)
(in the folder `split_files`). The Video tab lists the ones that are missing. You need only those of the model you use:

| For | Files | StabilityMatrix folder | ComfyUI folder |
|---|---|---|---|
| All | `umt5_xxl_fp8_e4m3fn_scaled.safetensors` | `TextEncoders` | `text_encoders` |
| 14B from text | `wan2.2_t2v_high_noise_14B_fp8_scaled.safetensors`, `wan2.2_t2v_low_noise_14B_fp8_scaled.safetensors` | `DiffusionModels` | `diffusion_models` |
| 14B from an image | `wan2.2_i2v_high_noise_14B_fp8_scaled.safetensors`, `wan2.2_i2v_low_noise_14B_fp8_scaled.safetensors` | `DiffusionModels` | `diffusion_models` |
| 14B in 4 steps, from text | `wan2.2_t2v_lightx2v_4steps_lora_v1.1_high_noise.safetensors`, `wan2.2_t2v_lightx2v_4steps_lora_v1.1_low_noise.safetensors` | `Lora` | `loras` |
| 14B in 4 steps, from an image | `wan2.2_i2v_lightx2v_4steps_lora_v1_high_noise.safetensors`, `wan2.2_i2v_lightx2v_4steps_lora_v1_low_noise.safetensors` | `Lora` | `loras` |
| 14B | `wan_2.1_vae.safetensors` | `VAE` | `vae` |
| 5B, from text or an image | `wan2.2_ti2v_5B_fp16.safetensors` | `DiffusionModels` | `diffusion_models` |
| 5B | `wan2.2_vae.safetensors` | `VAE` | `vae` |

ArQ tells the high noise from the low noise model by the file name, so keep the words in the names.
The weights are used in the precision of the files. [Weight precision](#weight-precision) is for pictures only.

| Where | How to make a video |
|---|---|
| HTTP API of ArQ UI | `POST /api/v1/generate` with `"mode": "video"` and `"prompt"`, `"image"` (base64) or both. Optional: `model` (`14b-4steps`, `14b-20steps`, `5b`), `size` (`small`, `standard`), `aspect` (`16:9`, `9:16`, `1:1`), `seconds` (2, 3, 5), `steps`, `count`, `seed`, `negative_prompt`, `fast` |
| MCP of ArQ UI | the tool `generate_video` with the same fields |
| `POST /arq/v1/workflow` of `sd-server-qwen21` | ComfyUI's official Wan 2.2 workflows in API format. `values` also takes `width`, `height`, `frames` and `fps`; `"options": {"fast": true}` is fast mode |
| `qwen_edit.py` | `python qwen_edit.py --workflow official_wan22_5b_t2v.json --prompt "..." --out out.mp4` (add `--image` for a workflow with a start image, `--fast` for fast mode) |

## Negative prompt

Write what should not be in the picture as a list of words, such as `plants, lamp` (not "no plants"). With the box empty, the picture and
the time are the same as without this feature.

Some models run at CFG 1, where a negative prompt has no effect. For these, ArQ UI raises the CFG when you write one, and each step
then computes both prompts, so it takes about twice as long.

| Model | CFG with the box empty | CFG with a negative prompt | One step |
|---|---|---|---|
| Qwen-Image 2.1, 20 steps or more (25 at first) | 1 | 4 | about twice as long |
| Qwen-Image 2.1, 12 to 19 steps | 1 | 2 | about twice as long |
| Qwen-Image 2.1, fewer than 12 steps | 1 | 1.5 | about twice as long |
| Qwen-Image 2.1 Turbo (the model or the LoRA) | 1 | 2 | about twice as long |
| AIO | 1 | 2 | about twice as long |
| 25xx with a Lightning LoRA | 1 | 2 | about twice as long |
| 25xx without one | 4 | 4 | the same |

Time for a whole edit with a negative prompt, no LoRA, 1024x1024. "First" is right after the server starts, with the weights read from
the disk; "second" is the next one with only the seed changed:

| Model | Runs on | Weights | First | Second |
|---|---|---|---|---|
| Qwen-Image 2.1, 25 steps, CFG 4 | ArQ on an Arc Pro B50 | BF16 | 141 s | 111 s |
| | ComfyUI on an RTX 5080 | BF16 | 65 s | 38 s |
| | ComfyUI on an RTX 5080 | GGUF Q8_0 | 71 s | 47 s |
| Qwen-Image-Edit-2511, 20 steps, CFG 4 | ArQ on an Arc Pro B50 | BF16 | 246 s | 212 s |
| | ComfyUI on an RTX 5080 | BF16 | 123 s | 83 s |
| | ComfyUI on an RTX 5080 | GGUF Q4_K_M | 117 s | 92 s |

A negative prompt lowers the chance that something appears; it does not rule it out. With some seeds a part of it stays.

With few steps (AIO, Lightning, Turbo, and 2.1 below 20 steps) the effect is weaker: things get fewer, but some may stay. When something must be
gone, use Qwen-Image 2.1 without Turbo at 20 steps or more, or a 25xx model without the Lightning LoRA.

It works for text to image and for edits, and together with fast mode and every weight precision.

| Where | How to use it |
|---|---|
| ArQ UI | the box under the prompt, one for each tab; it is remembered |
| HTTP API and MCP of ArQ UI | `"negative_prompt": "plants, lamp"` in the request (left out: none) |
| `POST /arq/v1/workflow` | write it in the workflow, with a CFG above 1, or send `"values": {"negative": "plants, lamp", "cfg": 4}` |
| `qwen_edit.py` | `--negative "plants, lamp" --cfg 4` |

## Fast mode

ArQ has two modes. With fast mode off, the default, every step is computed and the image is the same as without this feature.
With fast mode on, some steps are not computed but estimated from the steps before. The same seed then gives the same
composition with small differences in fine detail.

- Steps skipped with Qwen-Image 2.1: 2 of 8, 12 of 25. With 25xx models: 3 of 8 with an AIO checkpoint (2 before v1.15.0), 8 of 20. With fewer than 6 steps nothing is skipped.
  The first and the last steps are always computed. The engine log shows the count.
- With a CFG above 1 (a negative prompt), the steps from 55% on also leave out the negative prompt since v1.16.0. It has done its work by then, and
  these steps take half the time. Not with a sampler that adds new noise at every step, such as the one of the AIO checkpoints, where it saves nothing. In sampling, 1024 x 1024 and CFG 4: a 2.1 edit in 25 steps went from
  57 to 50 s, a 2511 BF16 edit in 20 steps from 98 to 80 s.
- Qwen-Image 2.1 with a quantized `.gguf` model: fast mode also converts the weights to BF16 when it loads them, because the
  matrix units of the GPU take BF16 directly. The file does not change. It needs about 14 GB of RAM for the model instead of 8 GB.
- Images of 25xx models change more than those of 2.1: background shapes, small signs, sometimes the turn of a head.
- Videos have their own check box and their own rule: see [Videos](#videos).

| 1 image on an Arc Pro B50, weights already in RAM | Off | On |
|---|---|---|
| 2.1 edit, 1024 x 1024, 25 steps | 57 s | 31 s |
| 2.1 text to image, 1024 x 1024, 25 steps | 52 s | 29 s |
| 2.1 edit with a Q8_0 GGUF, 8 steps | 77-84 s | 28-30 s |
| 25xx edit (AIO), 1024 x 1024, 8 steps | 39 s | 24 s |
| 25xx text to image (2512), 1024 x 1024, 20 steps, CFG 4 | 79 s | 37 s |

| Where | How to turn it on |
|---|---|
| ArQ UI | the check box; it is remembered |
| HTTP API and MCP of ArQ UI | `"fast": true` in the request (left out: the check box decides) |
| `POST /arq/v1/workflow` | `"options": {"fast": true}` |
| `qwen_edit.py` | `--fast`, or `EditParams(fast=True)` / `Edit21Params(fast=True)` |

## Weight precision

BF16 models are large: a step of Qwen-Image-Edit-2511 uses 25 GB of weights, and one of Qwen-Image 2.1 uses 13 GB. When the free main
memory cannot hold them, a part is read from the disk again at every step and the image takes much longer. ArQ can hold the
weights smaller:

| Precision | How the weights are held |
|---|---|
| Automatic (`auto`) | 16-bit while the free main memory is enough, 8-bit when it is not |
| 16-bit (`16bit`), the default | as they are in the file |
| 8-bit (`8bit`) | always 8-bit (Q8_0), about half the size of BF16 |
| 5-bit (`5bit`) | always 5-bit (Q5_K), about 35% of the size of BF16 |
| 4-bit (`4bit`) | always 4-bit (Q4_K), about 30% of the size of BF16 |

Smaller weights are made while the model is loaded and widened to BF16 on the GPU right before they are multiplied. The model files
are never changed. Weights are never made larger than in the file: a model that is 8-bit already (FP8, GGUF) stays 8-bit with
"16-bit" and "8-bit". It works with or without fast mode.

Measured on an Arc Pro B50 with enough free memory: an edit at 1 MP, CFG 1, no LoRA. "Weights" is what one step needs, "difference" is
the average difference of the image from the 16-bit one with the same seed (of 255 levels):

| Qwen-Image 2.1, 25 steps | Weights | One step | Whole image | Highest VRAM | Difference (2 prompts) |
|---|---|---|---|---|---|
| 16-bit | 13.3 GiB | 2.1 s | 55.6 s | 13.3 GiB | - |
| 8-bit | 7.1 GiB | 2.3 s | 60.4 s | 10.4 GiB | 0.6, 1.2 |
| 5-bit | 4.7 GiB | 2.2 s | 58.5 s | 7.9 GiB | 2.1, 4.9 |
| 4-bit | 3.9 GiB | 2.2 s | 58.3 s | 7.1 GiB | 4.7, 7.1 |

| Qwen-Image-Edit-2511, 20 steps | Weights | One step | Difference |
|---|---|---|---|
| 16-bit | 25.4 GiB | 5.2 s | - |
| 8-bit | 13.5 GiB | 5.2 s | 1.0 |
| 5-bit | 8.8 GiB | 5.0 s | 1.5 |
| 4-bit | 7.2 GiB | 5.0 s | 1.9 |

- Smaller weights are for saving memory, not for speed: with enough memory a step takes about the same time. The first image takes
  longer, because the weights are converted while they are read (2511: 50 s with 16-bit, 57 s with 8-bit, 75 s with 5-bit or 4-bit, 3 steps).
- When memory is short, smaller weights are much faster. With 13 GiB of main memory and 5 GiB of VRAM for weights, the second image of
  2.1 (4 steps) took 75.5 s with 16-bit and 14.4 s with 8-bit; with 18 GiB and 14 GiB, 2511 (3 steps) took 28.6 s and 20.3 s.
  16-bit fits from about 16 GiB (2.1) or 26 GiB (2511) of main memory for weights. VRAM hardly matters here.
- Text to image changes more than an edit. With 4-bit, the words on a sign broke in one of seven test images; with 5-bit none did.
- With a LoRA, 8-bit and smaller weights take longer per step (about 3.4 s for 2.1 and 8 to 9 s for 2511), because the LoRA is
  multiplied separately so that rounding does not weaken it.

| Where | How to choose |
|---|---|
| ArQ UI | the list "Weight precision"; it is remembered. The line below it says what the last image was made with, and why |
| HTTP API and MCP of ArQ UI | `"precision": "4bit"` in the request (left out: the list decides). The answer has `weights` for each image |
| `POST /arq/v1/workflow` | `"options": {"precision": "4bit"}`. The finished job has `result.weights` |
| `qwen_edit.py` | `--precision 4bit`, or `EditParams(precision="4bit")` / `Edit21Params(precision="4bit")` |

`auto_8bit`, the option of v1.7.0, still works: `true` is the same as `"precision": "auto"`.
You can change the precision or the model at any time. The next job releases the weights that are no longer used before it reads the
new ones, so two copies of a model never fill the memory together (since v1.12.1). Going back reads the file again.
The engine log has a line that starts with `ArQ weights:`. "Main memory" here is `--max-ram`, or the free memory when that is less.

## Use the engine only

Unzip `ArQ-v<version>-windows-x64-sycl.zip` and run these in that folder:

```bat
list_devices.bat
set ARQ_MODEL_DIR=<your models folder>
start_server.bat 7861 --max-ram 36 --max-vram "SYCL0=14"
```

For Qwen-Image 2.1, use `start_server21.bat 7862 --max-ram 40 --max-vram "SYCL0=13"` instead. On a 16 GB GPU, run one server at a time.

- `list_devices.bat` shows the GPUs that SYCL sees (for example `SYCL0 = Intel Arc Pro B50`).
- `start_server.bat` starts `sd-server` on `127.0.0.1:7861`. `ARQ_MODEL_DIR` is the StabilityMatrix-style
  models folder (`DiffusionModels`, `TextEncoders`, `VAE`, `Lora`, `StableDiffusion`).
  Set `--max-vram` and `--max-ram` (GB) for your GPU and PC. Keep `--max-ram` at most the free memory less 2 GB.
  Add `--arq-preload <file>` (a JSON file with the body of `/arq/v1/workflow`; only its models are used) to read
  those weights into RAM, up to `--max-ram`, before the first job.
- `sd-server` keeps small precomputed values (at most 512 MB) in the folder `mod-cache` next to its exe (`bin\mod-cache`), so the
  first job after a restart is faster. Deleting the folder is safe. `ARQ_MOD_DISK=0` turns this off; `ARQ_MOD_CACHE_DIR` moves it.
  Up to v1.13.0 it was in `%LOCALAPPDATA%\ArQ\mod-cache`, which you can delete. Where the folder of the exe cannot be written,
  `sd-server` works without this cache on disk.
  (This cache is used by the 25xx engine only. ArQ UI keeps it in its own `data` folder.)
- `POST /arq/v1/workflow` (both engines) takes a ComfyUI workflow in API format (`workflow`), input images as base64
  (`images`) and values to replace (`values`: `prompt`, `negative`, `seed`, `steps`, `cfg`, `denoise`).
  `sd-server` takes KSampler with `euler` or `euler_ancestral` and the `simple` or `beta` scheduler; anything it cannot run
  is refused with the names of the nodes.
  `options` takes values a workflow does not have, such as `"fast": true` ([Fast mode](#fast-mode)) or
  `"precision": "4bit"` ([Weight precision](#weight-precision)).
  It answers with a job to poll. Add `"dry_run": true` to check a workflow without using the GPU.
- `sd-server` has no authentication. Keep it on `127.0.0.1`; do not open it to the network.

## Build from source

ArQ is not a fork. Each engine is a fixed commit of stable-diffusion.cpp plus two patches, built with the Intel oneAPI
SYCL compiler on Windows.

| Path | What it is |
|---|---|
| `patches/0001-sdcpp-qwen-edit-sycl.patch` | The patch to stable-diffusion.cpp at commit `571e42f` (Qwen-Image pipeline, `sd-server` workflow API) |
| `patches/0002-ggml-sycl-fp8-e4m3.patch` | The patch to its ggml submodule (SYCL kernels: FP8 E4M3, fused ops, flash attention) |
| `patches/qwen21/` | The same two patches for the Qwen-Image 2.1 engine (stable-diffusion.cpp `43c763e`) |
| `scripts/` | Windows batch and PowerShell scripts: build, run, package |
| `qwen_edit.py`, `tools/` | Python client and tools (standard library only) |
| `ui/` | ArQ UI, the Windows app (C#, .NET 10, WinForms) |
| `tests/` | Tests that need no GPU (pytest for Python, xUnit for ArQ UI) |

### Requirements

- Windows 11 x64 with an Intel Arc GPU and its driver
- [Intel oneAPI Base Toolkit](https://www.intel.com/content/www/us/en/developer/tools/oneapi/base-toolkit.html)
  2026.0 (DPC++/C++ compiler `icx`, oneMKL, oneDNN), installed in the default folder
- Visual Studio 2022 Build Tools with "Desktop development with C++" (MSVC, CMake and Ninja), installed in the
  default folder
- Git
- For ArQ UI: the .NET 10 SDK

`scripts\env.bat` loads `vcvars64.bat` and oneAPI's `setvars.bat` from their default folders.
Edit it if you installed them elsewhere.

### Build the engine

```bat
git clone https://github.com/udn-tech/ArQ.git
cd ArQ
scripts\build.bat
scripts\build21.bat
scripts\list_devices.bat
```

`scripts\build.bat` clones stable-diffusion.cpp into `sdcpp\`, checks out commit `571e42f`, applies
`patches\0001-…` to it and `patches\0002-…` to `sdcpp\ggml`, and builds with CMake, Ninja and `icx`
(`-DSD_SYCL=ON -DGGML_SYCL_TARGET=INTEL`). It takes about 20 minutes. The programs are in `sdcpp\build\bin\`
(`sd-server.exe`, `sd-cli.exe`). A patch that is already applied is skipped, so after changing a patch, run
`git checkout .` in `sdcpp` and in `sdcpp\ggml` before building again.

`scripts\build21.bat` does the same for the Qwen-Image 2.1 engine: `sdcpp21\`, commit `43c763e`, `patches\qwen21\`.

To start the server from the build, put your models folder in `scripts\local.bat` (read by `env.bat`, not
tracked by git):

```bat
set ARQ_MODEL_DIR=C:\path\to\StabilityMatrix\Data\Models
```

and run `scripts\start_server.bat 7861 --max-ram 36 --max-vram "SYCL0=14"`
(or `scripts\start_server21.bat 7862 --max-ram 40 --max-vram "SYCL0=13"` for 2.1). Then `qwen_edit.py` (Python 3.12+)
sends jobs to it; `python qwen_edit.py --help` lists the options. Set `ARQ_MODEL_DIR` for `qwen_edit.py` too,
so that the default model paths point at the models on the server. Without `--model`, the 25xx client uses
`Qwen-Rapid-AIO-example.safetensors`, which is only an example name: set `ARQ_AIO_MODEL` to your all-in-one checkpoint
(a full path, or a path under `ARQ_MODEL_DIR` such as `StableDiffusion/<file>`).

### Build ArQ UI and the zips

```bat
scripts\package.bat v<version>
scripts\package_ui.bat v<version>
```

`package.bat` needs both builds. It puts the two engines, the runtime DLLs it needs (found with `dumpbin`), the licenses and the
patches into `dist\windows\v<version>\ArQ-v<version>-windows-x64-sycl.zip`. `package_ui.bat` publishes ArQ UI
as one self-contained `ArQ-UI.exe` with the .NET 10 SDK and puts it, with the engine from the first zip, into
`ArQ-UI-v<version>-windows-x64.zip`, in a folder named `ArQ-UI`. Both stop if a file in the zip is not listed in
`scripts\pack\THIRD_PARTY_NOTICES.txt`, or if a file contains the path of your user folder.

### Tests

The tests need no GPU and run on Windows, macOS or Linux:

```sh
uv run ruff check .
uv run pytest -q
uv run python tools/check_dgl.py
cd ui && dotnet test ArQ.UI.Tests
```

Some tests build the workflow reader from the patch with `clang++`; they are skipped when it is missing.
ArQ UI's tests open ports on `127.0.0.1`. The tests of its windows run on Windows only: `cd ui && dotnet test ArQ.UI.WindowTests`.

## License

ArQ is released under the MIT License ([LICENSE](LICENSE)).

The workflows `tests/workflows/official_wan22_*.json` and `official_qwen_image_*.json` are ComfyUI's templates in API format, from
[Comfy-Org/workflow_templates](https://github.com/Comfy-Org/workflow_templates) (MIT License, Copyright (c) 2023-present Comfy Org).

The zips also contain third-party software: stable-diffusion.cpp and ggml (MIT), libraries compiled into them
(MIT, BSD), the Intel oneAPI runtime libraries (Intel redistributable licenses, Apache-2.0),
the Microsoft Visual C++ runtime and the .NET runtime (MIT). `THIRD_PARTY_NOTICES.txt` and the `licenses`
folder inside each zip list every file and its license. None of them requires the release of source code.

Intel, Arc and oneAPI are trademarks of Intel Corporation or its subsidiaries.
ArQ is not affiliated with or endorsed by Intel, the Qwen team or the Wan team.
