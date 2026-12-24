"""A rough syntax check of DGL (runs without sd.cpp).

sd.cpp does the real parsing; this only looks for broken structure:
- brackets (() [] {}) match (strings and comments are not counted)
- strings are closed
- no Python left over (`{{`, `}}`, `None`, `True`, `False`)
- it starts with `# version:` and has `fn main(`
- helper functions that are called (area_size etc.) are defined

It also works for DGL built from workflows (tools/workflow_dgl.py).

Usage: python tools/check_dgl.py [script.dgl ...]   (without files it checks the DGL of the qwen_edit.py defaults)
"""

from __future__ import annotations

import re
import sys
from pathlib import Path

PAIRS = {")": "(", "]": "[", "}": "{"}
USER_FNS = ("area_size", "positive_sqrt", "sqrt_step", "kontext_scale", "scale_total_pixels", "crop_to_8",
            "fit_32", "resize")


def check(source: str) -> list[str]:
    errors: list[str] = []
    stack: list[tuple[str, int]] = []
    code_lines: list[str] = []
    for lineno, line in enumerate(source.splitlines(), start=1):
        code = []
        i = 0
        while i < len(line):
            c = line[i]
            if c == "#":
                break
            if c == '"':
                j = i + 1
                while j < len(line) and line[j] != '"':
                    j += 2 if line[j] == "\\" else 1
                if j >= len(line):
                    errors.append(f"{lineno}: string is not closed")
                    break
                code.append('""')
                i = j + 1
                continue
            if c in "([{":
                stack.append((c, lineno))
            elif c in ")]}":
                if not stack or stack[-1][0] != PAIRS[c]:
                    errors.append(f"{lineno}: unmatched {c!r}")
                else:
                    stack.pop()
            code.append(c)
            i += 1
        text = "".join(code)
        code_lines.append(text)
        if "{{" in text or "}}" in text:
            errors.append(f"{lineno}: Python left over ({{{{ or }}}})")
        if re.search(r"\b(None|True|False)\b", text):
            errors.append(f"{lineno}: Python value (None, True, False)")
    for c, lineno in stack:
        errors.append(f"{lineno}: {c!r} is not closed")
    if not source.lstrip().startswith("# version:"):
        errors.append("does not start with # version:")
    body = "\n".join(code_lines)
    if "fn main(" not in body:
        errors.append("no fn main(")
    for name in USER_FNS:
        if re.search(rf"\b{name}\(", body) and f"fn {name}(" not in body:
            errors.append(f"{name} is called but not defined")
    return errors


def main(argv: list[str]) -> int:
    if argv:
        sources = {a: Path(a).read_text(encoding="utf-8") for a in argv}
    else:
        sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
        import qwen_edit

        sources = {"(qwen_edit defaults)": qwen_edit.render_script(qwen_edit.EditParams()),
                   "(qwen_edit 2.1 defaults)": qwen_edit.render_script_21(qwen_edit.Edit21Params())}
    bad = 0
    for name, src in sources.items():
        errs = check(src)
        for e in errs:
            print(f"{name}:{e}")
        bad += bool(errs)
    if not bad:
        print(f"DGL_OK ({len(sources)})")
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
