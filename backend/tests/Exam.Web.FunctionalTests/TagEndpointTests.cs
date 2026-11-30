using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Exam.Domain.Audit;
using Exam.Domain.Identity;
using Exam.Infrastructure.Identity;
using Exam.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Testcontainers.PostgreSql;

namespace Exam.Web.FunctionalTests;

/// <summary>
/// 标签端点的端到端测试：真实 PostgreSQL 17 容器 + 真实 HTTP 管线 + 真实鉴权。
/// </summary>
public sealed class TagEndpointTests : IAsyncLifetime
{
    private const string AdminUsername = "tagadmin01";
    private const string AdminPassword = "Passw0rd!";
    private const string ReaderUsername = "tagreader01";
    private const string ReaderPassword = "Passw0rd!";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("exam")
        .WithUsername("exam_owner")
        .WithPassword("exam_owner_password")
        .Build();

    private ExamWebFactory _factory = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();

        _factory = new ExamWebFactory(_postgres.GetConnectionString());
        _client = _factory.CreateClient();
        _client.BaseAddress = new Uri("http://localhost");

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.MigrateAsync();

        await SeedUserAsync(db, AdminUsername, AdminPassword, [PermissionCatalog.TagRead, PermissionCatalog.TagWrite]);
        await SeedUserAsync(db, ReaderUsername, ReaderPassword, [PermissionCatalog.TagRead]);
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    [Fact]
    public async Task 新建标签_写审计日志()
    {
        var token = await LoginAsync(AdminUsername, AdminPassword);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var create = await _client.PostAsJsonAsync(
            "/api/v1/tags",
            new { code = "audit.math", name = "留痕标签", group = "domain" });

        create.StatusCode.ShouldBe(HttpStatusCode.OK);

        // 标签创建要留痕：拦截器只记修改与删除，创建得显式写。
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.Set<AuditLog>()
            .Where(l => l.Action == "tag.create")
            .OrderBy(l => l.OccurredAt)
            .LastOrDefaultAsync();

        row.ShouldNotBeNull();
        row!.OperatorName.ShouldBe(AdminUsername);
        row.TargetType.ShouldBe("tag");
        row.Summary.ShouldContain("audit.math");
    }

    [Fact]
    public async Task 未认证访问标签_返回401()
    {
        var response = await _client.GetAsync("/api/v1/tags");

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task 无标签写权限的用户新建标签_返回403()
    {
        var token = await LoginAsync(ReaderUsername, ReaderPassword);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var response = await _client.PostAsJsonAsync(
            "/api/v1/tags",
            new { code = "forbidden.math", name = "越权标签", group = "domain" });

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task 新建标签_成功并可按维度查回()
    {
        var token = await LoginAsync(AdminUsername, AdminPassword);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var create = await _client.PostAsJsonAsync(
            "/api/v1/tags",
            new { code = "math.limit", name = "极限", group = "domain", sortOrder = 1 });

        create.StatusCode.ShouldBe(HttpStatusCode.OK);

        var created = await create.Content.ReadFromJsonAsync<JsonElement>();
        created.GetProperty("code").GetString().ShouldBe("math.limit");
        created.GetProperty("group").GetString().ShouldBe("domain");
        created.GetProperty("groupLabel").GetString().ShouldBe("领域");
        var id = created.GetProperty("id").GetInt64();

        var list = await _client.GetAsync("/api/v1/tags?group=domain");
        list.StatusCode.ShouldBe(HttpStatusCode.OK);

        var body = await list.Content.ReadFromJsonAsync<JsonElement>();
        var groups = body.GetProperty("groups");
        groups.GetArrayLength().ShouldBe(1);
        groups[0].GetProperty("group").GetString().ShouldBe("domain");
        groups[0].GetProperty("tags")[0].GetProperty("name").GetString().ShouldBe("极限");

        // 子标签挂在父标签下，后代展开要能命中
        var child = await _client.PostAsJsonAsync(
            "/api/v1/tags",
            new { code = "math.limit.one", name = "单侧极限", group = "domain", parentId = id, sortOrder = 2 });
        child.StatusCode.ShouldBe(HttpStatusCode.OK);

        var descendants = await _client.GetAsync($"/api/v1/tags/{id}/descendants");
        descendants.StatusCode.ShouldBe(HttpStatusCode.OK);

        var descendantBody = await descendants.Content.ReadFromJsonAsync<JsonElement>();
        descendantBody.GetProperty("ids").GetArrayLength().ShouldBe(2);
    }

    [Fact]
    public async Task 缺必填字段_返回400并按契约带错误码与中文字段错误()
    {
        // 模型绑定失败（缺 code / group）原本走 ASP.NET Core 的自动 400：
        // 英文的 ValidationProblemDetails，既没有 errorCode 也没有 traceId，
        // 跟 05-api.md §1.2 的错误契约对不上，界面上只能显示一句英文。
        var token = await LoginAsync(AdminUsername, AdminPassword);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var response = await _client.PostAsJsonAsync(
            "/api/v1/tags",
            new { name = "缺字段的标签" });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("errorCode").GetInt32().ShouldBe(20001);
        problem.GetProperty("traceId").GetString().ShouldNotBeNullOrWhiteSpace();

        var errors = problem.GetProperty("errors");
        errors.GetProperty("Code")[0].GetString().ShouldBe("不能为空。");
        errors.GetProperty("Group")[0].GetString().ShouldBe("不能为空。");
    }

    [Fact]
    public async Task 难度标签缺少等级_返回422并带错误码()
    {
        var token = await LoginAsync(AdminUsername, AdminPassword);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var response = await _client.PostAsJsonAsync(
            "/api/v1/tags",
            new { code = "difficulty.noLevel", name = "缺等级", group = "difficulty" });

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("errorCode").GetInt32().ShouldBe(20005);
    }

    [Fact]
    public async Task 删除有子标签的标签_返回422()
    {
        var token = await LoginAsync(AdminUsername, AdminPassword);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var parent = await _client.PostAsJsonAsync(
            "/api/v1/tags",
            new { code = "org.cs", name = "计算机学院", group = "organization", sortOrder = 0 });
        var parentId = (await parent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();

        var child = await _client.PostAsJsonAsync(
            "/api/v1/tags",
            new { code = "org.cs.major", name = "计算机科学与技术", group = "organization", parentId = parentId, sortOrder = 1 });
        var childBody = await child.Content.ReadAsStringAsync();
        child.StatusCode.ShouldBe(HttpStatusCode.OK, childBody);

        var delete = await _client.DeleteAsync($"/api/v1/tags/{parentId}");
        delete.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var problem = await delete.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("errorCode").GetInt32().ShouldBe(22101);
    }

    private async Task<string> LoginAsync(string username, string password)
    {
        var response = await _client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new { username, password });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("accessToken").GetString()!;
    }

    private static async Task SeedUserAsync(
        AppDbContext db,
        string username,
        string password,
        IReadOnlyCollection<string> permissionCodes)
    {
        var verifier = new Pbkdf2PasswordVerifier();
        var now = DateTimeOffset.UtcNow;

        var user = User.Register(username, username, verifier.Hash(password), now);
        await db.Users.AddAsync(user);
        await db.SaveChangesAsync();

        var role = Role.CreateSystem($"role_{username}", username, now);
        await db.Roles.AddAsync(role);
        await db.SaveChangesAsync();

        foreach (var code in permissionCodes)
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

        await db.UserRoles.AddAsync(UserRole.Create(user.Id, role.Id, null, now));
        await db.SaveChangesAsync();
    }
}
