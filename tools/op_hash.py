#!/usr/bin/env python3
"""Compares op output hashes from logs of sd-server / sd-cli run with GGML_SYCL_ARQ_OP_HASH and ARQ_OUT_HASH.

For each output a kernel writes, the log has a line "arq ophash <first>-<last> <op> <type and shape> <hash>".
Each run of the diffusion model (qwen_image) ends with a line "qwen_image arq hash: t=... x=... c=... out=...".

Usage:
    python3 tools/op_hash.py list LOG            list the runs (index, timestep, input and output hash, lines)
    python3 tools/op_hash.py cmp LOG_A:RUN LOG_B:RUN  compare the op outputs of two runs in order (RUN: index from list)

Only large outputs are compared (not small ones that depend only on the timestep, modulation linears or unwritten ones).
Node numbers differ between split and whole graphs, so the order of op, shape and hash is compared.
Even with the same input, runs differ from the point where run-to-run noise appears (see the index of the first one).
"""
from __future__ import annotations

import re
import sys
from dataclasses import dataclass, field

OP = re.compile(r"arq ophash (\d+)-(\d+) (\S+) (\S+) (\S+) (\S+)")
OUT = re.compile(r"arq hash: t=(\S+) x=(\w+) c=(\w+) out=(\w+)")
# Outputs that depend only on the timestep (t_emb, modulation) and slices of them. Caching makes them come and go
SMALL = re.compile(r"^(3072|18432|256|1|6144)x1x1x1$")


@dataclass
class Run:
    """One run of the diffusion model (one step)."""

    t: str = ""
    x: str = ""
    out: str = ""
    ops: list[tuple[str, str, str]] = field(default_factory=list)  # (op, type and shape, hash)


def parse(text: str) -> list[Run]:
    """Read the op outputs of each run from the text of a log."""
    runs: list[Run] = []
    cur = Run()
    for line in re.split(r"[\r\n]|\x1b\[K", text):
        m = OP.search(line)
        if m:
            op, dtype, shape, digest = m.group(3), m.group(4), m.group(5), m.group(6)
            if digest != "-" and not SMALL.match(shape):
                cur.ops.append((op, f"{dtype} {shape}", digest))
            continue
        m = OUT.search(line)
        if m:
            cur.t, cur.x, cur.out = m.group(1), m.group(2), m.group(4)
            runs.append(cur)
            cur = Run()
    return runs


def compare(a: Run, b: Run) -> tuple[int, int, str]:
    """Returns (number compared, number of differences, description of the first one).

    A run can start with lines of graphs that ran before the model (VAE, TE), so the ends are aligned (shorter length).
    A different op or shape counts as a difference too.
    """
    n = min(len(a.ops), len(b.ops))
    ops_a, ops_b = a.ops[len(a.ops) - n :], b.ops[len(b.ops) - n :]
    diff = 0
    first = ""
    for i in range(n):
        if ops_a[i] != ops_b[i]:
            diff += 1
            if not first:
                first = f"#{i}: {ops_a[i]} and {ops_b[i]}"
    return n, diff, first


def load(spec: str) -> Run:
    path, _, index = spec.rpartition(":")
    with open(path, "rb") as f:
        return parse(f.read().decode("utf-8", "replace"))[int(index)]


def main(argv: list[str]) -> int:
    if len(argv) == 3 and argv[1] == "list":
        with open(argv[2], "rb") as f:
            for i, run in enumerate(parse(f.read().decode("utf-8", "replace"))):
                print(f"{i}: t={run.t} x={run.x[:8]} out={run.out[:8]} {len(run.ops)} outputs")
        return 0
    if len(argv) == 4 and argv[1] == "cmp":
        a, b = load(argv[2]), load(argv[3])
        n, diff, first = compare(a, b)
        same_in = "same" if (a.t, a.x) == (b.t, b.x) else "different"
        print(f"input: {same_in}, outputs compared: {n}, differences: {diff}" + (f" ({first})" if first else ""))
        return 0 if diff == 0 else 1
    print(__doc__)
    return 2


if __name__ == "__main__":
    sys.exit(main(sys.argv))
