/* ==========================================================================
   AI 生成：流式消费
   --------------------------------------------------------------------------
   流式最容易错在三处：
     1. 网络包会把一个 SSE 事件劈成两半（解析器必须等齐再处理）；
     2. 事件到达时，题目**必须已经落库**（否则界面上的「已生成」是假的）；
     3. 出错也要推一条事件（HTTP 状态码早已发出去了，改不了）。
   ========================================================================== */

import { afterEach, describe, expect, it, vi } from "vitest";
import { AI_GENERATION_IDLE_TIMEOUT_MS, generateAiQuestionsStream } from "../aiApi";

/** 把若干段文本拼成一个可读的流（模拟网络包的任意切分）。 */
function streamOf(chunks: string[]): ReadableStream<Uint8Array> {
  const encoder = new TextEncoder();
  let index = 0;

  return new ReadableStream<Uint8Array>({
    pull(controller) {
      if (index >= chunks.length) {
        controller.close();
        return;
      }
      controller.enqueue(encoder.encode(chunks[index]));
      index += 1;
    },
  });
}

/** 造一个 SSE 响应。 */
function sseResponse(chunks: string[]): Response {
  return {
    ok: true,
    status: 200,
    body: streamOf(chunks),
    json: async () => ({}),
  } as unknown as Response;
}

/** 一道题的事件。 */
function questionEvent(index: number, questionId: number): string {
  return (
    `event: question\ndata: {"index":${index},"succeeded":true,"questionId":${questionId},` +
    `"code":"AI-1","type":"single","stem":"第 ${index} 道","score":5,"errors":[]}\n\n`
  );
}

/** 「完成」事件：流正常收尾的标志。 */
function doneEvent(succeeded = 1): string {
  return (
    `event: done\ndata: {"requested":${succeeded},"succeeded":${succeeded},"failed":0,` +
    `"provider":"minimax","providerName":"MiniMax","model":"MiniMax-M3.1-Flash"}\n\n`
  );
}

afterEach(() => {
  vi.unstubAllGlobals();
});

describe("generateAiQuestionsStream · 消费 SSE", () => {
  it("一道道回调，结束时给出汇总", async () => {
    const fetchMock = vi.fn(async () =>
      sseResponse([
        questionEvent(1, 101),
        questionEvent(2, 102),
        'event: done\ndata: {"requested":2,"succeeded":2,"failed":0,"provider":"minimax",' +
          '"providerName":"MiniMax","model":"MiniMax-M3.1-Flash"}\n\n',
      ]),
    );
    vi.stubGlobal("fetch", fetchMock);

    const questions: number[] = [];
    // 用容器装：回调里的赋值 TS 的控制流分析看不到。
    const summaries: { requested: number; succeeded: number }[] = [];

    await generateAiQuestionsStream(
      {
        provider: "minimax",
        model: "MiniMax-M3.1-Flash",
        count: 2,
        type: "single",
        difficultyTagId: "12",
        tagIds: [],
        prompt: "出题",
      },
      {
        onQuestion: (item) => questions.push(item.index),
        onDone: (s) => {
          summaries.push(s);
        },
      },
    );

    // 题目是一道道来的，不是一次性全到。
    expect(questions).toEqual([1, 2]);
    expect(summaries).toHaveLength(1);
    expect(summaries[0]?.requested).toBe(2);
    expect(summaries[0]?.succeeded).toBe(2);
  });

  it("事件被网络包劈开也能正确解析", async () => {
    const full = questionEvent(1, 101);
    const cut = Math.floor(full.length / 2);

    const fetchMock = vi.fn(async () =>
      sseResponse([full.slice(0, cut), full.slice(cut), doneEvent()]),
    );
    vi.stubGlobal("fetch", fetchMock);

    const questions: string[] = [];

    await generateAiQuestionsStream(
      {
        provider: "minimax",
        model: "MiniMax-M3.1-Flash",
        count: 1,
        type: "single",
        difficultyTagId: "12",
        tagIds: [],
        prompt: "出题",
      },
      {
        onQuestion: (item) => questions.push(item.stem ?? ""),
      },
    );

    expect(questions).toEqual(["第 1 道"]);
  });

  it("没过校验的题走 onFailed", async () => {
    const fetchMock = vi.fn(async () =>
      sseResponse([
        'event: failed\ndata: {"index":1,"succeeded":false,"questionId":null,"code":null,' +
          '"type":null,"stem":null,"score":null,"errors":["选项：客观题必须填写选项。"]}\n\n',
        'event: done\ndata: {"requested":1,"succeeded":0,"failed":1,"provider":"minimax",' +
          '"providerName":"MiniMax","model":"MiniMax-M3.1-Flash"}\n\n',
      ]),
    );
    vi.stubGlobal("fetch", fetchMock);

    const failures: string[][] = [];

    await generateAiQuestionsStream(
      {
        provider: "minimax",
        model: "MiniMax-M3.1-Flash",
        count: 1,
        type: "single",
        difficultyTagId: "12",
        tagIds: [],
        prompt: "出题",
      },
      {
        onFailed: (item) => failures.push(item.errors),
      },
    );

    expect(failures).toEqual([["选项：客观题必须填写选项。"]]);
  });

  it("流里的错误事件要回调 onError", async () => {
    const fetchMock = vi.fn(async () =>
      sseResponse([
        'event: error\ndata: {"errorCode":27102,"message":"调用 MiniMax 返回 500。"}\n\n',
      ]),
    );
    vi.stubGlobal("fetch", fetchMock);

    const errors: { errorCode: number; message: string }[] = [];

    await generateAiQuestionsStream(
      {
        provider: "minimax",
        model: "MiniMax-M3.1-Flash",
        count: 1,
        type: "single",
        difficultyTagId: "12",
        tagIds: [],
        prompt: "出题",
      },
      {
        onError: (e) => errors.push(e),
      },
    );

    expect(errors).toEqual([{ errorCode: 27102, message: "调用 MiniMax 返回 500。" }]);
  });

  it("心跳事件报出已等待的秒数", async () => {
    // 推理模型要想一阵子才吐第一道题，这期间服务端定时推心跳：
    // 界面据此说「还在想，已等了多久」，而不是干等着像卡死。
    const fetchMock = vi.fn(async () =>
      sseResponse([
        'event: progress\ndata: {"elapsedSeconds":15,"delivered":0,"requested":10}\n\n',
        'event: progress\ndata: {"elapsedSeconds":30,"delivered":0,"requested":10}\n\n',
        questionEvent(1, 101),
        doneEvent(),
      ]),
    );
    vi.stubGlobal("fetch", fetchMock);

    const ticks: number[] = [];

    await generateAiQuestionsStream(
      {
        provider: "minimax",
        model: "MiniMax-M3.1-Flash",
        count: 10,
        type: "single",
        difficultyTagId: "12",
        tagIds: [],
        prompt: "出题",
      },
      {
        onProgress: (progress) => ticks.push(progress.elapsedSeconds),
      },
    );

    expect(ticks).toEqual([15, 30]);
  });

  it("响应不是 2xx 时抛错，并说清是哪个字段不合法", async () => {
    const fetchMock = vi.fn(async () => ({
      ok: false,
      status: 400,
      body: null,
      json: async () => ({
        errorCode: 20001,
        title: "请求参数校验失败。",
        status: 400,
        errors: { Prompt: ["出题要求过长。"], TagIds: ["知识点标签不能超过 5 个。"] },
      }),
    }));
    vi.stubGlobal("fetch", fetchMock);

    // 光一句「请求参数校验失败」没人知道是哪儿错了。
    await expect(
      generateAiQuestionsStream(
        {
          provider: "minimax",
          model: "MiniMax-M3.1-Flash",
          count: 50,
          type: "single",
          difficultyTagId: "12",
          tagIds: [],
          prompt: "出题",
        },
        {},
      ),
    ).rejects.toThrow(/出题要求：出题要求过长。/);
  });

  it("标签主键发的是数字而不是字符串", async () => {
    const fetchMock = vi.fn(async (_url: string | URL | Request, _init?: RequestInit) =>
      sseResponse([doneEvent()]),
    );
    vi.stubGlobal("fetch", fetchMock);

    await generateAiQuestionsStream(
      {
        provider: "minimax",
        model: "MiniMax-M3.1-Flash",
        count: 1,
        type: "single",
        difficultyTagId: "12",
        tagIds: ["34"],
        prompt: "出题",
      },
      {},
    );

    const init = fetchMock.mock.calls[0]?.[1] as RequestInit | undefined;
    const body = JSON.parse(String(init?.body));
    expect(body.difficultyTagId).toBe(12);
    expect(body.tagIds).toEqual([34]);
  });
});

