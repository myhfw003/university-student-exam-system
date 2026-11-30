/* ==========================================================================
   HTTP 客户端的查询参数拼装
   --------------------------------------------------------------------------
   重点是**数组参数怎么发**：服务端的 `long[]` 只认重复参数
   （`tagIds=1&tagIds=2`），逗号分隔（`tagIds=1,2`）会被判成非法值。
   拼错这一处，按标签筛选的请求就整条 400。
   ========================================================================== */

import { afterEach, describe, expect, it, vi } from "vitest";
import { createHttpClient, HttpError } from "../httpClient";

/** 抓下来的请求地址。 */
function captureUrl(): { urls: string[] } {
  const urls: string[] = [];
  vi.stubGlobal(
    "fetch",
    vi.fn(async (input: RequestInfo | URL) => {
      urls.push(String(input));
      return new Response("{}", { status: 200, headers: { "Content-Type": "application/json" } });
    }),
  );
  return { urls };
}

afterEach(() => {
  vi.unstubAllGlobals();
});

describe("httpClient · 查询参数", () => {
  it("数组参数按重复参数发出", async () => {
    const { urls } = captureUrl();
    const client = createHttpClient({ baseUrl: "/api/v1", getAuthToken: () => null });

    await client.get("/questions", { query: { tagIds: ["8", "9"] } });

    expect(urls[0]).toBe("/api/v1/questions?tagIds=8&tagIds=9");
  });

  it("数组与其它参数混排时都带上", async () => {
    const { urls } = captureUrl();
    const client = createHttpClient({ baseUrl: "/api/v1", getAuthToken: () => null });

    await client.get("/questions", {
      query: { tagIds: ["8", "9"], page: 1, includeDescendants: true },
    });

    expect(urls[0]).toContain("tagIds=8");
    expect(urls[0]).toContain("tagIds=9");
    expect(urls[0]).toContain("page=1");
    expect(urls[0]).toContain("includeDescendants=true");
  });

  it("空值不发给服务端", async () => {
    const { urls } = captureUrl();
    const client = createHttpClient({ baseUrl: "/api/v1", getAuthToken: () => null });

    await client.get("/questions", { query: { tagIds: [], keyword: undefined, bankId: null } });

    expect(urls[0]).toBe("/api/v1/questions");
  });
});

describe("httpClient · 校验失败时说清是哪个字段错了", () => {
  // 2026-11-26 公测机上老师点「生成候选题」收到 400，界面上只有一句
  // 「请求参数校验失败」——既不知道是数量超了还是标签选多了，排查只能靠猜。
  // AI 那一屏后来单独处理了，别的接口却还落在这句笼统的话上：
  // 服务端明明在 `errors` 里说了是哪个字段、为什么，全被丢掉了。
  function stubFailure(body: unknown): void {
    vi.stubGlobal(
      "fetch",
      vi.fn(
        async () =>
          new Response(JSON.stringify(body), {
            status: 400,
            headers: { "Content-Type": "application/problem+json" },
          }),
      ),
    );
  }

  async function failureMessage(body: unknown): Promise<string> {
    stubFailure(body);
    const client = createHttpClient({ baseUrl: "/api/v1", getAuthToken: () => null });

    const error = await client.post("/auth/login", {}).catch((caught: unknown) => caught);

    expect(error).toBeInstanceOf(HttpError);
    return (error as HttpError).message;
  }

  it("把字段级错误翻成中文", async () => {
    const message = await failureMessage({
      title: "请求参数校验失败。",
      status: 400,
      errorCode: 20001,
      errors: { Password: ["请输入密码。"] },
    });

    expect(message).toBe("密码：请输入密码。");
  });

  it("没有字段级错误时才用错误码的说法", async () => {
    const message = await failureMessage({
      title: "请求参数校验失败。",
      status: 400,
      errorCode: 20001,
    });

    expect(message).toBe("请求参数校验失败");
  });

  it("认不出的字段名原样带出来，不吞掉", async () => {
    const message = await failureMessage({
      status: 400,
      errorCode: 20001,
      errors: { SomethingNew: ["出了点问题。"] },
    });

    expect(message).toBe("SomethingNew：出了点问题。");
  });

  it("字段级错误里的原始信息仍然留在错误对象上", async () => {
    stubFailure({
      status: 400,
      errorCode: 20001,
      errors: { Password: ["请输入密码。"] },
    });
    const client = createHttpClient({ baseUrl: "/api/v1", getAuthToken: () => null });

    const error = (await client.post("/auth/login", {}).catch((caught: unknown) => caught)) as HttpError;

    expect(error.problem.errors).toEqual({ Password: ["请输入密码。"] });
    expect(error.problem.errorCode).toBe(20001);
  });
});
