using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Exam.Application.Common.Exceptions;
using Exam.Domain.Catalog;
using Exam.Domain.Identity;
using Exam.Infrastructure.Ai;
using Exam.Infrastructure.Identity;
using Exam.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shouldly;
using Testcontainers.PostgreSql;

namespace Exam.Web.FunctionalTests;

/// <summary>
/// AI 生成试题端点。
/// <para>
/// 关键不在「模型有没有被调用」，而在**调用之后**：
/// 通得过校验的题要落成草稿候选题，通不过的不能落库、还要说清哪里不合法，
/// 服务端没配 Key 时要明确告诉用户（而不是一句「生成失败」）。
/// </para>
/// </summary>
public sealed class AiGenerationEndpointTests : IAsyncLifetime
{
    private const string AdminUsername = "aiadmin01";
    private const string AdminPassword = "Passw0rd!";
    private const string MustChangeUsername = "aimustchange01";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("exam")
        .WithUsername("exam_owner")
        .WithPassword("exam_owner_password")
        .Build();

    private ExamWebFactory _factory = null!;
    private HttpClient _client = null!;
    private long _difficultyTagId;
    private long _knowledgeTagId;

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();

        _factory = new ExamWebFactory(_postgres.GetConnectionString());
        _client = _factory.CreateClient();
        _client.BaseAddress = new Uri("http://localhost");

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.MigrateAsync();

        var roleId = await SeedRoleAsync(db);
        await SeedUserAsync(db, AdminUsername, AdminPassword, roleId);
        // 强制改密期间的用户：管理员重置密码或导入名单后就是这样。
        await SeedUserAsync(db, MustChangeUsername, AdminPassword, roleId, mustChangePassword: true);

        var now = DateTimeOffset.UtcNow;
        var difficulty = Tag.Create("difficulty.mid", "中等", TagGroup.Difficulty, 2, null, 0, now);
        var knowledge = Tag.Create("knowledge.tcp", "TCP", TagGroup.KnowledgePoint, null, null, 0, now);
        await db.Tags.AddAsync(difficulty);
        await db.Tags.AddAsync(knowledge);
        await db.SaveChangesAsync();

        _difficultyTagId = difficulty.Id;
        _knowledgeTagId = knowledge.Id;
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    [Fact]
    public async Task 供应商列表给出模型与配置状态()
    {
        await LoginAsync();

        var response = await _client.GetAsync("/api/v1/ai/providers");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var providers = body.GetProperty("providers");

        providers.GetArrayLength().ShouldBe(1);
        var provider = providers[0];
        provider.GetProperty("name").GetString().ShouldBe("stub");
        provider.GetProperty("configured").GetBoolean().ShouldBeTrue();
        provider.GetProperty("defaultModel").GetString().ShouldBe("stub-model");
        provider.GetProperty("models").GetArrayLength().ShouldBe(2);
    }

    [Fact]
    public async Task 生成试题_通过校验的题落成草稿候选题()
    {
        await LoginAsync();

        // 实测 MiniMax 的返回形状：选项是对象映射，不是数组。
        _factory.AiProvider.Content = """
            [{"stem":"TCP 建立连接时采用三次握手，其主要目的是：","type":"single","options":{"A":"提高可靠性","B":"确认双方的收发能力"},"answer":"B","analysis":"三次握手确认双方收发能力。"}]
            """;

        var response = await _client.PostAsJsonAsync(
            "/api/v1/ai/generations",
            new
            {
                provider = "stub",
                model = "stub-model",
                count = 1,
                type = "single",
                difficultyTagId = _difficultyTagId,
                tagIds = new[] { _knowledgeTagId },
                prompt = "围绕 TCP 三次握手出单选题",
            });

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("succeeded").GetInt32().ShouldBe(1);
        body.GetProperty("failed").GetInt32().ShouldBe(0);

        var item = body.GetProperty("items")[0];
        item.GetProperty("succeeded").GetBoolean().ShouldBeTrue();
        item.GetProperty("stem").GetString()!.ShouldContain("三次握手");

        // 题目落库了：草稿、来源是 generated、挂着难度与知识点。
        var questions = await _client.GetAsync("/api/v1/questions?status=draft");
        questions.StatusCode.ShouldBe(HttpStatusCode.OK);

        var list = await questions.Content.ReadFromJsonAsync<JsonElement>();
        list.GetProperty("total").GetInt32().ShouldBe(1);

        var question = list.GetProperty("items")[0];
        question.GetProperty("status").GetString().ShouldBe("draft");
        question.GetProperty("source").GetString().ShouldBe("generated");
        question.GetProperty("difficultyTagId").GetInt64().ShouldBe(_difficultyTagId);
        question.GetProperty("tagIds").EnumerateArray().Select(t => t.GetInt64()).ShouldContain(_knowledgeTagId);
    }

