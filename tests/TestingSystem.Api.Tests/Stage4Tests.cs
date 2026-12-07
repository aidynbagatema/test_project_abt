using Microsoft.Extensions.Configuration;
using System.Net;
using TestingSystem.Api;
using TestingSystem.Api.Infrastructure;
using TestingSystem.Domain;
using TestingSystem.Infrastructure;

namespace TestingSystem.Api.Tests;

public class TestEditingTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _f;
    public TestEditingTests(ApiFactory f) => _f = f;

    private static TestInput Input(Scenario sc, string title, IEnumerable<Guid> qids, int minutes = 45, int attempts = 3, ApiFactory? f = null)
    {
        var now = f?.Clock.Now ?? DateTime.UtcNow;
        return new TestInput(title, minutes, attempts, now.AddHours(-2), now.AddDays(2), qids.ToList());
    }

    [Fact]
    public async Task Update_ChangesFieldsAndQuestions_KeepsAssignments()
    {
        var sc = await Scenario.Create(_f);
        var before = await (await sc.Teacher.Client.GetAsync($"/api/tests/{sc.TestId}")).Read<TestDto>();
        Assert.False(before.HasAttempts);
        Assert.Single(before.GroupIds);

        var r = await sc.Teacher.Client.PutJ($"/api/tests/{sc.TestId}",
            Input(sc, "Переименованный", new[] { sc.Questions[2].Id, sc.Questions[0].Id }, minutes: 45, attempts: 3, f: _f));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var after = await r.Read<TestDto>();

        Assert.Equal("Переименованный", after.Title);
        Assert.Equal(45, after.DurationMinutes);
        Assert.Equal(3, after.MaxAttempts);
        Assert.Equal(new[] { sc.Questions[2].Id, sc.Questions[0].Id }, after.QuestionIds); // порядок сохранён
        Assert.Equal(before.GroupIds, after.GroupIds);                                      // назначения не потеряны

        // изменения видны студенту: в тесте теперь два вопроса
        var student = await sc.NewStudent();
        var attempt = await sc.Start(student);
        Assert.Equal(2, attempt.Questions.Count);
        Assert.Equal("Переименованный", attempt.Title);
    }

    [Fact]
    public async Task Update_AfterAttemptExists_Returns409_AndNothingChanges()
    {
        var sc = await Scenario.Create(_f);
        var student = await sc.NewStudent();
        await sc.Start(student);

        var r = await sc.Teacher.Client.PutJ($"/api/tests/{sc.TestId}", Input(sc, "Взлом условий", sc.Questions.Select(q => q.Id), f: _f));
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);

        var t = await (await sc.Teacher.Client.GetAsync($"/api/tests/{sc.TestId}")).Read<TestDto>();
        Assert.NotEqual("Взлом условий", t.Title);
        Assert.True(t.HasAttempts);
        var list = await (await sc.Teacher.Client.GetAsync("/api/tests")).Read<List<TestDto>>();
        Assert.True(list.Single(x => x.Id == sc.TestId).HasAttempts);
    }

    [Fact]
    public async Task Update_Validation_And_Ownership()
    {
        var sc = await Scenario.Create(_f);
        var ids = sc.Questions.Select(q => q.Id).ToList();
        async Task<HttpStatusCode> Put(TestInput i) => (await sc.Teacher.Client.PutJ($"/api/tests/{sc.TestId}", i)).StatusCode;

        Assert.Equal(HttpStatusCode.BadRequest, await Put(Input(sc, "", ids, f: _f)));
        Assert.Equal(HttpStatusCode.BadRequest, await Put(Input(sc, "x", ids, minutes: 0, f: _f)));
        Assert.Equal(HttpStatusCode.BadRequest, await Put(Input(sc, "x", ids, attempts: 21, f: _f)));
        Assert.Equal(HttpStatusCode.BadRequest, await Put(Input(sc, "x", new List<Guid>(), f: _f)));
        Assert.Equal(HttpStatusCode.BadRequest, await Put(new TestInput("x", 10, 1, _f.Clock.Now, _f.Clock.Now.AddDays(-1), ids)));
        Assert.Equal(HttpStatusCode.BadRequest, await Put(Input(sc, "x", new[] { Guid.NewGuid() }, f: _f)));

        // чужой преподаватель: тест не найден, чужие вопросы использовать нельзя
        var admin = await _f.Admin();
        var login = Kit.Uniq("teach");
        await admin.CreateUser(login, Role.Teacher);
        var other = await _f.LoginAs(login, Kit.StrongPassword);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.PutJ($"/api/tests/{sc.TestId}", Input(sc, "x", ids, f: _f))).StatusCode);
        // студент вообще не имеет доступа
        var s = await sc.NewStudent();
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Client.PutJ($"/api/tests/{sc.TestId}", Input(sc, "x", ids, f: _f))).StatusCode);
    }
}

