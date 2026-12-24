"""Times text to image with Qwen-Image-2512 on an Intel GPU (Windows): ArQ against ComfyUI on torch xpu, 3 runs each.

Usage (on Windows, in the ArQ folder that has scripts\\env.bat):
  python bench\\t2i_bench.py arq --luid LUID     # ArQ's sd-server
  python bench\\t2i_bench.py arqoff --luid LUID  # the same sd-server with all of ArQ's speed switches off
  python bench\\t2i_bench.py xpu --luid LUID     # ComfyUI on torch xpu, with bench\\Qwen-Image-2512-t2i.json
  (--runs N, --steps N and --size N change the runs, steps and image size)

Values of this machine come from arguments or environment variables:
  --luid / ARQ_BENCH_LUID      the end of the LUID of the GPU, as in the instance names of the performance counter
                               "GPU Adapter Memory" (luid_0x00000000_0x000XXXXX)
  ARQ_BENCH_ENGINE             folder of sd-server.exe (default: sdcpp\\build\\bin)
  ARQ_BENCH_COMFYUI            folder of ComfyUI with a torch xpu venv
  ARQ_BENCH_COMFYUI_EXTRA      optional: another ComfyUI whose site-packages and custom nodes are used as well
  ARQ_MODEL_DIR                folder of the weights (for ArQ; ComfyUI uses its own settings)

- Each kind starts its own server on 127.0.0.1:18477, runs everything on the same pid and stops only that server.
- Before each run it waits until no other process uses the GPU (more than 16 MiB dedicated memory or 1% load).
  Other apps are never stopped. During a run, their use of the GPU goes to <run>.foreign every 5 seconds.
- Results go to work\\t2i_bench\\<kind><time>\\: <run>.png (ArQ) or qwen_t2i\\*.webp (ComfyUI), <run>.mem (dedicated
  VRAM every 0.3 s), <run>.txt (progress of ArQ), server.log, summary.json.
- The time per step is the average of steps 2 to N. For ArQ it is the sampling stage (after step 1 to the end) / (N-1).
  For ComfyUI it comes from the elapsed time in tqdm's "n/N [elapsed<" (whole seconds): (t[N] - t[1]) / (N-1).
"""

from __future__ import annotations

import argparse
import json
import os
import re
import socket
import subprocess as s
import sys
import time
import urllib.request as u
from pathlib import Path

sys.stdout.reconfigure(encoding="utf8")

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent                              # the ArQ folder (it has scripts\env.bat)
ENGINE = Path(os.environ.get("ARQ_BENCH_ENGINE") or ROOT / "sdcpp" / "build" / "bin")
COMFYUI = Path(os.environ.get("ARQ_BENCH_COMFYUI") or r"C:\path\to\ComfyUI")
COMFYUI_EXTRA = os.environ.get("ARQ_BENCH_COMFYUI_EXTRA", "").replace("\\", "/").rstrip("/")
MODELS = Path(os.environ.get("ARQ_MODEL_DIR") or r"C:\path\to\StabilityMatrix\Data\Models")
LUID = os.environ.get("ARQ_BENCH_LUID", "")     # the GPU to watch (--luid)
URL = "http://127.0.0.1:18477"

PROMPT = ("A photo of a fluffy orange cat wearing a red knitted wool hat, sitting on a wooden table by a window, "
          "soft morning light.")
SEED = 42