    [Fact]
    public async Task 生成试题_通不过校验的题不落库并说明原因()
    {
        await LoginAsync();

        // 多选题却只有一个正确答案：解析能过，发布校验过不去。
        _factory.AiProvider.Content = """
            [{"stem":"多选题只有一个正确答案","type":"multi","options":{"A":"甲","B":"乙"},"answer":"A"}]
            """;

        var response = await _client.PostAsJsonAsync(
            "/api/v1/ai/generations",
            new
            {
                provider = "stub",
                model = "stub-model",
                count = 1,
                type = "multi",
                difficultyTagId = _difficultyTagId,
                tagIds = Array.Empty<long>(),
                prompt = "围绕 TCP 出多选题",
            });

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("succeeded").GetInt32().ShouldBe(0);
        body.GetProperty("failed").GetInt32().ShouldBe(1);

        var item = body.GetProperty("items")[0];
        item.GetProperty("succeeded").GetBoolean().ShouldBeFalse();
        item.GetProperty("errors").EnumerateArray().First().GetString()!.ShouldContain("正确选项");

        // 通不过的题不落库。
        var questions = await _client.GetAsync("/api/v1/questions?status=draft");
        var list = await questions.Content.ReadFromJsonAsync<JsonElement>();
        list.GetProperty("total").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task 生成试题_出题要求与难度知识点传给模型()
    {
        await LoginAsync();

        _factory.AiProvider.Content = "[]";

        await _client.PostAsJsonAsync(
            "/api/v1/ai/generations",
            new
            {
                provider = "stub",
                model = "stub-model-fast",
                count = 2,
                type = "single",
                difficultyTagId = _difficultyTagId,
                tagIds = new[] { _knowledgeTagId },
                prompt = "围绕 TCP 三次握手出单选题",
            });

        var request = _factory.AiProvider.LastRequest;
        request.ShouldNotBeNull();
        request!.Prompt.ShouldBe("围绕 TCP 三次握手出单选题");
        request.Count.ShouldBe(2);
        request.Type.ShouldBe(QuestionType.Single);
        request.DifficultyName.ShouldBe("中等");
        request.KnowledgePointNames.ShouldContain("TCP");
    }

    [Fact]
    public async Task 服务端未配置APIKey时明确报422()
    {
        await LoginAsync();

        _factory.AiProvider.IsConfigured = false;

        var response = await _client.PostAsJsonAsync(
            "/api/v1/ai/generations",
            new
            {
                provider = "stub",
                model = "stub-model",
                count = 1,
                type = "single",
                difficultyTagId = _difficultyTagId,
                tagIds = Array.Empty<long>(),
                prompt = "出题",
            });

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("errorCode").GetInt32().ShouldBe(27101);
    }

    [Fact]
    public async Task 流式生成_题目一道道回来且事件到达时已落库()
    {
        await LoginAsync();

        // 两道题：能看出「一道道来」，而不是等整批出完才一次性推。
        _factory.AiProvider.Content = """
            [{"stem":"TCP 建立连接时采用三次握手，其主要目的是：","type":"single","options":{"A":"提高可靠性","B":"确认双方的收发能力"},"answer":"B"},
             {"stem":"TCP 可靠传输依赖滑动窗口机制，其作用是：","type":"single","options":{"A":"流量控制","B":"拥塞控制"},"answer":"A"}]
            """;

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/ai/generations/stream")
        {
            Content = JsonContent.Create(new
            {
                provider = "stub",
                model = "stub-model",
                count = 2,
                type = "single",
                difficultyTagId = _difficultyTagId,
                tagIds = new[] { _knowledgeTagId },
                prompt = "围绕 TCP 出单选题",
            }),
        };

        // 不等整个响应体：题目一道道来，事件就该一道道到。
        var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        response.Content.Headers.ContentType!.MediaType.ShouldBe("text/event-stream");

        var events = new List<(string Name, string Data)>();

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var reader = new StreamReader(stream);

        var buffer = new StringBuilder();
        string? line;
        while ((line = await reader.ReadLineAsync()) != null)
        {
            if (line.Length > 0)
            {
                buffer.AppendLine(line);
                continue;
            }

            if (buffer.Length == 0)
            {
                continue;
            }

            var block = buffer.ToString();
            buffer.Clear();

            var name = block.Split('\n')
                .FirstOrDefault(l => l.StartsWith("event:", StringComparison.Ordinal))?
                .Substring("event:".Length).Trim() ?? string.Empty;
            var data = string.Join(
                "\n",
                block.Split('\n')
                    .Where(l => l.StartsWith("data:", StringComparison.Ordinal))
                    .Select(l => l.Substring("data:".Length).TrimStart()));

            events.Add((name, data));

            // 关键断言：**事件到达时这道题已经在库里**。
            // 顺序反了的话，界面上会出现「已生成」但刷新就没了的题。
            if (name == "question")
            {
                var item = JsonDocument.Parse(data).RootElement;
                var questionId = item.GetProperty("questionId").GetInt64();

                using var scope = _factory.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var saved = await db.Questions.FirstOrDefaultAsync(q => q.Id == questionId);

                saved.ShouldNotBeNull($"事件里的题目 {questionId} 还没落库。");
                saved!.Source.ShouldBe(QuestionSource.Generated);
            }
        }

        // 两道题各一条事件，最后一条是「完成」。
        events.Count.ShouldBe(3);
        events[0].Name.ShouldBe("question");
        events[1].Name.ShouldBe("question");
        events[2].Name.ShouldBe("done");

        var done = JsonDocument.Parse(events[2].Data).RootElement;
        done.GetProperty("requested").GetInt32().ShouldBe(2);
        done.GetProperty("succeeded").GetInt32().ShouldBe(2);
        done.GetProperty("failed").GetInt32().ShouldBe(0);

        // 两道题都进了候选题队列。
        var questions = await _client.GetAsync("/api/v1/questions?status=draft");
        var list = await questions.Content.ReadFromJsonAsync<JsonElement>();
        list.GetProperty("total").GetInt32().ShouldBe(2);
    }

    [Fact]
    public async Task 生成到指定题库的题会挂到那个题库上()
    {
        await LoginAsync();

        // 题库：生成的题要挂上去。
        // 不挂的话，候选题队列（按题库筛）里一个都看不见它们——
        // 老师明明生成了，队列却显示 0 道待审核。
        long bankId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var bank = QuestionBank.Create(
                "生成测试题库",
                "AI 生成的题落在这里",
                DateTimeOffset.UtcNow);
            await db.QuestionBanks.AddAsync(bank);
            await db.SaveChangesAsync();
            bankId = bank.Id;
        }

        _factory.AiProvider.Content = """
            [{"stem":"TCP 建立连接时采用三次握手，其主要目的是：","type":"single","options":{"A":"提高可靠性","B":"确认双方的收发能力"},"answer":"B"}]
            """;

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/ai/generations/stream")
        {
            Content = JsonContent.Create(new
            {
                provider = "stub",
                model = "stub-model",
                count = 1,
                type = "single",
                difficultyTagId = _difficultyTagId,
                tagIds = new[] { _knowledgeTagId },
                prompt = "围绕 TCP 出单选题",
                bankId,
            }),
        };

        var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        using var checkScope = _factory.Services.CreateScope();
        var checkDb = checkScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var question = await checkDb.Questions.FirstAsync(q => q.Source == QuestionSource.Generated);
        var loadedBank = await checkDb.QuestionBanks
            .Include(b => b.Items)
            .FirstAsync(b => b.Id == bankId);

        // 题挂在题库上了。
        loadedBank.QuestionIds.ShouldContain(question.Id);

        // 题库里的题目列表（候选题队列就是按它筛的）能查到这个题。
        var listed = await _client.GetAsync($"/api/v1/questions?bankId={bankId}&status=draft");
        var list = await listed.Content.ReadFromJsonAsync<JsonElement>();
        list.GetProperty("total").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task 流式生成_参数不合法按同一套规则拒绝()
    {
        await LoginAsync();

        _factory.AiProvider.Content = "[]";

        // 一次最多 10 道：超了直接拒，不去调模型。
        var response = await _client.PostAsJsonAsync(
            "/api/v1/ai/generations/stream",
            new
            {
                provider = "stub",
                model = "stub-model",
                count = 50,
                type = "single",
                difficultyTagId = _difficultyTagId,
                tagIds = Array.Empty<long>(),
                prompt = "出题",
            });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("errorCode").GetInt32().ShouldBe(20001);
        body.GetProperty("errors").GetProperty("Count")[0].GetString()!.ShouldContain("10");
    }

    [Fact]
    public async Task 强制改密期间_流式与非流式两个端点都拒绝()
    {
        // 流式端点绕过了 MediatR 管道，管道里的授权行为够不着它——
        // 自己不拦的话，同一个用户在「生成试题」上能过、在别的接口上被拦，
        // 两个入口对同一个用户给出的结论就不一样了。
        await LoginAsync(MustChangeUsername, AdminPassword);

        var payload = new
        {
            provider = "stub",
            model = "stub-model",
            count = 1,
            type = "single",
            difficultyTagId = _difficultyTagId,
            tagIds = new[] { _knowledgeTagId },
            prompt = "围绕 TCP 出单选题",
        };

        var stream = await _client.PostAsJsonAsync("/api/v1/ai/generations/stream", payload);
        stream.StatusCode.ShouldBe(
            HttpStatusCode.Forbidden,
            await stream.Content.ReadAsStringAsync());

        var normal = await _client.PostAsJsonAsync("/api/v1/ai/generations", payload);
        normal.StatusCode.ShouldBe(
            HttpStatusCode.Forbidden,
            await normal.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task 流式生成_模型还在想的时候推心跳()
    {
        await LoginAsync();

        // 心跳间隔调成 1 秒：测试里等不了 15 秒。
        var options = _factory.Services.GetRequiredService<IOptionsMonitor<AiGenerationOptions>>();
        options.CurrentValue.HeartbeatSeconds = 1;

        // 模型「想」2.5 秒才吐第一段：这段时间流里只有心跳。
        _factory.AiProvider.DelayBeforeContent = TimeSpan.FromSeconds(2.5);
        _factory.AiProvider.Content = """
            [{"stem":"TCP 建立连接时采用三次握手，其主要目的是：","type":"single","options":{"A":"提高可靠性","B":"确认双方的收发能力"},"answer":"B"}]
            """;

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/ai/generations/stream")
        {
            Content = JsonContent.Create(new
            {
                provider = "stub",
                model = "stub-model",
                count = 1,
                type = "single",
                difficultyTagId = _difficultyTagId,
                tagIds = new[] { _knowledgeTagId },
                prompt = "围绕 TCP 出单选题",
            }),
        };

        var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var events = await ReadEventsAsync(response);

        // 心跳在题目之前到：不然界面上的空闲超时（前端 120 秒）会先掐断，
        // 老师看着就是「生成到一半没反应」——其实模型还在算。
        events[0].Name.ShouldBe("progress");

        var progress = JsonDocument.Parse(events[0].Data).RootElement;
        progress.GetProperty("delivered").GetInt32().ShouldBe(0);
        progress.GetProperty("requested").GetInt32().ShouldBe(1);
        progress.GetProperty("elapsedSeconds").GetInt32().ShouldBeGreaterThanOrEqualTo(1);

        // 题目与完成事件照旧。
        events.ShouldContain(e => e.Name == "question");
        events[^1].Name.ShouldBe("done");
    }

    [Fact]
    public async Task 流式生成_模型服务报错时推error事件()
    {
        await LoginAsync();

        // 模型服务报错（这里模拟「输出被长度上限截断」）：
        // 流一开始 HTTP 状态码就发出去了，改不了，只能推一条 error 事件。
        _factory.AiProvider.ThrowOnStream = () => new AiGenerationFailedException(
            "模型输出被长度上限截断（max_tokens=32768），题目没出全。");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/ai/generations/stream")
        {
            Content = JsonContent.Create(new
            {
                provider = "stub",
                model = "stub-model",
                count = 1,
                type = "single",
                difficultyTagId = _difficultyTagId,
                tagIds = new[] { _knowledgeTagId },
                prompt = "围绕 TCP 出单选题",
            }),
        };

        var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var events = await ReadEventsAsync(response);

        var errors = events.Where(e => e.Name == "error").ToList();
        errors.Count.ShouldBe(1);

        var payload = JsonDocument.Parse(errors[0].Data).RootElement;

        // 原因要说给老师听：「被截断了」，不是「生成失败」。
        payload.GetProperty("message").GetString().ShouldNotBeNull().ShouldContain("截断");
        payload.GetProperty("errorCode").GetInt32().ShouldBe(27102);
    }

    /// <summary>把 SSE 响应读成一串事件（名字 + 载荷）。</summary>
    private static async Task<List<(string Name, string Data)>> ReadEventsAsync(
        HttpResponseMessage response)
    {
        var events = new List<(string Name, string Data)>();

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var reader = new StreamReader(stream);

        var buffer = new StringBuilder();
        string? line;
        while ((line = await reader.ReadLineAsync()) != null)
        {
            if (line.Length > 0)
            {
                buffer.AppendLine(line);
                continue;
            }

            if (buffer.Length == 0)
            {
                continue;
            }

            var block = buffer.ToString();
            buffer.Clear();

            var name = block.Split('\n')
                .FirstOrDefault(l => l.StartsWith("event:", StringComparison.Ordinal))?
                .Substring("event:".Length).Trim() ?? string.Empty;
            var data = string.Join(
                "\n",
                block.Split('\n')
                    .Where(l => l.StartsWith("data:", StringComparison.Ordinal))
                    .Select(l => l.Substring("data:".Length).TrimStart()));

            events.Add((name, data));
        }

        return events;
    }

    private async Task LoginAsync(
        string username = AdminUsername,
        string password = AdminPassword)
    {
        var response = await _client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new { username, password });

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        _client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", body.GetProperty("accessToken").GetString());
    }

    private static async Task<long> SeedRoleAsync(AppDbContext db)
    {
        var now = DateTimeOffset.UtcNow;
        var role = Role.Create("ai_admin", "AI 生成管理员", now);
        await db.Roles.AddAsync(role);
        await db.SaveChangesAsync();

        string[] codes =
        [
            PermissionCatalog.AiGenerate,
            PermissionCatalog.QuestionRead,
            PermissionCatalog.QuestionWrite,
            PermissionCatalog.TagRead,
            PermissionCatalog.BankWrite,
        ];

        foreach (var code in codes)
        {
            var permission = await db.Permissions.FirstOrDefaultAsync(p => p.Code == code);
            if (permission is null)
            {
                permission = Permission.Create(code, code, code.Split(':')[0]);
                await db.Permissions.AddAsync(permission);
                await db.SaveChangesAsync();
            }

            await db.RolePermissions.AddAsync(RolePermission.Create(role.Id, permission.Id, now));
        }

        await db.SaveChangesAsync();
        return role.Id;
    }

    private static async Task SeedUserAsync(
        AppDbContext db,
        string username,
        string password,
        long roleId,
        bool mustChangePassword = false)
    {
        var verifier = new Pbkdf2PasswordVerifier();
        var now = DateTimeOffset.UtcNow;

        var user = User.Register(username, username, verifier.Hash(password), now);
        if (mustChangePassword)
        {
            user.MarkMustChangePassword(now);
        }
        await db.Users.AddAsync(user);
        await db.SaveChangesAsync();

        await db.UserRoles.AddAsync(UserRole.Create(user.Id, roleId, null, now));
        await db.SaveChangesAsync();
    }
}
