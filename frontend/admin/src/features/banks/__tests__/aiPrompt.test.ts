/* ==========================================================================
   AI 生成的默认出题指令
   --------------------------------------------------------------------------
   断言的是拼出来的文案本身：题型、数量、难度与知识点都要在里头，
   老师才能一眼看清「这次到底要什么」。
   ========================================================================== */

import { describe, expect, it } from "vitest";
import { buildAiPromptSuggestion, QUESTION_TYPE_LABELS } from "../aiPrompt";

describe("默认出题指令", () => {
  it("按题型、数量、难度与知识点拼成一段完整的指令", () => {
    const prompt = buildAiPromptSuggestion({
      type: "short",
      count: 4,
      difficulty: "中等",
      tagNames: ["TCP", "HTTP"],
    });

    expect(prompt).toContain("4 道");
    expect(prompt).toContain("简答题");
    expect(prompt).toContain("中等");
    expect(prompt).toContain("TCP");
    expect(prompt).toContain("HTTP");
    // 题干不能泄题、要有评分要点：这两条是模型最容易忘的。
    expect(prompt).toContain("参考答案");
    expect(prompt).toContain("评分要点");
  });

  it("没选知识点时不提知识点", () => {
    const prompt = buildAiPromptSuggestion({
      type: "single",
      count: 3,
      difficulty: "基础",
      tagNames: [],
    });

    expect(prompt).toContain("3 道");
    expect(prompt).toContain("单选题");
    expect(prompt).toContain("基础");
    expect(prompt).not.toContain("围绕");
  });

  it("没选难度时不留空档", () => {
    const prompt = buildAiPromptSuggestion({
      type: "judge",
      count: 1,
      difficulty: "",
      tagNames: [],
    });

    expect(prompt).toContain("判断题");
    expect(prompt).not.toContain("难度「」");
    expect(prompt).not.toContain("，，");
  });

  it("数量非法时按 1 道算，不把 0 或负数发给模型", () => {
    expect(
      buildAiPromptSuggestion({ type: "single", count: 0, difficulty: "基础", tagNames: [] }),
    ).toContain("1 道");
    expect(
      buildAiPromptSuggestion({ type: "single", count: -3, difficulty: "基础", tagNames: [] }),
    ).toContain("1 道");
  });

  it("题型的中文名与服务端同一套说法", () => {
    expect(QUESTION_TYPE_LABELS.single).toBe("单选题");
    expect(QUESTION_TYPE_LABELS.multi).toBe("多选题");
    expect(QUESTION_TYPE_LABELS.judge).toBe("判断题");
    expect(QUESTION_TYPE_LABELS.short).toBe("简答题");
    expect(QUESTION_TYPE_LABELS.comprehensive).toBe("综合操作题");
  });
});
