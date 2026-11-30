/* ==========================================================================
   AI 生成的「生成指令」默认文案
   --------------------------------------------------------------------------
   老师的原话往往只有半句（「出几道 TCP 的题」），模型拿到的要求太散，
   出题质量就看运气。这里按当前选好的题型、数量、难度与知识点拼一段
   完整的指令当默认值：老师能一眼看清「这次到底要什么」，改起来也有据可依。

   老师改过之后，这份默认值就不再覆盖他的原话（页面上有「按所选重填」）。
   ========================================================================== */

/** 题型的中文名（与服务端 AiQuestionPrompt.Describe 同一套说法）。 */
export const QUESTION_TYPE_LABELS: Readonly<Record<string, string>> = Object.freeze({
  single: "单选题",
  multi: "多选题",
  judge: "判断题",
  short: "简答题",
  comprehensive: "综合操作题",
});

/** 拼默认出题指令要用的东西。 */
export interface AiPromptSuggestionInput {
  /** 题型的存储值（single/multi/judge/short/comprehensive）。 */
  type: string;
  /** 生成数量。 */
  count: number;
  /** 难度标签名（没选时为空）。 */
  difficulty: string;
  /** 知识点标签名，按选择顺序。 */
  tagNames: string[];
}

/**
 * 按当前选好的内容拼一段出题指令。
 *
 * <p>
 * 难度与知识点服务端也会单独告诉模型，这里再写一遍是为了让老师在框里
 * 就看清这次要什么——不然他面对一个空框，只能凭印象补一句。
 * </p>
 */
export function buildAiPromptSuggestion(input: AiPromptSuggestionInput): string {
  const typeLabel = QUESTION_TYPE_LABELS[input.type] ?? "题目";
  const count = Number.isFinite(input.count) && input.count > 0 ? Math.floor(input.count) : 1;
  const difficulty = input.difficulty.trim();
  const tags = input.tagNames.map((name) => name.trim()).filter(Boolean);

  const scope = tags.length > 0 ? `围绕「${tags.join("、")}」` : "";
  const level = difficulty ? `，难度「${difficulty}」` : "";
  return (
    `请出 ${count} 道「${typeLabel}」${scope}${level}。` +
    "每题给出参考答案与评分要点；题干不要出现答案、选项数量这类出题痕迹。"
  );
}
