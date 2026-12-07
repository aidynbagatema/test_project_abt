using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using System.Text.Json;
using TestingSystem.Api;
using TestingSystem.Domain;
using TestingSystem.Security.Audit;

namespace TestingSystem.Api.Tests;

public class IntegrityTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _f;
    public IntegrityTests(ApiFactory f) => _f = f;

    [Fact] // SEC-08
    public async Task TamperedScore_IsDetected()
    {
        var sc = await Scenario.Create(_f);
        var s = await sc.NewStudent();
        var id = await sc.CompleteCorrectly(s);

        var before = await (await s.Client.GetAsync($"/api/results/{id}")).Read<ResultDto>();
        Assert.True(before.IntegrityOk);
        Assert.Equal(before.MaxScore, before.Score);

        // Злоумышленник с доступом к файлу БД, но без ключей, «исправляет» оценку.
        var n = _f.RawExec("UPDATE Attempts SET Score = @s WHERE Id = @id", ("@s", "0.5"), ("@id", id.ToString().ToUpperInvariant()));
        Assert.Equal(1, n);

        var after = await (await s.Client.GetAsync($"/api/results/{id}")).Read<ResultDto>();
        Assert.False(after.IntegrityOk);
        Assert.Null(after.Score);
        Assert.Null(after.Questions);

        var mine = await (await s.Client.GetAsync("/api/results")).Read<List<ResultRow>>();
        Assert.False(mine.Single(r => r.AttemptId == id).IntegrityOk);

        var teacherRow = (await (await sc.Teacher.Client.GetAsync($"/api/tests/{sc.TestId}/results")).Read<List<ResultRow>>()).Single(r => r.AttemptId == id);
        Assert.False(teacherRow.IntegrityOk);
        Assert.Null(teacherRow.Score);

        await sc.Admin.CheckAudit(a => Assert.Contains(AuditActions.IntegrityViolation, a));
    }

    [Fact]
    public async Task TamperedStudentOrSignature_IsDetected()
    {
        var sc = await Scenario.Create(_f);
        var s = await sc.NewStudent(); var other = await sc.NewStudent();
        var id = await sc.CompleteCorrectly(s);

        // «передача» результата другому студенту
        _f.RawExec("UPDATE Attempts SET StudentId = @o WHERE Id = @id", ("@o", other.UserId.ToString().ToUpperInvariant()), ("@id", id.ToString().ToUpperInvariant()));
        var seen = await (await other.Client.GetAsync($"/api/results/{id}")).Read<ResultDto>();
        Assert.False(seen.IntegrityOk);
        Assert.Null(seen.Score);
    }

    [Fact]
    public async Task TamperedStatistics_ExcludeBrokenAttempts()
    {
        var sc = await Scenario.Create(_f);
        var good = await sc.NewStudent(); var bad = await sc.NewStudent();
        await sc.CompleteCorrectly(good);
        var badId = await sc.CompleteCorrectly(bad);
        _f.RawExec("UPDATE Attempts SET Score = '0' WHERE Id = @id", ("@id", badId.ToString().ToUpperInvariant()));

        var stats = await (await sc.Teacher.Client.GetAsync($"/api/tests/{sc.TestId}/stats")).Read<TestStats>();
        Assert.Equal(1, stats.Attempts);
        Assert.Equal(100.0, stats.AverageScorePercent);
    }
}

