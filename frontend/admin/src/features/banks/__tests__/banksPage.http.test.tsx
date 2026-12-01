/* ==========================================================================
   管理端题库与工作台 · HTTP 模式
   --------------------------------------------------------------------------
   断言的是页面上真正能看到的东西与服务端发出去的请求：
   题库清单与统计、题目列表、状态变更、批量发布。
   ========================================================================== */

import { beforeEach, describe, expect, it, vi } from "vitest";
import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { useAuth, useToastStore } from "@exam/shared";

/**
 * 被测的 API 函数。
 *
 * 用 `vi.hoisted` 声明：`vi.mock` 会被提升到文件顶部，
 * 而本文件在 mock 之前就 import 了 `@exam/shared`（它会带出 api 模块），
 * mock 工厂执行时 `api` 还没初始化——直接写 `const api = {...}` 会炸。
 */
const api = vi.hoisted(() => ({
  loadBanks: vi.fn(),
  loadBank: vi.fn(),
  loadQuestions: vi.fn(),
  loadQuestion: vi.fn(),
  loadQuestionStatistics: vi.fn(),
  createBank: vi.fn(),
  updateBank: vi.fn(),
  deleteBank: vi.fn(),
  addBankItems: vi.fn(),
  removeBankItems: vi.fn(),
  createQuestion: vi.fn(),
  updateQuestion: vi.fn(),
  deleteQuestion: vi.fn(),
  setQuestionStatus: vi.fn(),
  batchQuestionStatus: vi.fn(),
  uploadImportBatch: vi.fn(),
  loadQuestionTags: vi.fn(),
  uploadQuestionAttachment: vi.fn(),
  updateImportMapping: vi.fn(),
  adoptImportBatch: vi.fn(),
  loadImportBatches: vi.fn(),
  loadImportBatch: vi.fn(),
  loadAiProviders: vi.fn(),
  generateAiQuestionsStream: vi.fn(),
}));

vi.mock("@exam/shared/api", async (importOriginal) => ({
  ...(await importOriginal<Record<string, unknown>>()),
  isBackendEnabled: () => true,
  ...api,
}));

const { BanksPage } = await import("../BanksPage");
const { BankWorkbenchPage } = await import("../BankWorkbenchPage");

/** 后端题库。 */
const BANK = {
  id: "3",
  name: "计算机网络基础题库",
  description: "覆盖 TCP / UDP 与协议栈",
  questionCount: 2,
};

/** 后端题库详情。 */
const BANK_DETAIL = {
  bank: BANK,
  questions: [
    {
      id: "30",
      code: "Q-30",
      type: "single",
      typeLabel: "单选题",
      stem: "TCP 属于哪一层协议？",
      defaultScore: 5,
      status: "published",
      statusLabel: "已发布",
      source: "manual",
      difficultyTagId: "1",
      tagIds: ["1"],
      createdAt: "2026-11-18T08:00:00Z",
      updatedAt: null,
    },
    {
      id: "31",
      code: "Q-31",
      type: "short",
      typeLabel: "简答题",
      stem: "简述 TCP 的三次握手。",
      defaultScore: 10,
      status: "draft",
      statusLabel: "草稿",
      source: "import",
      difficultyTagId: "1",
      tagIds: ["1"],
      createdAt: "2026-11-18T08:00:00Z",
      updatedAt: null,
    },
  ],
  statistics: {
    total: 2,
    draft: 1,
    published: 1,
    disabled: 0,
    objectiveCount: 1,
    objectiveScore: 5,
    subjectiveCount: 1,
    subjectiveScore: 10,
  },
};

/** 统计卡上的数字（按标签文字找那张卡）。 */
function statValue(label: string): string {
  const node = screen.getByText(label, { selector: ".stat-label" });
  return node.closest(".stat")?.textContent ?? "";
}

/** 最近一条提示条文案（提示条渲染在应用外壳上，单元测试里直接读 store）。 */
function lastToast(): string | undefined {
  const toasts = useToastStore.getState().toasts;
  return toasts[toasts.length - 1]?.message;
}