describe("generateAiQuestionsStream · 流没走完时要说清发生了什么", () => {
  // 2026-11-27 公测机上排查过一轮：题目出到一半，界面上就「什么也没有了」——
  // 连接断了、服务重启了、代理超时了，客户端都只是安静地结束，
  // 老师既不知道出了什么事，也不知道已经出了几道。
  const input = {
    provider: "minimax",
    model: "MiniMax-M3.1-Flash",
    count: 2,
    type: "single",
    difficultyTagId: "12",
    tagIds: [],
    prompt: "出题",
  };

  it("流断了没收到「完成」要报错，不能静默结束", async () => {
    const fetchMock = vi.fn(async () => sseResponse([questionEvent(1, 101)]));
    vi.stubGlobal("fetch", fetchMock);

    const questions: number[] = [];

    await expect(
      generateAiQuestionsStream(input, { onQuestion: (item) => questions.push(item.index) }),
    ).rejects.toThrow(/连接中断/);

    // 已经出了的那道题还是收到了——它确实落库了。
    expect(questions).toEqual([1]);
  });

  it("老师取消生成要说清是取消，不是失败", async () => {
    const controller = new AbortController();
    const fetchMock = vi.fn(
      (_url: string, init?: RequestInit) =>
        new Promise<Response>((_resolve, reject) => {
          init?.signal?.addEventListener("abort", () => {
            reject(new DOMException("Aborted", "AbortError"));
          });
        }),
    );
    vi.stubGlobal("fetch", fetchMock);

    const promise = generateAiQuestionsStream(input, {}, controller.signal);
    controller.abort();

    await expect(promise).rejects.toThrow(/已取消生成/);
  });

  it("长时间没有新内容要判超时", async () => {
    vi.useFakeTimers();
    try {
      const fetchMock = vi.fn(
        (_url: string, init?: RequestInit) =>
          new Promise<Response>((_resolve, reject) => {
            init?.signal?.addEventListener("abort", () => {
              reject(new DOMException("Aborted", "AbortError"));
            });
          }),
      );
      vi.stubGlobal("fetch", fetchMock);

      const promise = generateAiQuestionsStream(input, {});
      // 先把断言挂上：定时器一走，promise 当场就拒了，
      // 没人接手的话会被当成「未处理的拒绝」。
      const expectation = expect(promise).rejects.toThrow(/生成超时/);
      await vi.advanceTimersByTimeAsync(AI_GENERATION_IDLE_TIMEOUT_MS + 1);

      await expectation;
    } finally {
      vi.useRealTimers();
    }
  });
});