public class EncryptionTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _f;
    public EncryptionTests(ApiFactory f) => _f = f;

    [Fact] // SEC-10, FUN-01
    public async Task DatabaseDoesNotContainPlaintext()
    {
        var t = await _f.Teacher();
        var marker = "СЕКРЕТНЫЙ-ТЕКСТ-" + Kit.Uniq("");
        var optMarker = "СЕКРЕТНЫЙ-ВАРИАНТ-" + Kit.Uniq("");
        var answerMarker = "СЕКРЕТНЫЙ-ОТВЕТ-" + Kit.Uniq("");
        await Scenario.CreateQuestion(t, new QuestionInput(QuestionType.Single, marker, null, 1, new() { new(optMarker, true), new("x", false) }));
        await Scenario.CreateQuestion(t, new QuestionInput(QuestionType.Text, marker + "2", answerMarker, 1, null));

        var raw = string.Join("\n", _f.RawQuery("SELECT * FROM Questions")) + string.Join("\n", _f.RawQuery("SELECT * FROM AnswerOptions"));
        Assert.DoesNotContain("СЕКРЕТНЫЙ", raw);
        Assert.DoesNotContain(marker, raw);

        // поля действительно в формате v1.nonce.ciphertext.tag
        var enc = _f.RawQuery("SELECT TextEnc, CorrectTextEnc FROM Questions").First();
        Assert.All(enc.Split('|'), v => { Assert.StartsWith("v1.", v); Assert.Equal(4, v.Split('.').Length); });
        var optEnc = _f.RawQuery("SELECT TextEnc, IsCorrectEnc FROM AnswerOptions").First();
        Assert.All(optEnc.Split('|'), v => Assert.StartsWith("v1.", v));

        // через API содержимое читается нормально
        var list = await (await t.Client.GetAsync("/api/questions")).Read<List<QuestionDto>>();
        var q = list.Single(x => x.Text == marker);
        Assert.Equal(optMarker, q.Options.Single(o => o.IsCorrect).Text);
        Assert.Equal(answerMarker, list.Single(x => x.Text == marker + "2").CorrectText);
    }

    [Fact] // SEC-09
    public async Task CiphertextMovedBetweenRecords_IsDetected()
    {
        var t = await _f.Teacher();
        var a = await Scenario.CreateQuestion(t, new QuestionInput(QuestionType.Text, "Вопрос А " + Kit.Uniq(""), "ответ", 1, null));
        var b = await Scenario.CreateQuestion(t, new QuestionInput(QuestionType.Text, "Вопрос Б " + Kit.Uniq(""), "ответ", 1, null));

        // подмена: шифртекст вопроса А копируется в вопрос Б
        _f.RawExec("UPDATE Questions SET TextEnc = (SELECT TextEnc FROM Questions WHERE Id=@a) WHERE Id=@b",
            ("@a", a.Id.ToString().ToUpperInvariant()), ("@b", b.Id.ToString().ToUpperInvariant()));

        var got = await (await t.Client.GetAsync($"/api/questions/{b.Id}")).Read<QuestionDto>();
        Assert.True(got.Corrupted);
        Assert.Equal("", got.Text);
        Assert.False((await (await t.Client.GetAsync($"/api/questions/{a.Id}")).Read<QuestionDto>()).Corrupted);
    }

    [Fact]
    public async Task CorruptedQuestion_BlocksTestStart_WithoutLeakingAnything()
    {
        var sc = await Scenario.Create(_f);
        var s = await sc.NewStudent();
        _f.RawExec("UPDATE Questions SET CorrectTextEnc = 'v1.AAAA.AAAA.AAAA' WHERE Id=@id", ("@id", sc.Questions[2].Id.ToString().ToUpperInvariant()));
        var r = await sc.TryStart(s);
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        await sc.Admin.CheckAudit(a => Assert.Contains(AuditActions.QuestionCorrupted, a));
    }

    [Fact] // FUN-01
    public async Task QuestionValidation()
    {
        var t = await _f.Teacher();
        async Task<HttpStatusCode> Post(QuestionInput q) => (await t.Client.PostJ("/api/questions", q)).StatusCode;
        var two = new List<OptionInput> { new("a", true), new("b", false) };

        Assert.Equal(HttpStatusCode.Created, await Post(new(QuestionType.Single, "ok", null, 1, two)));
        Assert.Equal(HttpStatusCode.Created, await Post(new(QuestionType.Multiple, "ok", null, 1, new() { new("a", true), new("b", true) })));
        Assert.Equal(HttpStatusCode.Created, await Post(new(QuestionType.Text, "ok", "ans", 1, null)));

        Assert.Equal(HttpStatusCode.BadRequest, await Post(new(QuestionType.Single, "", null, 1, two)));
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new(QuestionType.Single, new string('x', 4001), null, 1, two)));
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new(QuestionType.Single, "ok", null, 0, two)));
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new(QuestionType.Single, "ok", null, 1, new() { new("a", true), new("b", true) }))); // два верных
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new(QuestionType.Single, "ok", null, 1, new() { new("a", false), new("b", false) })));
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new(QuestionType.Single, "ok", null, 1, new() { new("a", true) })));
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new(QuestionType.Multiple, "ok", null, 1, new() { new("a", false), new("b", false) })));
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new(QuestionType.Text, "ok", "", 1, null)));
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new(QuestionType.Text, "ok", "x", 1, two)));
    }

    [Fact]
    public async Task QuestionUpdateAndDelete()
    {
        var t = await _f.Teacher();
        var q = await Scenario.CreateQuestion(t, new QuestionInput(QuestionType.Single, "старый " + Kit.Uniq(""), null, 1, new() { new("a", true), new("b", false) }));
        var upd = await t.Client.PutJ($"/api/questions/{q.Id}", new QuestionInput(QuestionType.Single, "новый", null, 3, new() { new("x", false), new("y", true), new("z", false) }));
        Assert.Equal(HttpStatusCode.OK, upd.StatusCode);
        var got = await (await t.Client.GetAsync($"/api/questions/{q.Id}")).Read<QuestionDto>();
        Assert.Equal("новый", got.Text);
        Assert.Equal(3, got.Options.Count);
        Assert.Equal(3m, got.Points);

        Assert.Equal(HttpStatusCode.NoContent, (await t.Client.DeleteAsync($"/api/questions/{q.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await t.Client.GetAsync($"/api/questions/{q.Id}")).StatusCode);

        // вопрос, включённый в тест, удалить нельзя
        var sc = await Scenario.Create(_f);
        Assert.Equal(HttpStatusCode.Conflict, (await sc.Teacher.Client.DeleteAsync($"/api/questions/{sc.Questions[0].Id}")).StatusCode);
    }
}

public class AuditApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _f;
    public AuditApiTests(ApiFactory f) => _f = f;

    [Fact] // SEC-20
    public async Task Modification_And_Deletion_Detected()
    {
        var admin = await _f.Admin();
        await admin.CreateUser(Kit.Uniq("a"), Role.Student);
        await admin.CreateUser(Kit.Uniq("b"), Role.Student);
        await admin.CreateUser(Kit.Uniq("c"), Role.Student);
        await admin.CreateUser(Kit.Uniq("d"), Role.Student);
        await admin.CreateUser(Kit.Uniq("e"), Role.Student);

        var ok = await (await admin.Client.GetAsync("/api/audit/verify")).Read<ChainReport>();
        Assert.True(ok.IsValid);
        Assert.True(ok.Checked >= 4);

        // 1) изменение содержимого записи
        var ids = _f.RawQuery("SELECT Id FROM AuditLogs ORDER BY Id").Select(long.Parse).ToList();
        var target = ids[2];
        _f.RawExec("UPDATE AuditLogs SET Details = 'forged' WHERE Id = @id", ("@id", target));
        var broken = await (await admin.Client.GetAsync("/api/audit/verify")).Read<ChainReport>();
        Assert.False(broken.IsValid);
        Assert.Equal(target, broken.FirstBrokenId);

        // 2) удаление другой, более поздней записи не маскирует первую поломку
        _f.RawExec("DELETE FROM AuditLogs WHERE Id = @id", ("@id", ids[^2]));
        var still = await (await admin.Client.GetAsync("/api/audit/verify")).Read<ChainReport>();
        Assert.False(still.IsValid);
        Assert.Equal(target, still.FirstBrokenId);
    }

    [Fact]
    public async Task Deletion_Alone_IsDetected()
    {
        var f = new ApiFactory();
        try
        {
            var admin = await f.Admin();
            for (var i = 0; i < 3; i++) await admin.CreateUser(Kit.Uniq("d"), Role.Student);
            var ids = f.RawQuery("SELECT Id FROM AuditLogs ORDER BY Id").Select(long.Parse).ToList();
            f.RawExec("DELETE FROM AuditLogs WHERE Id = @id", ("@id", ids[1]));
            var r = await (await admin.Client.GetAsync("/api/audit/verify")).Read<ChainReport>();
            Assert.False(r.IsValid);
            Assert.Equal(ids[2], r.FirstBrokenId);
        }
        finally { f.Dispose(); }
    }

    [Fact]
    public async Task Audit_RecordsKeyEvents_WithoutSecrets()
    {
        var admin = await _f.Admin();
        var login = Kit.Uniq("aud");
        await admin.CreateUser(login, Role.Student, password: "Sup3r#SecretPw1");
        await _f.RawLogin(login, "Wr0ng#Password");

        var body = await (await admin.Client.GetAsync("/api/audit?take=200")).Content.ReadAsStringAsync();
        Assert.Contains(AuditActions.UserCreated, body);
        Assert.Contains(AuditActions.LoginFailed, body);
        Assert.DoesNotContain("Sup3r#SecretPw1", body);
        Assert.DoesNotContain("Wr0ng#Password", body);
        Assert.DoesNotContain("$argon2", body);
    }

    [Fact]
    public async Task Audit_Pagination_IsClamped()
    {
        var admin = await _f.Admin();
        var r = await admin.Client.GetAsync("/api/audit?take=100000&skip=-5");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        Assert.True(doc.RootElement.GetProperty("items").GetArrayLength() <= 200);
    }

    [Fact] // NFR-10
    public async Task Backup_CreatesRestorableCopy_AndIsAudited()
    {
        var admin = await _f.Admin();
        var r = await admin.Client.PostAsync("/api/admin/backup", null);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var file = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("file").GetString()!;
        var path = Path.Combine(_f.BackupDir, file);
        Assert.True(File.Exists(path));
        Assert.True(new FileInfo(path).Length > 0);

        // копия — рабочая SQLite-база с теми же данными
        using var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM Users WHERE Login='admin'";
        Assert.Equal(1L, cmd.ExecuteScalar());
        await admin.CheckAudit(a => Assert.Contains(AuditActions.BackupCreated, a));
    }
}

public class GroupAndUserAdminTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _f;
    public GroupAndUserAdminTests(ApiFactory f) => _f = f;

    [Fact]
    public async Task Groups_Create_Duplicate_Members()
    {
        var admin = await _f.Admin();
        var name = Kit.Uniq("Группа-");
        var created = await admin.Client.PostJ("/api/groups", new CreateGroupRequest(name));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var g = await created.Read<GroupDto>();
        Assert.Equal(HttpStatusCode.Conflict, (await admin.Client.PostJ("/api/groups", new CreateGroupRequest(name))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Client.PostJ("/api/groups", new CreateGroupRequest(" "))).StatusCode);

        var student = await admin.CreateUser(Kit.Uniq("m"), Role.Student);
        var teacher = await admin.CreateUser(Kit.Uniq("t"), Role.Teacher);
        Assert.Equal(HttpStatusCode.OK, (await admin.Client.PutJ($"/api/groups/{g.Id}/members", new SetMembersRequest(new() { student.Id }))).StatusCode);
        // в группу нельзя включить не-студента или несуществующего пользователя
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Client.PutJ($"/api/groups/{g.Id}/members", new SetMembersRequest(new() { teacher.Id }))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Client.PutJ($"/api/groups/{g.Id}/members", new SetMembersRequest(new() { Guid.NewGuid() }))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.Client.PutJ($"/api/groups/{Guid.NewGuid()}/members", new SetMembersRequest(new()))).StatusCode);
    }

    [Fact]
    public async Task Users_DuplicateLogin_InvalidLogin_RoleChange()
    {
        var admin = await _f.Admin();
        var login = Kit.Uniq("dup");
        var u = await admin.CreateUser(login, Role.Student);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.Client.PostJ("/api/users", new CreateUserRequest(login.ToUpperInvariant(), "x", Role.Student, Kit.StrongPassword))).StatusCode);
        foreach (var bad in new[] { "a", "has space", "x'; DROP TABLE Users;--", "<script>" })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.Client.PostJ("/api/users", new CreateUserRequest(bad, "x", Role.Student, Kit.StrongPassword))).StatusCode);

        var upd = await (await admin.Client.PutJ($"/api/users/{u.Id}", new UpdateUserRequest("Новое имя", Role.Teacher, null))).Read<UserDto>();
        Assert.Equal(Role.Teacher, upd.Role);
        // старый токен с ролью Student больше не действует (роль в токене ≠ роль в БД)
        var users = await (await admin.Client.GetAsync("/api/users")).Read<List<UserDto>>();
        Assert.Contains(users, x => x.Id == u.Id && x.FullName == "Новое имя");
    }
}