# ArQ's speed switches. They are on by default; arqoff turns all of them off
ARQ_OFF = {
    # sd.cpp (patch 0001)
    "ARQ_SYCL_ROPE": "0", "ARQ_SYCL_ROPE_FUSE": "0", "ARQ_SYCL_RMS_ROPE": "0", "ARQ_FA_F16_Q": "0",
    "ARQ_SYCL_CAST_F32": "0", "ARQ_VAE_CONV2D": "0", "ARQ_SEGMENT_PREFER_MIB": "0",
    # ggml (patch 0002)
    "GGML_SYCL_TRANSFER_QUEUE": "0", "GGML_SYCL_FA_ONEDNN_NOMASK": "0", "GGML_SYCL_FA_ONEDNN_TOKMAJOR": "0",
    "GGML_SYCL_FP8_VEC_CPY": "0", "GGML_SYCL_ARQ_LINEAR": "0", "GGML_SYCL_FP8_MM": "0",
    "GGML_SYCL_ARQ_MODULATE": "0", "GGML_SYCL_ARQ_SCALE_CAST": "0", "GGML_SYCL_ARQ_BF16_CHAIN": "0",
    "GGML_SYCL_ARQ_XCACHE": "0", "GGML_SYCL_ARQ_MSPLIT": "1", "GGML_SYCL_ARQ_FA_SCALE": "0",
    "GGML_SYCL_ARQ_DEFER": "0", "GGML_SYCL_ARQ_CONCAT": "0", "GGML_SYCL_ARQ_CONT_LINEAR": "0",
    "GGML_SYCL_ARQ_GATED": "0", "GGML_SYCL_ARQ_MOD_BF16": "0", "GGML_SYCL_ARQ_FA_BF16": "0",
    "GGML_SYCL_ARQ_FA_ESIMD": "0", "GGML_SYCL_ARQ_LORA": "0", "GGML_SYCL_ARQ_V_DIRECT": "0",
    "GGML_SYCL_ARQ_CONV": "0", "GGML_SYCL_ARQ_VAE_RMS": "0",
}


def ps(cmd: str) -> str:
    return s.check_output(["powershell", "-NoProfile", cmd], text=True).strip()


def foreign(pid: int = 0) -> str:
    """Names of other processes using the GPU (empty if none), except our server, its children and the shell."""
    return ps(r"""$own=@(PIDX,4)+@(Get-CimInstance Win32_Process -Filter 'ParentProcessId=PIDX'|% ProcessId);"""
              r"""(Get-Counter '\GPU Process Memory(*)\Dedicated Usage','\GPU Engine(*)\Utilization Percentage' """
              r"""-MaxSamples 2 -ea 0).CounterSamples|%{if($_.InstanceName -match '^pid_(\d+)_.*LUID_' -and """
              r"""$Matches[1] -notin $own){$p=Get-Process -Id $Matches[1] -ea 0;if($p -and $p.Name -notmatch """
              r"""'^(dwm|csrss|explorer|ShellExperienceHost)$' -and (($_.Path -like '*usage' -and $_.CookedValue """
              r"""-gt 16MB) -or ($_.Path -like '*percentage' -and $_.CookedValue -gt 1))){"$($p.Name)("""
              r"""$([int]($_.CookedValue/1MB))M)"}}}|sort -Unique""".replace("PIDX", str(pid)).replace("LUID", LUID))


def wait_idle(pid: int = 0) -> str:
    while True:
        b = foreign(pid)
        free = ps("(Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory")
        stamp = time.strftime("%H:%M:%S")
        print(stamp, "GPU", b or "idle", "freeKB", free, flush=True)
        if not b:
            return stamp
        time.sleep(15)


def api(path: str, body: dict | None = None):
    req = u.Request(URL + path, None if body is None else json.dumps(body).encode(),
                    {"Content-Type": "application/json"})
    return json.load(u.urlopen(req, timeout=30))


def arq_steps(txt: Path, n: int) -> dict:
    """From ArQ's progress (output of qwen_t2i): the average of steps 2 to N and the seconds up to step 1."""
    start = end = prep = None
    for line in txt.read_text(encoding="utf8", errors="ignore").splitlines():
        m = re.match(r"\[(\w+)\] (\{.*\})$", line.strip())
        if not m:
            continue
        p = json.loads(m.group(2))
        if p.get("stage") == "sampling" and start is None:
            start = p["elapsed_ms"] - p["stage_elapsed_ms"]
        elif start is not None and end is None and p.get("stage") != "sampling":
            end = p["elapsed_ms"] - p["stage_elapsed_ms"]
        if p.get("stage") == "preparing" and p.get("pass") == 1:
            prep = p["elapsed_ms"]
    if start is None or end is None:
        return {}
    return {"step_avg": (end - start) / 1000 / (n - 1), "sampling_stage_s": (end - start) / 1000,
            "until_step1_s": start / 1000, "preparing_seen_s": (prep or 0) / 1000}


def comfy_steps(log: str, n: int) -> dict:
    e: dict[int, int] = {}
    for m in re.finditer(rf"(\d+)/{n} \[(\d+):(\d+)<", log):
        e.setdefault(int(m.group(1)), int(m.group(2)) * 60 + int(m.group(3)))
    if 1 not in e or n not in e:
        return {}
    return {"step_avg": (e[n] - e[1]) / (n - 1), "step1_elapsed_s": e[1], "sampling_s": e[n]}


