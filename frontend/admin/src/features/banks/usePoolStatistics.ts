/* ==========================================================================
   题库工作台 · 题目池统计
   --------------------------------------------------------------------------
   工作台顶上那排数字（已发布 / 已停用 / 客观分值 / 主观分值）说的都是
   **当前视图范围内的题目**：

   - 某个题库的工作台：只算这个题库里的题；
   - 全部题库（跨库视图）：算全部题目（含还没挂到任何题库上的题）。

   口径与下面的题目列表一致——列表按同一个范围取，数字与列表永远对得上。
   组卷时「已发布」的题目池也是这个范围，所以「可被组卷引用」这句话是准的。

   统计要走服务端：题目可能成千上万，前端数不全。
   ========================================================================== */

import { useCallback, useEffect, useMemo, useState } from "react";
import { isBackendEnabled, loadQuestionStatistics } from "@exam/shared/api";
import { useCatalog } from "@exam/shared/mock/catalog";
import type { Bank, Question } from "@exam/shared/domain/types";

/** 工作台统计（与题库清单页同一形状）。 */
export interface WorkbenchStats {
  /** 范围内的题目总数（三态合计）。 */
  total: number;
  published: number;
  draft: number;
  disabled: number;
  /** 已发布客观题的分值合计。 */
  objective: number;
  /** 已发布主观题的分值合计。 */
  subjective: number;
}

const EMPTY_STATS: WorkbenchStats = {
  total: 0,
  published: 0,
  draft: 0,
  disabled: 0,
  objective: 0,
  subjective: 0,
};

/**
 * 取题目池统计。
 *
 * @param bankId 当前题库；`__all__`（或空）表示全部题目。
 */
export function usePoolStatistics(bankId: string): {
  /** 当前视图范围内的统计。 */
  stats: WorkbenchStats;
  /**
   * 全部题目的统计。
   * <para>
   * 候选题队列是全局的（导入采纳的题还没挂到任何题库上），
   * 所以「草稿候选题」这张卡永远看全局，不看当前题库。
   * </para>
   */
  globalStats: WorkbenchStats;
  loading: boolean;
  /** 题目状态变了就调它：发布、停用、删除、采纳都会改统计。 */
  refresh: () => void;
} {
  const remote = isBackendEnabled();
  const mockQuestions = useCatalog((state) => state.questions);
  const mockBanks = useCatalog((state) => state.banks);

  // 空串与 __all__ 是一回事：全部题目。
  const scope = bankId && bankId !== "__all__" ? bankId : "__all__";

  const [remoteStats, setRemoteStats] = useState<WorkbenchStats>(EMPTY_STATS);
  const [remoteGlobalStats, setRemoteGlobalStats] = useState<WorkbenchStats>(EMPTY_STATS);
  const [loading, setLoading] = useState(false);
  const [token, setToken] = useState(0);

  useEffect(() => {
    if (!remote) return;
    let cancelled = false;
    void (async () => {
      setLoading(true);
      try {
        // 当前范围：题库工作台算这个题库，跨库视图算全部题目。
        const stats = await loadQuestionStatistics(
          scope === "__all__" ? {} : { bankId: scope },
        );
        // 全局口径（候选题队列用）：题库视图下要单独取一次。
        const global =
          scope === "__all__"
            ? stats
            : await loadQuestionStatistics({});
        if (cancelled) return;
        setRemoteStats(toWorkbenchStats(stats));
        setRemoteGlobalStats(toWorkbenchStats(global));
      } catch {
        if (!cancelled) {
          setRemoteStats(EMPTY_STATS);
          setRemoteGlobalStats(EMPTY_STATS);
        }
      } finally {
        if (!cancelled) setLoading(false);
      }
    })();
    return () => {
      cancelled = true;
    };
  }, [remote, scope, token]);

  // mock 模式：统计自己算（__all__ 就是全部题目）。
  const mockStats = useMemo<WorkbenchStats>(
    () => statsOfQuestions(questionsInScope(scope, mockQuestions, mockBanks)),
    [scope, mockQuestions, mockBanks],
  );

  const mockGlobalStats = useMemo<WorkbenchStats>(
    () => statsOfQuestions(mockQuestions),
    [mockQuestions],
  );

  const refresh = useCallback(() => setToken((value) => value + 1), []);

  return {
    stats: remote ? remoteStats : mockStats,
    globalStats: remote ? remoteGlobalStats : mockGlobalStats,
    loading,
    refresh,
  };
}

/** 范围内的题目（mock 模式）。 */
function questionsInScope(
  scope: string,
  questions: Question[],
  banks: Bank[],
): Question[] {
  if (scope === "__all__") return questions;
  const bank = banks.find((b) => b.id === scope);
  if (!bank) return [];
  return bank.questionIds
    .map((qid) => questions.find((q) => q.id === qid))
    .filter((q): q is Question => Boolean(q));
}

/**
 * 题目池统计（mock 模式）。
 *
 * 口径与服务端一致：题量三态统计全部题目，
 * 客观 / 主观只统计已发布题。
 */
function statsOfQuestions(questions: Question[]): WorkbenchStats {
  const published = questions.filter((q) => q.status === "published");
  const isObjective = (q: Question) => q.type !== "short" && q.type !== "comprehensive";
  const objective = published.filter(isObjective);
  const subjective = published.filter((q) => !isObjective(q));
  return {
    total: questions.length,
    published: published.length,
    draft: questions.filter((q) => q.status === "draft").length,
    disabled: questions.filter((q) => q.status === "disabled").length,
    objective: objective.reduce((sum, q) => sum + (q.score || 0), 0),
    subjective: subjective.reduce((sum, q) => sum + (q.score || 0), 0),
  };
}

/** 服务端统计 DTO → 工作台口径。 */
function toWorkbenchStats(stats: {
  total: number;
  published: number;
  draft: number;
  disabled: number;
  objectiveScore: number;
  subjectiveScore: number;
}): WorkbenchStats {
  return {
    total: stats.total,
    published: stats.published,
    draft: stats.draft,
    disabled: stats.disabled,
    objective: stats.objectiveScore,
    subjective: stats.subjectiveScore,
  };
}
