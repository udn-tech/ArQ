# ArQ

Intel Arc engine for Qwen-Image image generation and editing (25xx and 2.1), with a Windows app.

ArQ runs the Qwen-Image models on an Intel Arc GPU through SYCL (oneAPI). It is built from
[stable-diffusion.cpp](https://github.com/leejet/stable-diffusion.cpp) and ggml with ArQ's own patches.
It makes pictures from text (Qwen-Image-2512, Qwen-Image 2.1) and edits pictures (Qwen-Image-Edit-2509 / 2511,
Qwen-Image 2.1).
The weights are used as they are, in the same files and the same precision as the ComfyUI templates
(FP8 stays FP8; ArQ adds no quantization).

Since v1.0.0 ArQ has two engines side by side, because Qwen-Image 2.1 is built differently from the older models:

| Engine | Models | Built from |
|---|---|---|
| `sd-server.exe` | Qwen-Image-2512, Qwen-Image-Edit-2509 / 2511 and the Qwen-Rapid-AIO checkpoints | stable-diffusion.cpp `571e42f` |
| `sd-server-qwen21.exe` | Qwen-Image 2.1 and models with the same structure: fine-tunes, turbo versions, all-in-one files, LoRAs | stable-diffusion.cpp `43c763e` |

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
- You do not need Python, oneAPI, Visual Studio or .NET. The zips contain the runtimes they need.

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

## Install and use ArQ UI

1. Unzip `ArQ-UI-v<version>-windows-x64.zip` anywhere and double-click `ArQ-UI.exe`.
   The app starts the bundled engine on `127.0.0.1` only.
2. Click "Browse…" next to "Model folder" and choose your StabilityMatrix `Data\Models` folder
   or your ComfyUI `models` folder. Missing files are listed with their names and folders.
   The app only reads this folder; it never downloads, moves or deletes models.
3. Choose a tab:
   - **Text to image**: write a prompt and pick a size.
   - **Edit**: choose a source picture, write what to change, and pick the long side (512–1536).
   Both tabs list Qwen-Image 2.1. When you change between 25xx and 2.1, the app stops its engine and starts the other one
   (one engine at a time).
4. Add LoRAs, set the steps, the number of images and the seed (empty for random), then click "Generate".
   Pictures are saved as PNG in the output folder.
   Click a picture to see it larger; for an edit you can show the result only, the source and the result side by side,
   or both under a divider you drag. The left and right keys, or the round arrow that comes up when the mouse is near
   a side, go to the picture made before or after it. Photos taken upright on a phone or camera (EXIF orientation) are turned upright
   before they are sent to the engine.
   **Fast mode (the image changes a little)** is a check box under the tabs, off at first. See [Fast mode](#fast-mode).
5. Optional: on the **API and MCP** tab, open an HTTP API and an MCP server so that other apps and AI agents
   can make pictures while ArQ UI is open. Requests from other PCs need the key shown in the window.

The window speaks English and Japanese. Settings are kept in `%LOCALAPPDATA%\ArQ-UI\settings.json`.

## Fast mode

ArQ has two modes. With fast mode off, the default, every step is computed and the image is the same as without this feature.
With fast mode on, some steps are not computed but estimated from the steps before. The same seed then gives the same
composition with small differences in fine detail.

- Steps skipped with Qwen-Image 2.1: 2 of 8, 12 of 25. With 25xx models: 2 of 8, 8 of 20. With fewer than 6 steps nothing is skipped.
  The first and the last steps are always computed. The engine log shows the count.
- Qwen-Image 2.1 with a quantized `.gguf` model: fast mode also converts the weights to BF16 when it loads them, because the
  matrix units of the GPU take BF16 directly. The file does not change. It needs about 14 GB of RAM for the model instead of 8 GB.
- Images of 25xx models change more than those of 2.1: background shapes, small signs, sometimes the turn of a head.

| 1 image on an Arc Pro B50, weights already in RAM | Off | On |
|---|---|---|
| 2.1 edit, 1024 x 1024, 25 steps | 57 s | 31 s |
| 2.1 text to image, 1024 x 1024, 25 steps | 52 s | 29 s |
| 2.1 edit with a Q8_0 GGUF, 8 steps | 77-84 s | 28-30 s |
| 25xx edit (AIO), 1024 x 1024, 8 steps | 38 s | 29 s |
| 25xx text to image (2512), 1328 x 1328, 20 steps, CFG 4 | 149 s | 90 s |

| Where | How to turn it on |
|---|---|
| ArQ UI | the check box; it is remembered |
| HTTP API and MCP of ArQ UI | `"fast": true` in the request (left out: the check box decides) |
| `POST /arq/v1/workflow` | `"options": {"fast": true}` |
| `qwen_edit.py` | `--fast`, or `EditParams(fast=True)` / `Edit21Params(fast=True)` |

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
- `sd-server` keeps small precomputed values (at most 512 MB) in `%LOCALAPPDATA%\ArQ\mod-cache`, so the first job
  after a restart is faster. Deleting the folder is safe. `ARQ_MOD_DISK=0` turns this off; `ARQ_MOD_CACHE_DIR` moves it.
  (This cache is used by the 25xx engine only.)
- `POST /arq/v1/workflow` (both engines) takes a ComfyUI workflow in API format (`workflow`), input images as base64
  (`images`) and values to replace (`values`: `prompt`, `negative`, `seed`, `steps`, `cfg`, `denoise`).
  `sd-server` takes KSampler with `euler` or `euler_ancestral` and the `simple` or `beta` scheduler; anything it cannot run
  is refused with the names of the nodes.
  `options` takes values a workflow does not have, such as `"fast": true` ([Fast mode](#fast-mode)).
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
`ArQ-UI-v<version>-windows-x64.zip`. Both stop if a file in the zip is not listed in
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

The zips also contain third-party software: stable-diffusion.cpp and ggml (MIT), libraries compiled into them
(MIT, BSD), the Intel oneAPI runtime libraries (Intel redistributable licenses, Apache-2.0),
the Microsoft Visual C++ runtime and the .NET runtime (MIT). `THIRD_PARTY_NOTICES.txt` and the `licenses`
folder inside each zip list every file and its license. None of them requires the release of source code.

Intel, Arc and oneAPI are trademarks of Intel Corporation or its subsidiaries.
ArQ is not affiliated with or endorsed by Intel or by the Qwen team.
