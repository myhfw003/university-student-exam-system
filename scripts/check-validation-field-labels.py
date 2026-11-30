#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""核对**校验错误字段名词表**：前后端是不是同一套。

服务端报校验失败时，字段名放在 ProblemDetails 的 `errors` 里
（键是 C# 属性名，如 `Code`、`Count`）。前端要把它翻成中文给用户看，
翻的是一张**前后端共用的词表**：

- 后端 `Exam.Application` 的校验器（`RuleFor(x => x.X)`）与请求 DTO 的属性，
  决定服务端到底会报出哪些字段名；
- 前端 `frontend/shared/src/api/validationFields.ts` 的 `VALIDATION_FIELD_LABELS`
  决定这些字段名显示成什么中文。

两边对不上时，后果是**静默**的：某个字段没有中文标签，前端就把它
（英文的 `DifficultyTagId` 之类）直接甩给老师看；而界面上的错误提示
「请求参数校验失败」又看不出是哪个字段，等于没提示。测试全绿——
两边各写一套，谁也不知道对方缺了什么。

所以这里两边都扫一遍：
1. 后端会报出的字段名，前端必须都有标签；
2. 前端有的标签，后端必须真的用得上（不许留已经没人用的陈旧条目）。

用法：
    python3 scripts/check-validation-field-labels.py
退出码非 0 表示两边对不上。
"""

import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent

BACKEND_DIR = ROOT / "backend/src/Exam.Application"
FRONTEND_LABELS = ROOT / "frontend/shared/src/api/validationFields.ts"

# 请求类型：实现了 IAppCommand / IAppQuery 的 record。
REQUEST_MARKERS = ("IAppCommand", "IAppQuery")

# 值类型：缺省时框架给的是默认值，不会被「隐式必填」拦下来。
VALUE_TYPES = {
    "bool", "byte", "char", "DateTime", "DateTimeOffset", "decimal", "double",
    "float", "Guid", "int", "long", "sbyte", "short", "uint", "ulong", "ushort",
}


def is_reference_type(prop_type: str) -> bool:
    """引用类型且不可空 → 模型绑定失败时会被「隐式必填」拦下来。"""
    base = prop_type.strip().rstrip("?")
    if base.endswith("[]"):
        return True
    return base not in VALUE_TYPES


def backend_field_names() -> set[str]:
    """后端会报给前端的字段名全集。"""
    names: set[str] = set()

    for path in sorted(BACKEND_DIR.rglob("*.cs")):
        text = path.read_text(encoding="utf-8")

        # ① 校验器里显式校验过的字段：RuleFor(x => x.Field)
        for match in re.finditer(r"RuleFor\(\s*x\s*=>\s*x\.(\w+)", text):
            names.add(match.group(1))

        # ② 手工点名报出的字段：Add("Field", …) / new ValidationFailure("Field", …)
        for pattern in (r'\bAdd\(\s*"(\w+)"', r'ValidationFailure\(\s*"(\w+)"'):
            for match in re.finditer(pattern, text):
                names.add(match.group(1))

        # ③ 请求 DTO 里非空引用类型的属性：模型绑定失败时会被自动 400 报出来。
        for match in re.finditer(
            r"(?:record|class)\s+(\w+)\s*\(([^)]*)\)\s*(?::|,\s*\w+\s*=)",
            text,
            re.S,
        ):
            params = match.group(2)
            if not any(marker in text[match.end() : match.end() + 400] for marker in REQUEST_MARKERS):
                continue
            for prop_type, prop_name in split_params(params):
                if not prop_type.endswith("?") and is_reference_type(prop_type):
                    names.add(prop_name)

    return names


def split_params(params: str) -> list[tuple[str, str]]:
    """把参数表拆成 (类型, 名字)。按顶层逗号切，泛型里的逗号不算。"""
    parts: list[str] = []
    depth = 0
    current: list[str] = []
    for char in params:
        if char in "<([":
            depth += 1
        elif char in ">)]":
            depth -= 1
        if char == "," and depth == 0:
            parts.append("".join(current))
            current = []
            continue
        current.append(char)
    parts.append("".join(current))

    result: list[tuple[str, str]] = []
    for part in parts:
        part = part.strip()
        if not part:
            continue
        # 去掉默认值
        part = part.split("=", 1)[0].strip()
        tokens = part.split()
        if len(tokens) < 2:
            continue
        result.append((" ".join(tokens[:-1]), tokens[-1]))
    return result


def frontend_labels() -> dict[str, str]:
    """前端标签表：字段名 → 中文。"""
    text = FRONTEND_LABELS.read_text(encoding="utf-8")
    match = re.search(
        r"VALIDATION_FIELD_LABELS[^=]*=\s*(?:Object\.freeze\()?\{(.*?)\n\}\)?;", text, re.S
    )
    if match is None:
        print(f"在前端标签表里找不到 VALIDATION_FIELD_LABELS：{FRONTEND_LABELS}")
        raise SystemExit(1)

    labels: dict[str, str] = {}
    for line in match.group(1).splitlines():
        line = line.strip()
        if not line or line.startswith("//"):
            continue
        entry = re.match(r"([\w]+)\s*:\s*\"([^\"]*)\"", line)
        if entry:
            labels[entry.group(1)] = entry.group(2)
    return labels


def main() -> int:
    if not FRONTEND_LABELS.exists():
        print(f"找不到前端标签表：{FRONTEND_LABELS}")
        return 1

    backend = backend_field_names()
    frontend = frontend_labels()
    problems: list[str] = []

    missing = sorted(backend - set(frontend))
    if missing:
        problems.append(
            "后端会报出这些字段，前端却没有中文标签：\n    " + "、".join(missing)
        )

    stale = sorted(set(frontend) - backend)
    if stale:
        problems.append(
            "前端标签表里有后端已经不用的条目（陈旧）：\n    " + "、".join(stale)
        )

    empty = sorted(field for field, label in frontend.items() if not label.strip())
    if empty:
        problems.append("前端标签表里有空文案：\n    " + "、".join(empty))

    if problems:
        print("校验错误字段名词表前后端对不上：")
        for problem in problems:
            print(f"  - {problem}")
        print(
            "\n补法：在前端标签表里补上中文（后端报出来的字段名是 C# 属性名，"
            "照着它在界面上叫什么就写什么），或删掉前端已经不用的条目。"
        )
        return 1

    print(f"校验错误字段名词表一致（{len(backend)} 个字段）。")
    return 0


if __name__ == "__main__":
    sys.exit(main())
