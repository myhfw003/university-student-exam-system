/* ==========================================================================
   ProblemDetails 的字段级错误处理
   --------------------------------------------------------------------------
   服务端在 ProblemDetails 的 `errors` 里说清「哪个字段、为什么」，
   这里负责把它翻成人话。字段名是 C# 属性名，靠共享词表翻成中文。
   ========================================================================== */

import { describe, expect, it } from "vitest";
import { describeValidationErrors, normalizeProblem } from "../problemDetails";
import { VALIDATION_FIELD_LABELS } from "../validationFields";

describe("describeValidationErrors · 把字段级错误翻成人话", () => {
  it("按共享词表把字段名翻成中文", () => {
    const message = describeValidationErrors({ Password: ["请输入密码。"] });

    expect(message).toBe("密码：请输入密码。");
  });

  it("多个字段用分号隔开", () => {
    const message = describeValidationErrors({
      Code: ["请填写标签编码。"],
      Group: ["请选择标签维度。"],
    });

    expect(message).toBe("编码：请填写标签编码。；标签维度：请选择标签维度。");
  });

  it("同一个字段有多条原因时用顿号隔开", () => {
    const message = describeValidationErrors({ Prompt: ["请填写出题要求。", "出题要求过长。"] });

    expect(message).toBe("出题要求：请填写出题要求。、出题要求过长。");
  });

  it("没有字段级错误时不编一句话", () => {
    expect(describeValidationErrors(undefined)).toBeUndefined();
    expect(describeValidationErrors({})).toBeUndefined();
  });

  it("认不出的字段名原样带出来，不吞掉", () => {
    const message = describeValidationErrors({ SomethingNew: ["出了点问题。"] });

    expect(message).toBe("SomethingNew：出了点问题。");
  });

  it("个别屏可以覆盖字段名", () => {
    const message = describeValidationErrors({ TagIds: ["标签不能超过 5 个。"] }, { TagIds: "知识点标签" });

    expect(message).toBe("知识点标签：标签不能超过 5 个。");
  });

  it("字段名没有对应文案时不至于丢字段", () => {
    const message = describeValidationErrors({ Password: ["请输入密码。"] }, { Password: "" });

    // 覆盖成空串时退回共享词表，不至于变成「：请输入密码。」
    expect(message).toBe("密码：请输入密码。");
  });
});

describe("共享词表本身", () => {
  it("每个字段都有中文文案", () => {
    for (const [field, label] of Object.entries(VALIDATION_FIELD_LABELS)) {
      expect(label.trim(), `字段 ${field} 没有中文文案`).not.toBe("");
    }
  });
});

describe("normalizeProblem · 字段级错误照单全收", () => {
  it("保留 errors 与错误码", () => {
    const normalized = normalizeProblem({
      status: 400,
      errorCode: 20001,
      errors: { Password: ["请输入密码。"] },
    });

    expect(normalized.errorCode).toBe(20001);
    expect(normalized.errors).toEqual({ Password: ["请输入密码。"] });
    expect(normalized.message).toBe("请求参数校验失败");
  });
});

describe("normalizeProblem · 服务端给的具体说明别丢", () => {
  it("错误码说「哪一类错」，服务端说「到底哪儿错了」，两句都留着", () => {
    const normalized = normalizeProblem({
      status: 422,
      errorCode: 23001,
      detail: "存在未知标签：甲、乙。",
    });

    expect(normalized.message).toBe("题目内容不合法：存在未知标签：甲、乙。");
  });

  it("具体说明与固定说法是一句话时不说两遍", () => {
    const normalized = normalizeProblem({
      status: 400,
      errorCode: 20001,
      detail: "请求参数校验失败。",
    });

    expect(normalized.message).toBe("请求参数校验失败");
  });

  it("具体说明比固定说法更笼统时以固定说法为准", () => {
    // 20003 的固定说法是「资源不存在或已被删除」，服务端的 detail 只说
    // 「资源不存在。」——两句都留反而绕。
    const normalized = normalizeProblem({
      status: 404,
      errorCode: 20003,
      detail: "资源不存在。",
    });

    expect(normalized.message).toBe("资源不存在或已被删除");
  });

  it("原始 detail 仍然留在错误对象上", () => {
    const normalized = normalizeProblem({
      status: 422,
      errorCode: 23001,
      detail: "存在未知标签：甲、乙。",
    });

    expect(normalized.detail).toBe("存在未知标签：甲、乙。");
  });
});