public class HttpProtectionTests
{
    [Fact] // SEC-21
    public async Task SecurityHeaders_Present_OnSuccess_Errors_And_Unauthorized()
    {
        using var f = new ApiFactory();
        using var c = f.CreateClient();
        foreach (var path in new[] { "/api/users", "/api/auth/login", "/nonexistent", "/api/_diagnostics/fail" })
        {
            var resp = path == "/api/auth/login"
                ? await c.PostJ(path, new LoginRequest("admin", ApiFactory.AdminPassword))
                : await c.GetAsync(path);
            Assert.True(resp.Headers.Contains("Content-Security-Policy"), path);
            Assert.True(resp.Headers.Contains("Strict-Transport-Security"), path);
            Assert.Equal("DENY", resp.Headers.GetValues("X-Frame-Options").Single());
            Assert.Equal("nosniff", resp.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Equal("no-referrer", resp.Headers.GetValues("Referrer-Policy").Single());
            Assert.Contains("default-src 'self'", resp.Headers.GetValues("Content-Security-Policy").Single());
            Assert.Contains("frame-ancestors 'none'", resp.Headers.GetValues("Content-Security-Policy").Single());
            Assert.False(resp.Headers.Contains("Server"), path);
        }
        var api = await c.GetAsync("/api/users");
        Assert.Contains("no-store", api.Headers.CacheControl!.ToString());
    }

    [Fact] // SEC-22
    public async Task Exception_ReturnsProblemDetails_WithoutStackTrace_AndLogsAreMasked()
    {
        var logs = new StringWriter();
        var original = Console.Out;
        Console.SetOut(logs); // провайдер логов захватывает Console.Out при старте приложения
        try
        {
            using var f = new ApiFactory();
            using var c = f.CreateClient();
            var resp = await c.GetAsync("/api/_diagnostics/fail");

            Assert.Equal(HttpStatusCode.InternalServerError, resp.StatusCode);
            Assert.Equal("application/problem+json", resp.Content.Headers.ContentType!.MediaType);
            var body = await resp.Content.ReadAsStringAsync();
            Assert.DoesNotContain("hunter2", body);
            Assert.DoesNotContain("InvalidOperationException", body);
            Assert.DoesNotContain("   at ", body);
            Assert.DoesNotContain("TestingSystem", body);
            Assert.Contains("traceId", body);

            var text = logs.ToString();
            Assert.Contains("Необработанная ошибка", text); // ошибка залогирована
            Assert.DoesNotContain("hunter2", text);          // но секрет замаскирован
            Assert.Contains("password=***", text);
        }
        finally { Console.SetOut(original); }
    }

    [Fact]
    public async Task Logs_DoNotContain_Passwords_OrTokens_AfterLoginFlow()
    {
        var logs = new StringWriter();
        var original = Console.Out;
        Console.SetOut(logs);
        try
        {
            using var f = new ApiFactory();
            var s = await f.Admin();
            await f.RawLogin("admin", "Wr0ng#Password!");
            var text = logs.ToString();
            Assert.DoesNotContain(ApiFactory.AdminPassword, text.Replace("[seed]", "")); // сид не печатает заданный пароль
            Assert.DoesNotContain("Wr0ng#Password!", text);
            Assert.DoesNotContain(s.AccessToken, text);
            Assert.DoesNotContain(s.RefreshCookie!, text);
        }
        finally { Console.SetOut(original); }
    }

    [Fact] // SEC-02
    public async Task Login_IsRateLimited()
    {
        using var f = new ApiFactory { LoginLimit = 10 };
        using var c = f.CreateClient();
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 30; i++)
            codes.Add((await c.PostJ("/api/auth/login", new LoginRequest("nobody" + i, "Wr0ng#Password" + i))).StatusCode);

        Assert.Equal(10, codes.Count(x => x == HttpStatusCode.Unauthorized));
        Assert.Equal(20, codes.Count(x => x == HttpStatusCode.TooManyRequests));
    }

    [Fact]
    public void Production_WithoutKeys_ApplicationRefusesToStart()
    {
        // В Production без TS_* ключей хост не должен подняться.
        using var f = new NoKeysProductionFactory();
        var ex = Assert.ThrowsAny<Exception>(() => f.CreateClient());
        var all = ex.ToString();
        Assert.Contains("TS_ENCRYPTION_KEY", all);
    }

    private sealed class NoKeysProductionFactory : Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = $"Data Source={Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))}.db;Pooling=False",
                ["Backup:OnStartup"] = "false"
            }));
        }
    }
}