describe("管理端题库 · HTTP 模式", () => {
  beforeEach(() => {
    for (const fn of Object.values(api)) fn.mockReset();
    api.loadBanks.mockResolvedValue([BANK]);
    api.loadBank.mockResolvedValue(BANK_DETAIL);
    api.loadQuestions.mockResolvedValue({ items: BANK_DETAIL.questions, total: 2 });
    // 题目池统计：工作台顶上那排数字走这个接口。
    api.loadQuestionStatistics.mockResolvedValue({
      total: 2,
      draft: 1,
      published: 1,
      disabled: 0,
      objectiveCount: 1,
      objectiveScore: 5,
      subjectiveCount: 1,
      subjectiveScore: 10,
    });
    api.loadQuestion.mockResolvedValue({
      ...BANK_DETAIL.questions[0],
      options: [
        { key: "A", text: "网络层", isCorrect: false },
        { key: "B", text: "传输层", isCorrect: true },
      ],
      answer: [],
      keypoints: [],
      steps: [],
      attachments: [],
      analysis: "",
      reference: "",
    });
    api.uploadQuestionAttachment.mockResolvedValue({
      id: "1",
      fileName: "示意图.png",
      mimeType: "image/png",
      size: 1024,
      url: "",
    });
    api.setQuestionStatus.mockResolvedValue(undefined);
    // 服务端标签目录：真实后端的标签 ID 是数字主键。
    api.loadQuestionTags.mockResolvedValue([
      { id: "1", name: "基础", group: "difficulty", groupLabel: "难度", level: 1 },
      { id: "10", name: "高等数学", group: "domain", groupLabel: "领域", level: null },
    ]);
    api.batchQuestionStatus.mockResolvedValue({ total: 1, succeeded: 1, items: [] });
    api.loadImportBatches.mockResolvedValue({ items: [], total: 0 });
    // AI 生成是独立权限点：系统管理员带这个点。
    useAuth.setState({
      status: "authenticated",
      user: {
        id: "u-admin",
        account: "admin",
        name: "管理员",
        roles: ["system_admin"],
        orgTags: [],
      },
    });
    // 提示条是全局 store，测试间清空。
    useToastStore.setState({ toasts: [] });
    api.createBank.mockResolvedValue(BANK_DETAIL);
    api.updateBank.mockResolvedValue(BANK_DETAIL);
    api.deleteBank.mockResolvedValue(undefined);
  });

  it("题库清单显示服务端题库与统计", async () => {
    render(
      <MemoryRouter>
        <Routes>
          <Route path="*" element={<BanksPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByText("计算机网络基础题库")).toBeInTheDocument();
    });

    // 统计来自题库详情。
    expect(screen.getByText("覆盖 TCP / UDP 与协议栈")).toBeInTheDocument();
    // 题库在后端没有标签：如实说明，不显示成假的「—」。
    expect(screen.getByText("题库无标签")).toBeInTheDocument();
  });

  it("新建题库把名称与说明交给服务端", async () => {
    const user = userEvent.setup();
    render(
      <MemoryRouter>
        <Routes>
          <Route path="*" element={<BanksPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await user.click(screen.getByRole("button", { name: /新建题库/ }));
    await user.type(screen.getByLabelText(/题库名称/), "网络基础题库");
    await user.click(screen.getByRole("button", { name: "保存题库" }));

    await waitFor(() => {
      expect(api.createBank).toHaveBeenCalledTimes(1);
    });
    expect(api.createBank.mock.calls[0]![0]).toMatchObject({
      name: "网络基础题库",
      description: "",
    });
  });

  it("工作台显示服务端题目并按作答调用状态变更端点", async () => {
    const user = userEvent.setup();
    render(
      <MemoryRouter initialEntries={["/banks/3?tab=questions"]}>
        <Routes>
          <Route path="/banks/:bankId" element={<BankWorkbenchPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByText("TCP 属于哪一层协议？")).toBeInTheDocument();
    });

    // 题号来自后端的 code（不是数字主键）。
    expect(screen.getByText("Q-30")).toBeInTheDocument();

    // 停用走「停用」端点。
    const stopButton = screen.getAllByRole("button", { name: "停用" })[0]!;
    await user.click(stopButton);

    await waitFor(() => {
      expect(api.setQuestionStatus).toHaveBeenCalledWith("30", "disable");
    });
  });

  it("工作台的统计跟着题目状态变：停用一道，已发布就少一道", async () => {
    // 服务端统计：停用前已发布 6 道，停用后 5 道。
    let published = 6;
    api.loadQuestionStatistics.mockImplementation(async () => ({
      total: 9,
      draft: 3,
      published,
      disabled: 0,
      objectiveCount: 4,
      objectiveScore: 20,
      subjectiveCount: 2,
      subjectiveScore: 10,
    }));
    const user = userEvent.setup();
    render(
      <MemoryRouter initialEntries={["/banks/3?tab=questions"]}>
        <Routes>
          <Route path="/banks/:bankId" element={<BankWorkbenchPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(statValue("已发布")).toContain("6");
    });

    // 停用会让已发布数变少：统计必须重新取，不能停在旧值上。
    api.setQuestionStatus.mockImplementation(async () => {
      published = 5;
    });
    await user.click(screen.getAllByRole("button", { name: "停用" })[0]!);

    await waitFor(() => {
      expect(statValue("已发布")).toContain("5");
    });
  });

  it("题目标签的角标是列表的题目数，不是题库的总数", async () => {
    // 列表里当前筛选命中 42 道（题库详情里的总数是 2）。
    api.loadQuestions.mockResolvedValue({ items: BANK_DETAIL.questions, total: 42 });
    render(
      <MemoryRouter initialEntries={["/banks/3?tab=questions"]}>
        <Routes>
          <Route path="/banks/:bankId" element={<BankWorkbenchPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByText("TCP 属于哪一层协议？")).toBeInTheDocument();
    });

    const tab = screen.getByRole("tab", { name: /题目/ });
    expect(tab.textContent).toContain("42");
    // 列表标题说的也是同一个数。
    expect(screen.getByText("共 42 道")).toBeInTheDocument();
  });

  it("新建题目用服务端的难度标签 ID 保存", async () => {
    api.createQuestion.mockResolvedValue({
      ...BANK_DETAIL.questions[0],
      id: "40",
      code: "Q-99",
      options: [],
      answer: [],
      keypoints: [],
      steps: [],
      attachments: [],
      analysis: "",
      reference: "",
    });
    const user = userEvent.setup();
    render(
      <MemoryRouter initialEntries={["/banks/3?tab=questions"]}>
        <Routes>
          <Route path="/banks/:bankId" element={<BankWorkbenchPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByText("TCP 属于哪一层协议？")).toBeInTheDocument();
    });

    await user.click(screen.getByRole("button", { name: /新建题目/ }));
    await user.type(screen.getByLabelText(/题目编号/), "Q-99");
    await user.type(screen.getByLabelText(/^题干/), "新建的题目");
    // 难度标签来自服务端目录（数字主键），不是本地目录的假 ID。
    await user.click(screen.getByRole("button", { name: "基础" }));
    await user.click(screen.getAllByLabelText("设为正确答案")[0]!);
    await user.click(screen.getByRole("button", { name: "保存题目" }));

    await waitFor(() => {
      expect(api.createQuestion).toHaveBeenCalledTimes(1);
    });
    expect(api.createQuestion.mock.calls[0]![0]).toMatchObject({
      code: "Q-99",
      difficultyTagId: "1",
      tagIds: ["1"],
    });
  });

  it("编辑题目先取回详情再打开编辑器", async () => {
    const user = userEvent.setup();
    render(
      <MemoryRouter initialEntries={["/banks/3?tab=questions"]}>
        <Routes>
          <Route path="/banks/:bankId" element={<BankWorkbenchPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByText("TCP 属于哪一层协议？")).toBeInTheDocument();
    });

    await user.click(screen.getAllByRole("button", { name: "编辑" })[0]!);

    // 列表里只有摘要，选项要靠详情带回来。
    await waitFor(() => {
      expect(api.loadQuestion).toHaveBeenCalledWith("30");
    });
    await waitFor(() => {
      expect(screen.getByDisplayValue("网络层")).toBeInTheDocument();
    });
  });

  it("保存题目后把待上传的附件传到服务端", async () => {
    api.createQuestion.mockResolvedValue({
      ...BANK_DETAIL.questions[0],
      id: "40",
      code: "Q-99",
      options: [],
      answer: [],
      keypoints: [],
      steps: [],
      attachments: [],
      analysis: "",
      reference: "",
    });
    const user = userEvent.setup();
    render(
      <MemoryRouter initialEntries={["/banks/3?tab=questions"]}>
        <Routes>
          <Route path="/banks/:bankId" element={<BankWorkbenchPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByText("TCP 属于哪一层协议？")).toBeInTheDocument();
    });

    await user.click(screen.getByRole("button", { name: /新建题目/ }));
    await user.type(screen.getByLabelText(/题目编号/), "Q-99");
    await user.type(screen.getByLabelText(/^题干/), "新建的题目");
    await user.click(screen.getAllByLabelText("设为正确答案")[0]!);

    // 附件先留在本地，保存题目时按题目 ID 传上去。
    const file = new File(["x"], "示意图.png", { type: "image/png" });
    await user.upload(screen.getByLabelText(/题目附件/), file);
    await user.click(screen.getByRole("button", { name: "保存题目" }));

    await waitFor(() => {
      expect(api.uploadQuestionAttachment).toHaveBeenCalledTimes(1);
    });
    expect(api.uploadQuestionAttachment.mock.calls[0]![1]).toBe("40");
  });

  it("候选题批量发布走批量状态端点", async () => {
    const user = userEvent.setup();
    render(
      <MemoryRouter initialEntries={["/banks/3?tab=candidates"]}>
        <Routes>
          <Route path="/banks/:bankId" element={<BankWorkbenchPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByText("简述 TCP 的三次握手。")).toBeInTheDocument();
    });

    await user.click(screen.getByRole("checkbox", { name: /选择 Q-31/ }));
    await user.click(screen.getByRole("button", { name: /批量发布/ }));

    await waitFor(() => {
      expect(api.batchQuestionStatus).toHaveBeenCalledTimes(1);
    });
    expect(api.batchQuestionStatus.mock.calls[0]![0]).toEqual(["31"]);
    expect(api.batchQuestionStatus.mock.calls[0]![1]).toBe("published");
  });

  it("按标签筛选把含子标签开关与命中模式交给服务端", async () => {
    const user = userEvent.setup();
    render(
      <MemoryRouter initialEntries={["/banks/3?tab=questions"]}>
        <Routes>
          <Route path="/banks/:bankId" element={<BankWorkbenchPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByText("TCP 属于哪一层协议？")).toBeInTheDocument();
    });

    // 选中一个标签。
    await user.click(screen.getByRole("button", { name: "高等数学" }));
    await waitFor(() => {
      expect(api.loadQuestions).toHaveBeenCalledWith(
        expect.objectContaining({ tagIds: ["10"] }),
      );
    });

    // 默认：含子标签 + 任一命中。
    // 候选题队列也调同一个端点（status=draft），所以这里按 status 挑那一次。
    expect(api.loadQuestions).toHaveBeenCalledWith(
      expect.objectContaining({
        bankId: "3",
        includeDescendants: true,
        matchMode: "any",
      }),
    );

    // 关掉「包含子标签」。
    await user.click(screen.getByRole("checkbox", { name: "包含子标签" }));
    await waitFor(() => {
      expect(api.loadQuestions).toHaveBeenCalledWith(
        expect.objectContaining({ bankId: "3", includeDescendants: false }),
      );
    });

    // 切到「全部命中」。
    await user.click(screen.getByRole("button", { name: "全部命中" }));
    await waitFor(() => {
      expect(api.loadQuestions).toHaveBeenCalledWith(
        expect.objectContaining({ bankId: "3", matchMode: "all" }),
      );
    });
  });

  it("内容生产：重新打开已有批次能看到逐行结果", async () => {
    const user = userEvent.setup();
    const batch = {
      id: "77",
      fileName: "2026秋季期中试题汇总.csv",
      fileType: "csv",
      status: "parsed",
      totalRows: 2,
      validRows: 1,
      invalidRows: 1,
      adoptedCount: 0,
      columnMapping: { stem: "题干" },
      adoptedBy: null,
      adoptedAt: null,
      createdAt: "2026-11-18T08:00:00Z",
    };
    api.loadImportBatches.mockResolvedValue({ items: [batch], total: 1 });
    api.loadImportBatch.mockResolvedValue({
      batch,
      // 批次详情**不给文件表头**（后端只在解析当场返回，没存）。
      headers: [],
      rows: [
        {
          rowNumber: 1,
          valid: true,
          errors: [],
          parsed: JSON.stringify({
            stem: "重开的批次里的行：TCP 属于哪一层协议？",
            type: "single",
            score: 5,
            options: [],
          }),
        },
        {
          rowNumber: 2,
          valid: false,
          // loadImportBatch 返回的是**已经映射过**的形状：错误明细是字符串数组。
          errors: ["选项不足"],
          parsed: "{}",
        },
      ],
    });

    render(
      <MemoryRouter initialEntries={["/banks/3?tab=produce"]}>
        <Routes>
          <Route path="/banks/:bankId" element={<BankWorkbenchPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByText("2026秋季期中试题汇总.csv")).toBeInTheDocument();
    });

    await user.click(screen.getByRole("button", { name: "打开" }));

    await waitFor(() => {
      expect(api.loadImportBatch).toHaveBeenCalledWith("77");
    });

    // 逐行结果回来了：好行与坏行都在。
    expect(screen.getByText("重开的批次里的行：TCP 属于哪一层协议？")).toBeInTheDocument();
    expect(screen.getByText("选项不足")).toBeInTheDocument();

    // 表头没有存 → 列映射锁住，并把原因说出来（别让人对着空下拉发呆）。
    expect(screen.getByText(/文件表头只在解析当场拿得到/)).toBeInTheDocument();
    expect(screen.getByLabelText("题干来源列")).toBeDisabled();
  });

  it("AI 生成：一道都没成时不能报成功", async () => {
    const user = userEvent.setup();
    api.loadAiProviders.mockResolvedValue([
      {
        name: "minimax",
        displayName: "MiniMax",
        configured: true,
        defaultModel: "MiniMax-M3.1-Flash",
        models: ["MiniMax-M3.1-Flash"],
      },
    ]);
    // 模型一道都没给出来：不能报「已生成 0 道，请到候选题队列审核」——
    // 那是绿消息，老师会以为生成成功了。
    api.generateAiQuestionsStream.mockImplementation(
      async (_input: unknown, handlers: { onDone?: (summary: unknown) => void }) => {
        handlers.onDone?.({
          requested: 2,
          succeeded: 0,
          failed: 0,
          provider: "minimax",
          providerName: "MiniMax",
          model: "MiniMax-M3.1-Flash",
        });
      },
    );

    render(
      <MemoryRouter initialEntries={["/banks/3?tab=produce"]}>
        <Routes>
          <Route path="/banks/:bankId" element={<BankWorkbenchPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await user.click(await screen.findByRole("button", { name: "AI 生成" }));
    await user.type(screen.getByLabelText("生成指令"), "围绕 TCP 出单选题");
    await user.click(screen.getByRole("button", { name: /生成候选题/ }));

    await waitFor(() => {
      expect(lastToast()).toBe("模型没有给出可用题目，换一下出题要求再试一次。");
    });
  });

  it("AI 生成：生成中可以取消", async () => {
    const user = userEvent.setup();
    api.loadAiProviders.mockResolvedValue([
      {
        name: "minimax",
        displayName: "MiniMax",
        configured: true,
        defaultModel: "MiniMax-M3.1-Flash",
        models: ["MiniMax-M3.1-Flash"],
      },
    ]);
    // 模型一直没出声：只能靠「取消」停下来。
    let aborted = false;
    api.generateAiQuestionsStream.mockImplementation(
      (_input: unknown, _handlers: unknown, signal?: AbortSignal) =>
        new Promise<void>((_resolve, reject) => {
          signal?.addEventListener("abort", () => {
            aborted = true;
            reject(new Error("已取消生成。已出的题目留在候选题队列里。"));
          });
        }),
    );

    render(
      <MemoryRouter initialEntries={["/banks/3?tab=produce"]}>
        <Routes>
          <Route path="/banks/:bankId" element={<BankWorkbenchPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await user.click(await screen.findByRole("button", { name: "AI 生成" }));
    await user.type(screen.getByLabelText("生成指令"), "围绕 TCP 出单选题");
    await user.click(screen.getByRole("button", { name: /生成候选题/ }));

    const cancel = await screen.findByRole("button", { name: "取消" });
    await user.click(cancel);

    await waitFor(() => {
      expect(aborted).toBe(true);
    });
    await waitFor(() => {
      expect(lastToast()).toContain("已取消生成");
    });
  });
  it("生成指令按选好的题型、数量、难度与知识点填好", async () => {
    const user = userEvent.setup();
    api.loadAiProviders.mockResolvedValue([
      {
        name: "minimax",
        displayName: "MiniMax",
        configured: true,
        defaultModel: "MiniMax-M3.1-Flash",
        models: ["MiniMax-M3.1-Flash"],
      },
    ]);

    render(
      <MemoryRouter initialEntries={["/banks/3?tab=produce"]}>
        <Routes>
          <Route path="/banks/:bankId" element={<BankWorkbenchPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await user.click(await screen.findByRole("button", { name: "AI 生成" }));

    // 默认文案：题型、数量、难度都在里头。
    const prompt = screen.getByLabelText("生成指令") as HTMLTextAreaElement;
    await waitFor(() => {
      expect(prompt.value).toContain("单选题");
    });
    expect(prompt.value).toContain("3 道");
    expect(prompt.value).toContain("基础");

    // 改了数量与题型，默认文案跟着走。
    await user.clear(screen.getByLabelText("生成数量"));
    await user.type(screen.getByLabelText("生成数量"), "5");
    await user.selectOptions(screen.getByLabelText("题型", { selector: "#gen-type" }), "short");
    await waitFor(() => {
      expect(prompt.value).toContain("5 道");
    });
    expect(prompt.value).toContain("简答题");

    // 选了知识点标签，默认文案里也要带上。
    await user.click(screen.getByRole("button", { name: "高等数学" }));
    await waitFor(() => {
      expect(prompt.value).toContain("高等数学");
    });
  });

  it("老师改过出题要求后，默认文案不再覆盖他", async () => {
    const user = userEvent.setup();
    api.loadAiProviders.mockResolvedValue([
      {
        name: "minimax",
        displayName: "MiniMax",
        configured: true,
        defaultModel: "MiniMax-M3.1-Flash",
        models: ["MiniMax-M3.1-Flash"],
      },
    ]);

    render(
      <MemoryRouter initialEntries={["/banks/3?tab=produce"]}>
        <Routes>
          <Route path="/banks/:bankId" element={<BankWorkbenchPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await user.click(await screen.findByRole("button", { name: "AI 生成" }));

    const prompt = screen.getByLabelText("生成指令") as HTMLTextAreaElement;
    await waitFor(() => {
      expect(prompt.value.length).toBeGreaterThan(0);
    });

    // 老师自己改写。
    await user.clear(prompt);
    await user.type(prompt, "围绕 TCP 出单选题");

    // 改数量：他的原话不能被默认文案顶掉。
    await user.clear(screen.getByLabelText("生成数量"));
    await user.type(screen.getByLabelText("生成数量"), "6");
    await waitFor(() => {
      expect(prompt.value).toBe("围绕 TCP 出单选题");
    });

    // 想回到默认文案时，一键重填。
    await user.click(screen.getByRole("button", { name: "按所选重填" }));
    await waitFor(() => {
      expect(prompt.value).toContain("6 道");
    });
  });

  it("生成时把目标题库一起发给服务端", async () => {
    const user = userEvent.setup();
    api.loadAiProviders.mockResolvedValue([
      {
        name: "minimax",
        displayName: "MiniMax",
        configured: true,
        defaultModel: "MiniMax-M3.1-Flash",
        models: ["MiniMax-M3.1-Flash"],
      },
    ]);
    api.generateAiQuestionsStream.mockImplementation(
      async (_input: unknown, handlers: { onDone?: (summary: unknown) => void }) => {
        handlers.onDone?.({
          requested: 3,
          succeeded: 1,
          failed: 0,
          provider: "minimax",
          providerName: "MiniMax",
          model: "MiniMax-M3.1-Flash",
        });
      },
    );

    render(
      <MemoryRouter initialEntries={["/banks/3?tab=produce"]}>
        <Routes>
          <Route path="/banks/:bankId" element={<BankWorkbenchPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await user.click(await screen.findByRole("button", { name: "AI 生成" }));
    await user.click(screen.getByRole("button", { name: /生成候选题/ }));

    await waitFor(() => {
      expect(api.generateAiQuestionsStream).toHaveBeenCalledTimes(1);
    });
    // 生成的题要挂到所选题库上：不然候选题队列（按题库筛）里看不见它们。
    expect(api.generateAiQuestionsStream.mock.calls[0]![0]).toMatchObject({ bankId: "3" });
  });

  it("候选题队列不按题库筛：导入采纳的题还没挂题库，也要看得见", async () => {
    render(
      <MemoryRouter initialEntries={["/banks/3?tab=candidates"]}>
        <Routes>
          <Route path="/banks/:bankId" element={<BankWorkbenchPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(api.loadQuestions).toHaveBeenCalled();
    });
    // 候选题查询不带题库：按题库筛的话，未挂题库的候选题一个都看不见。
    const candidateCall = api.loadQuestions.mock.calls.find(
      (call) => (call[0] as { status?: string } | undefined)?.status === "draft",
    );
    expect(candidateCall).toBeDefined();
    expect((candidateCall![0] as { bankId?: string }).bankId).toBeUndefined();
  });
});