public class AttemptEventsApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _f;
    public AttemptEventsApiTests(ApiFactory f) => _f = f;

    [Fact]
    public async Task Teacher_SeesSuspiciousEvents_HeartbeatsCollapsed()
    {
        var sc = await Scenario.Create(_f);
        var s = await sc.NewStudent();
        var a = await sc.Start(s);
        await sc.SendEvent(s, a.Id, "heartbeat");
        await sc.SendEvent(s, a.Id, "heartbeat");
        for (var i = 0; i < 3; i++) await sc.SendEvent(s, a.Id, "blur");
        await sc.SendEvent(s, a.Id, "paste");
        await sc.Finish(s, a.Id);

        var r = await sc.Teacher.Client.GetAsync($"/api/results/{a.Id}/events");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var ev = await r.Read<AttemptEventsDto>();

        Assert.Equal(2, ev.Heartbeats);
        Assert.Equal(4, ev.Events.Count);
        Assert.DoesNotContain(ev.Events, e => e.Type == "heartbeat");
        Assert.Equal(3, ev.Counts["blur"]);
        Assert.Equal(1, ev.Counts["paste"]);
        Assert.Equal(3 * 3 + 10, ev.SuspicionScore);
        Assert.Equal(s.Login, ev.StudentLogin);
        Assert.Equal(ev.Events.OrderBy(e => e.At).Select(e => e.Type), ev.Events.Select(e => e.Type)); // по времени
    }

    [Fact]
    public async Task Events_AreNotAvailableToStudents_OrForeignTeachers_OrAnonymous()
    {
        var sc = await Scenario.Create(_f);
        var s = await sc.NewStudent();
        var id = await sc.CompleteCorrectly(s);

        Assert.Equal(HttpStatusCode.Forbidden, (await s.Client.GetAsync($"/api/results/{id}/events")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sc.Admin.Client.GetAsync($"/api/results/{id}/events")).StatusCode);
        using var anon = _f.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync($"/api/results/{id}/events")).StatusCode);

        var login = Kit.Uniq("teach");
        await sc.Admin.CreateUser(login, Role.Teacher);
        var other = await _f.LoginAs(login, Kit.StrongPassword);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.GetAsync($"/api/results/{id}/events")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await sc.Teacher.Client.GetAsync($"/api/results/{Guid.NewGuid()}/events")).StatusCode);
    }
}

public class BackupRetentionTests
{
    [Fact]
    public async Task OnlyLastTenBackupsAreKept()
    {
        using var f = new ApiFactory();
        var admin = await f.Admin();
        for (var i = 0; i < 13; i++)
            Assert.Equal(HttpStatusCode.OK, (await admin.Client.PostAsync("/api/admin/backup", null)).StatusCode);

        var files = Directory.GetFiles(f.BackupDir, "backup-*.db");
        Assert.Equal(BackupService.KeepLast, files.Length);
    }
}

public class DotEnvTests
{
    [Fact]
    public void Parse_HandlesCommentsQuotesExportAndNesting()
    {
        var d = DotEnv.Parse("# комментарий\r\n\r\nTS_JWT_KEY=abc==\r\nexport TS_AUDIT_KEY = \"quoted value\"\nDatabase__Provider=Postgres\nEMPTY=\nBROKEN_LINE\n  ConnectionStrings__Default='Host=x;Password=y'\n");
        Assert.Equal("abc==", d["TS_JWT_KEY"]);
        Assert.Equal("quoted value", d["TS_AUDIT_KEY"]);
        Assert.Equal("Postgres", d["Database:Provider"]);
        Assert.Equal("Host=x;Password=y", d["ConnectionStrings:Default"]);
        Assert.DoesNotContain("EMPTY", d.Keys);          // пустые значения шаблона игнорируются
        Assert.DoesNotContain("BROKEN_LINE", d.Keys);
    }

    [Fact]
    public void EnvFile_DoesNotOverride_ExistingConfiguration()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dotenv-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, ".env"), "A=from-file\nB=from-file\n");
            var cfg = new ConfigurationManager();
            cfg.AddInMemoryCollection(new Dictionary<string, string?> { ["A"] = "from-env" });
            DotEnv.AddTo(cfg, dir);
            Assert.Equal("from-env", cfg["A"]);
            Assert.Equal("from-file", cfg["B"]);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void NoEnvFile_IsFine()
    {
        var cfg = new ConfigurationManager();
        DotEnv.AddTo(cfg, Path.GetTempPath() + Guid.NewGuid().ToString("N"));
        Assert.Null(cfg["A"]);
    }
}
