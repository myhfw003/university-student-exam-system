#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""核对流式生成接口的**事件名**在三处是不是同一套：后端、前端、接口文档。

SSE 事件名是**前后端共享的词表**：

- 后端 `AiStreamEvents` 定义事件名，`AiGenerationsController` 按它推事件；
- 前端 `aiApi.ts` 按同一批名字分派（`parsed.event === "question"` 等）；
- 设计文档 `05-api.md` §5.2 是这张表的权威清单。

两边各写一套时，漂移几乎不可见，而且**症状是静默的**：

- 后端推了一个前端不认的事件 → 前端**直接忽略**它，
  题目出完了、界面却像什么都没发生（连「完成」都收不到，
  最后报一句「连接中断，生成没有正常结束」）；
- 前端等一个后端不推的事件 → 界面一直等着，直到超时。

**单测发现不了**：后端测的是「我推了什么」，前端测的是「我认了什么」，
两边各自都对，合起来就断链。所以要有这道守卫把它们钉在一起。

用法：
    python3 scripts/check-ai-stream-events.py
退出码非 0 表示三处对不上。
"""

import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent

BACKEND_EVENTS = (
    ROOT / "backend/src/Exam.Application/Catalog/Contracts/AiGenerationContracts.cs"
)
FRONTEND_API = ROOT / "frontend/shared/src/api/aiApi.ts"
DESIGN_DOC = ROOT / "docs/design/05-api.md"

DOC_SECTION = "### 5.2 AI 生成"
DOC_NEXT_SECTION = "### 5.3"


def backend_events():
    """后端定义的事件名 → 常量名。"""
    text = BACKEND_EVENTS.read_text(encoding="utf-8")
    block = text.split("public static class AiStreamEvents", 1)[1]
    return dict(
        (name, value)
        for name, value in re.findall(r'public const string (\w+) = "([^"]+)";', block)
    )


def frontend_events():
    """前端分派的事件名。"""
    text = FRONTEND_API.read_text(encoding="utf-8")
    return set(re.findall(r'parsed\.event === "([a-z]+)"', text))


def doc_events():
    """接口文档 §5.2 的事件表里列出的事件名。"""
    text = DESIGN_DOC.read_text(encoding="utf-8")
    section = text.split(DOC_SECTION, 1)[1].split(DOC_NEXT_SECTION, 1)[0]

    # 事件表：表头 → 分隔线 → 表体。
    after_header = section.split("| 事件 | 何时发出 | 载荷 |", 1)[1]
    rows = after_header.split("|---", 1)[1]
    # 表体到空行为止。
    rows = rows.split("\n\n", 1)[0]
    return set(re.findall(r"^\| `([a-z]+)` \|", rows, re.M))


def main():
    backend = backend_events()
    frontend = frontend_events()
    doc = doc_events()

    problems = []

    if not backend:
        problems.append("后端的事件名词表是空的（AiStreamEvents 没解析到常量）。")

    backend_values = set(backend.values())

    missing_in_frontend = sorted(backend_values - frontend)
    extra_in_frontend = sorted(frontend - backend_values)

    if missing_in_frontend:
        problems.append(
            "前端不认这些事件：" + "、".join(missing_in_frontend)
            + "（后端推了，前端会静默忽略）。"
        )

    if extra_in_frontend:
        problems.append(
            "前端在等这些事件：" + "、".join(extra_in_frontend)
            + "（后端不推，界面会一直等到超时）。"
        )

    missing_in_doc = sorted(backend_values - doc)
    extra_in_doc = sorted(doc - backend_values)

    if missing_in_doc:
        problems.append(
            "接口文档没写这些事件：" + "、".join(missing_in_doc) + "。"
        )

    if extra_in_doc:
        problems.append(
            "接口文档写了这些事件（后端没有）：" + "、".join(extra_in_doc) + "。"
        )

    if problems:
        print("流式生成的事件名三处对不上：")
        for problem in problems:
            print("  - " + problem)
        return 1

    print(
        "流式生成的事件名三处一致："
        + "、".join(sorted(backend_values))
        + f"（共 {len(backend_values)} 个）"
    )
    return 0


if __name__ == "__main__":
    sys.exit(main())
