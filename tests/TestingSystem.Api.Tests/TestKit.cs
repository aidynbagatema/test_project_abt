using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TestingSystem.Api;
using TestingSystem.Domain;
using TestingSystem.Infrastructure;

namespace TestingSystem.Api.Tests;

public sealed class TestClock : TimeProvider
{
    private DateTimeOffset _now = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => _now;
    public DateTime Now => _now.UtcDateTime;
    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>Приложение целиком с отдельной SQLite-базой и управляемыми часами.</summary>
public class ApiFactory : WebApplicationFactory<Program>
{
    public const string AdminPassword = "Admin#Pass12345";
    public readonly TestClock Clock = new();
    public readonly string DbPath = Path.Combine(Path.GetTempPath(), "ts-test-" + Guid.NewGuid().ToString("N") + ".db");
    public readonly string BackupDir = Path.Combine(Path.GetTempPath(), "ts-bk-" + Guid.NewGuid().ToString("N"));
    public int LoginLimit { get; init; } = 100_000;

    public ApiFactory()
    {
        // Cookie ведём вручную: контейнер HttpClient подмешивал бы свежий refresh-токен вместо проверяемого.
        ClientOptions.HandleCookies = false;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = $"Data Source={DbPath};Pooling=False",
            ["TS_ENCRYPTION_KEY"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["TS_SIGNING_KEY"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["TS_AUDIT_KEY"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["TS_JWT_KEY"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["TS_ADMIN_PASSWORD"] = AdminPassword,
            ["Backup:OnStartup"] = "false",
            ["Backup:Directory"] = BackupDir,
            ["RateLimit:LoginPerMinute"] = LoginLimit.ToString(),
            ["RateLimit:AnswersPerMinute"] = "100000",
            ["Diagnostics:EnableFailEndpoint"] = "true",
        }));
        builder.ConfigureServices(s =>
        {
            s.RemoveAll<TimeProvider>();
            s.AddSingleton<TimeProvider>(Clock);
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        SqliteConnection.ClearAllPools();
        try { File.Delete(DbPath); } catch { /* временный файл */ }
        try { if (Directory.Exists(BackupDir)) Directory.Delete(BackupDir, true); } catch { }
    }

    public async Task WithDbAsync(Func<AppDbContext, Task> action)
    {
        using var scope = Services.CreateScope();
        await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    /// <summary>Прямой SQL к файлу БД — имитация злоумышленника с доступом к хранилищу, но без ключей.</summary>
    public int RawExec(string sql, params (string, object)[] args)
    {
        using var c = new SqliteConnection($"Data Source={DbPath};Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
        return cmd.ExecuteNonQuery();
    }

    public List<string> RawQuery(string sql, params (string, object)[] args)
    {
        using var c = new SqliteConnection($"Data Source={DbPath};Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
        using var r = cmd.ExecuteReader();
        var rows = new List<string>();
        while (r.Read())
            rows.Add(string.Join("|", Enumerable.Range(0, r.FieldCount).Select(i => r.IsDBNull(i) ? "" : r.GetValue(i).ToString())));
        return rows;
    }
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public static Task<T> Read<T>(this HttpResponseMessage r) => r.Content.ReadFromJsonAsync<T>(Options)!;
    public static Task<HttpResponseMessage> PostJ<T>(this HttpClient c, string url, T body) => c.PostAsJsonAsync(url, body, Options);
    public static Task<HttpResponseMessage> PutJ<T>(this HttpClient c, string url, T body) => c.PutAsJsonAsync(url, body, Options);
}

public sealed record Session(HttpClient Client, string Login, string AccessToken, string? RefreshCookie, Guid UserId, string DeviceId);

public static class Kit
{
    public static async Task<HttpResponseMessage> RawLogin(this ApiFactory f, string login, string password)
    {
        using var c = f.CreateClient();
        return await c.PostJ("/api/auth/login", new LoginRequest(login, password));
    }

    public static string? RefreshCookieOf(HttpResponseMessage resp)
    {
        if (!resp.Headers.TryGetValues("Set-Cookie", out var cookies)) return null;
        var c = cookies.FirstOrDefault(x => x.StartsWith("refresh_token=", StringComparison.Ordinal));
        return c?.Split(';')[0]["refresh_token=".Length..];
    }

    public static async Task<Session> LoginAs(this ApiFactory f, string login, string password, string? deviceId = null)
    {
        var resp = await f.RawLogin(login, password);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var body = await resp.Read<LoginResponse>();
        var client = f.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.AccessToken);
        var device = deviceId ?? Guid.NewGuid().ToString("N");
        client.DefaultRequestHeaders.Add("X-Device-Id", device);
        return new Session(client, login, body.AccessToken, RefreshCookieOf(resp), body.User.Id, device);
    }

    public static Task<Session> Admin(this ApiFactory f) => f.LoginAs("admin", ApiFactory.AdminPassword);
    public static Task<Session> Teacher(this ApiFactory f) => f.LoginAs("teacher1", "Teacher#12345");
    public static Task<Session> DemoStudent(this ApiFactory f) => f.LoginAs("student1", "Student#12345");

    public static HttpRequestMessage WithRefresh(string url, string? cookie, bool csrf = true)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url);
        if (cookie != null) req.Headers.Add("Cookie", "refresh_token=" + cookie);
        if (csrf) req.Headers.Add("X-Requested-With", "XMLHttpRequest");
        return req;
    }

    public const string StrongPassword = "Str0ng#Passw0rd";

    public static async Task<UserDto> CreateUser(this Session admin, string login, Role role, string? fullName = null, string? password = null)
    {
        var r = await admin.Client.PostJ("/api/users", new CreateUserRequest(login, fullName ?? login, role, password ?? StrongPassword));
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return await r.Read<UserDto>();
    }

    public static string Uniq(string prefix) => prefix + Guid.NewGuid().ToString("N")[..8];

    public static async Task CheckAudit(this Session admin, Action<List<string>> check)
    {
        var r = await admin.Client.GetAsync("/api/audit?take=200");
        using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        check(doc.RootElement.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("action").GetString()!).ToList());
    }
}

/// <summary>Готовый учебный сценарий: тест из трёх вопросов (single, multiple, text), назначенный группе.</summary>
public sealed class Scenario
{
    public required ApiFactory F;
    public required Session Teacher;
    public required Session Admin;
    public required Guid GroupId;
    public required Guid TestId;
    public required List<QuestionDto> Questions;
    public decimal MaxScore => Questions.Sum(q => q.Points);

    public static async Task<Scenario> Create(ApiFactory f, int maxAttempts = 1, int duration = 30,
        TimeSpan? fromOffset = null, TimeSpan? toOffset = null, bool assign = true)
    {
        var teacher = await f.Teacher();
        var admin = await f.Admin();
        var tag = Kit.Uniq("");

        var q1 = await CreateQuestion(teacher, new QuestionInput(QuestionType.Single, $"Столица Франции? {tag}", null, 1m, new()
            { new("Берлин", false), new("Париж", true), new("Рим", false) }));
        var q2 = await CreateQuestion(teacher, new QuestionInput(QuestionType.Multiple, $"Чётные числа? {tag}", null, 2m, new()
            { new("1", false), new("2", true), new("3", false), new("4", true) }));
        var q3 = await CreateQuestion(teacher, new QuestionInput(QuestionType.Text, $"Столица России? {tag}", "Москва", 1m, null));

        var groups = await (await teacher.Client.GetAsync("/api/groups")).Read<List<GroupDto>>();
        var group = groups.First(g => g.Name == "Группа-101");

        var now = f.Clock.Now;
        var create = await teacher.Client.PostJ("/api/tests", new TestInput($"Тест {tag}", duration, maxAttempts,
            now + (fromOffset ?? TimeSpan.FromHours(-1)), now + (toOffset ?? TimeSpan.FromDays(1)),
            new() { q1.Id, q2.Id, q3.Id }));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var test = await create.Read<TestDto>();

        if (assign)
        {
            var a = await teacher.Client.PutJ($"/api/tests/{test.Id}/assignments", new AssignRequest(new() { group.Id }));
            Assert.Equal(HttpStatusCode.OK, a.StatusCode);
        }
        return new Scenario { F = f, Teacher = teacher, Admin = admin, GroupId = group.Id, TestId = test.Id, Questions = new() { q1, q2, q3 } };
    }

    public static async Task<QuestionDto> CreateQuestion(Session teacher, QuestionInput input)
    {
        var r = await teacher.Client.PostJ("/api/questions", input);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return await r.Read<QuestionDto>();
    }

    /// <summary>Создаёт студента и включает его в группу сценария.</summary>
    public async Task<Session> NewStudent(string? prefix = null)
    {
        var login = Kit.Uniq(prefix ?? "stud");
        var user = await Admin.CreateUser(login, Role.Student);
        var groups = await (await Admin.Client.GetAsync("/api/groups")).Read<List<GroupDto>>();
        var members = groups.First(g => g.Id == GroupId).MemberIds;
        members.Add(user.Id);
        var put = await Admin.Client.PutJ($"/api/groups/{GroupId}/members", new SetMembersRequest(members));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        return await F.LoginAs(login, Kit.StrongPassword);
    }

    public async Task<AttemptView> Start(Session s, Guid? testId = null)
    {
        var r = await s.Client.PostJ($"/api/tests/{testId ?? TestId}/attempts", new StartAttemptRequest(s.DeviceId));
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return await r.Read<AttemptView>();
    }

    public Task<HttpResponseMessage> TryStart(Session s) =>
        s.Client.PostJ($"/api/tests/{TestId}/attempts", new StartAttemptRequest(s.DeviceId));

    /// <summary>Правильный ответ на вопрос из представления студента (сопоставление по тексту).</summary>
    public AnswerPayload Correct(AttemptQuestionView v)
    {
        var q = Questions.First(x => x.Text == v.Text);
        return q.Type switch
        {
            QuestionType.Text => new AnswerPayload(null, q.CorrectText),
            _ => new AnswerPayload(v.Options.Where(o => q.Options.Any(qo => qo.IsCorrect && qo.Text == o.Text)).Select(o => o.Id).ToList(), null)
        };
    }

    public AnswerPayload Wrong(AttemptQuestionView v)
    {
        var q = Questions.First(x => x.Text == v.Text);
        return q.Type switch
        {
            QuestionType.Text => new AnswerPayload(null, "Санкт-Петербург"),
            _ => new AnswerPayload(v.Options.Where(o => q.Options.All(qo => qo.Text != o.Text || !qo.IsCorrect)).Take(1).Select(o => o.Id).ToList(), null)
        };
    }

    public async Task Answer(Session s, AttemptView attempt, Func<AttemptQuestionView, AnswerPayload> pick)
    {
        foreach (var q in attempt.Questions)
        {
            var r = await s.Client.PutJ($"/api/attempts/{attempt.Id}/answers/{q.TestQuestionId}", pick(q));
            Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);
        }
    }

    public async Task<HttpResponseMessage> Finish(Session s, Guid attemptId) =>
        await s.Client.PostAsync($"/api/attempts/{attemptId}/finish", null);

    /// <summary>Полный цикл: старт → правильные ответы → завершение. Возвращает id попытки.</summary>
    public async Task<Guid> CompleteCorrectly(Session s, bool review = true)
    {
        var a = await Start(s);
        await Answer(s, a, Correct);
        Assert.Equal(HttpStatusCode.OK, (await Finish(s, a.Id)).StatusCode);
        if (review) await Approve(a.Id);
        return a.Id;
    }

    public async Task<Session> NewTeacher()
    {
        var login = Kit.Uniq("t");
        await Admin.CreateUser(login, Role.Teacher);
        return await F.LoginAs(login, Kit.StrongPassword);
    }

    /// <summary>Преподаватель принимает автоподсказки по текстовым вопросам (ручная проверка).</summary>
    public async Task<ResultDto> Approve(Guid attemptId)
    {
        var r = await (await Teacher.Client.GetAsync($"/api/results/{attemptId}")).Read<ResultDto>();
        var grades = r.Questions!.Where(q => q.NeedsReview).Select(q => new ReviewGrade(q.TestQuestionId, q.SuggestedPoints)).ToList();
        var put = await Teacher.Client.PutJ($"/api/results/{attemptId}/review", new ReviewRequest(grades));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        return await put.Read<ResultDto>();
    }

    public async Task SendEvent(Session s, Guid attemptId, string type)
    {
        var r = await s.Client.PostJ($"/api/attempts/{attemptId}/events", new EventRequest(type, null));
        Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);
    }
}