def main() -> int:
    global LUID
    ap = argparse.ArgumentParser()
    ap.add_argument("kind", choices=["arq", "arqoff", "xpu", "watch"])
    ap.add_argument("--runs", type=int, default=3)
    ap.add_argument("--steps", type=int, default=50)
    ap.add_argument("--size", type=int, default=1328)
    ap.add_argument("--cfg", type=float, default=4.0)
    ap.add_argument("--model", default="", help="another model for tests (default 2512; xpu uses only the file name)")
    ap.add_argument("--pid", type=int, default=0, help="watch: pid of our own server (left out)")
    ap.add_argument("--luid", default=LUID, help="end of the LUID of the GPU to watch (default ARQ_BENCH_LUID)")
    a = ap.parse_args()
    if not re.fullmatch(r"[0-9A-Fa-f]+", a.luid):
        ap.error("--luid (or ARQ_BENCH_LUID) is needed: the end of the LUID of the GPU, in hex")
    LUID = a.luid
    k = a.kind
    if k == "watch":  # write the GPU use of other processes every 5 seconds during a run
        while True:
            print(time.strftime("%H:%M:%S"), foreign(a.pid) or "-", flush=True)
            time.sleep(5)
    d = ROOT / "work" / "t2i_bench" / f"{k}{int(time.time())}"
    d.mkdir(parents=True)
    (d / "user").mkdir()
    print(d, flush=True)
    os.environ.update(TEMP=str(d), TMP=str(d), TMPDIR=str(d), PYTHONDONTWRITEBYTECODE="1", PYTHONUTF8="1",
                      ONEAPI_DEVICE_SELECTOR="level_zero:0", CUDA_VISIBLE_DEVICES="-1")
    summary: dict = {"kind": k, "prompt": PROMPT, "seed": SEED, "steps": a.steps, "size": a.size, "cfg": a.cfg,
                     "model": a.model or "qwen_image_2512_fp8_e4m3fn", "runs": []}
    if k.startswith("arq"):
        out = s.check_output("call " + str(ROOT / "scripts" / "env.bat") + " && set", shell=True)
        for line in out.decode("cp932", "ignore").splitlines():
            if line.upper().startswith("PATH="):
                os.environ["PATH"] = line[5:]
        os.environ["GGML_SYCL_ENABLE_VMM"] = "0"
        if k == "arqoff":
            os.environ.update(ARQ_OFF)
            summary["env_off"] = ARQ_OFF
        root = ENGINE
        args = [str(root / "sd-server.exe"), "-l", "127.0.0.1", "--listen-port", "18477", "--model-dir",
                str(MODELS), "--output-dir", str(d), "--weight-residency-ttl", "-1",
                "--max-ram", "36", "--max-vram", "SYCL0=14"]
    else:
        root = COMFYUI
        g = json.load(open(HERE / "Qwen-Image-2512-t2i.json", encoding="utf8"))
        g["138:131"]["inputs"]["text"] = PROMPT
        g["138:129"]["inputs"]["value"] = SEED
        g["138:128"]["inputs"]["value"] = a.steps
        g["138:124"]["inputs"]["cfg"] = a.cfg
        g["138:142"]["inputs"]["width"] = g["138:142"]["inputs"]["height"] = a.size
        if a.model:
            g["138:137"]["inputs"]["unet_name"] = Path(a.model).name
        json.dump(g, open(d / "graph.json", "w", encoding="utf8"), ensure_ascii=False, indent=1)
        os.environ["PYTORCH_NO_XPU_MEMORY_CACHING"] = "1"
        extra_args = []
        if COMFYUI_EXTRA:  # packages and custom nodes the xpu venv does not have
            os.environ["PYTHONPATH"] = str(d)
            (d / "sitecustomize.py").write_text(
                f"import sys; sys.path.append('{COMFYUI_EXTRA}/venv/Lib/site-packages')")
            (d / "nodes.yaml").write_text(f"bench:\n  custom_nodes: {COMFYUI_EXTRA}/custom_nodes\n")
            extra_args = ["--extra-model-paths-config", str(d / "nodes.yaml")]
        args = [str(root / "venv/Scripts/python.exe"), str(root / "main.py"), "--port", "18477", "--cache-none",
                "--disable-auto-launch", "--input-directory", str(d), "--output-directory", str(d),
                "--user-directory", str(d / "user"), "--temp-directory", str(d / "tmp"),
                "--reserve-vram", "2", "--async-offload", "2", "--force-non-blocking", *extra_args]
    summary["server_args"] = args
    summary["idle_before_start"] = wait_idle()
    log = d / "server.log"
    p = s.Popen(args, cwd=root, stdout=open(log, "wb"), stderr=s.STDOUT)
    summary["server_pid"] = p.pid
    print("pid", p.pid, flush=True)
    try:
        for _ in range(300):
            if p.poll() is not None:
                raise RuntimeError("server exited")
            try:
                if k.startswith("arq"):
                    socket.create_connection(("127.0.0.1", 18477)).close()
                else:
                    print(api("/system_stats")["devices"], flush=True)
                break
            except OSError:
                time.sleep(1)
        else:
            raise RuntimeError("server timeout")
        for i in range(a.runs):
            if i and k == "xpu":
                u.urlopen(u.Request(URL + "/free", b'{"unload_models":true,"free_memory":true}',
                                    {"Content-Type": "application/json"})).read()
                time.sleep(3)
            idle_at = wait_idle(p.pid)
            mem = s.Popen(["powershell", "-NoProfile",
                           r"""while($true){(Get-Counter '\GPU Adapter Memory(*)\Dedicated Usage').CounterSamples"""
                           r"""|? InstanceName -like '*LUID_*'|% CookedValue; Start-Sleep -Milliseconds 300}"""
                           .replace("LUID", LUID)], stdout=open(d / f"{i}.mem", "w"))
            fw = s.Popen([sys.executable, __file__, "watch", "--luid", LUID, "--pid", str(p.pid)],
                         stdout=open(d / f"{i}.foreign", "w"))
            log_off = log.stat().st_size
            t = time.monotonic()
            rec: dict = {"run": i + 1, "idle_checked": idle_at}
            try:
                if k.startswith("arq"):
                    s.run([sys.executable, str(ROOT / "tools" / "qwen_t2i.py"), "--server", URL, "--out",
                           str(d / f"{i}.png"), "--prompt", PROMPT, "--seed", str(SEED), "--steps", str(a.steps),
                           "--cfg", str(a.cfg), "--width", str(a.size), "--height", str(a.size), "--poll", "0.25"]
                          + (["--model", a.model] if a.model else []),
                          check=True, stdout=open(d / f"{i}.txt", "w", encoding="utf8"))
                else:
                    extra = {"extra_pnginfo": {"workflow": {"nodes": [
                        {"type": "WidgetToString", "id": 104, "inputs": [{"name": "any_input", "link": 1}]},
                        {"type": "UNETLoader", "id": 137, "outputs": [{"links": [1]}]}]}}}
                    h = api("/prompt", {"prompt": g, "extra_data": extra})["prompt_id"]
                    while not (r := api("/history/" + h)):
                        time.sleep(0.15)
                    rec["comfy_status"] = r[h]["status"]["status_str"]
                    assert rec["comfy_status"] == "success", r[h]["status"]
                rec["total_s"] = time.monotonic() - t
            finally:
                mem.terminate()
                mem.wait()
                fw.terminate()
                fw.wait()
            vals = [float(x) for x in (d / f"{i}.mem").read_text().split() if x.strip()]
            rec["vram_max_gib"] = max(vals) / 2**30 if vals else None
            rec["foreign_seen"] = sorted({ln.split(" ", 1)[1] for ln in (d / f"{i}.foreign").read_text().splitlines()
                                          if " " in ln and not ln.endswith(" -")})
            if k.startswith("arq"):
                rec.update(arq_steps(d / f"{i}.txt", a.steps))
            else:
                seg = log.read_bytes()[log_off:].decode("utf8", "ignore")
                rec.update(comfy_steps(seg, a.steps))
            print(json.dumps(rec, ensure_ascii=False), flush=True)
            summary["runs"].append(rec)
            json.dump(summary, open(d / "summary.json", "w", encoding="utf8"), ensure_ascii=False, indent=1)
    finally:
        if p.poll() is None:
            s.run(["taskkill", "/PID", str(p.pid), "/T", "/F"])
            p.wait()
        print(log.read_bytes()[-1500:].decode("utf8", "ignore"), flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
