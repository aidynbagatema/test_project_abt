using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using TestingSystem.Api;
using TestingSystem.Domain;
using TestingSystem.Security.Audit;

namespace TestingSystem.Api.Tests;

public class AuthTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _f;
    public AuthTests(ApiFactory f) => _f = f;

    [Fact]
    public async Task Login_Success_ReturnsAccessTokenAndHttpOnlyRefreshCookie()
    {
        var resp = await _f.RawLogin("admin", ApiFactory.AdminPassword);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var body = await resp.Read<LoginResponse>();
        Assert.Equal(Role.Admin, body.User.Role);
        Assert.Equal(3, body.AccessToken.Split('.').Length);
        Assert.DoesNotContain("refresh", await resp.Content.ReadAsStringAsync()); // refresh-токен не в теле

        var cookie = resp.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("refresh_token="));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/api/auth", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WrongPassword_And_UnknownUser_GiveIdenticalResponse()
    {
        var a = await _f.RawLogin("admin", "Wrong#Password1");
        var b = await _f.RawLogin("no-such-user", "Wrong#Password1");
        Assert.Equal(HttpStatusCode.Unauthorized, a.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, b.StatusCode);
        var pa = await a.Content.ReadAsStringAsync(); var pb = await b.Content.ReadAsStringAsync();
        Assert.Equal(JsonDocument.Parse(pa).RootElement.GetProperty("detail").GetString(),
                     JsonDocument.Parse(pb).RootElement.GetProperty("detail").GetString());
    }

    [Fact] // SEC-01
    public async Task Lockout_After_FiveFailures()
    {
        var admin = await _f.Admin();
        var login = Kit.Uniq("lock");
        await admin.CreateUser(login, Role.Student);

        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await _f.RawLogin(login, "Bad#Password" + i)).StatusCode);

        // Верный пароль в период блокировки тоже отклоняется.
        Assert.Equal((HttpStatusCode)423, (await _f.RawLogin(login, Kit.StrongPassword)).StatusCode);

        await admin.CheckAudit(actions => Assert.Contains(AuditActions.LoginBlocked, actions));
    }

    [Fact]
    public async Task Lockout_Expires_After15Minutes()
    {
        var admin = await _f.Admin();
        var login = Kit.Uniq("lockexp");
        await admin.CreateUser(login, Role.Student);
        for (var i = 0; i < 5; i++) await _f.RawLogin(login, "Bad#Password" + i);
        Assert.Equal((HttpStatusCode)423, (await _f.RawLogin(login, Kit.StrongPassword)).StatusCode);

        _f.Clock.Advance(TimeSpan.FromMinutes(16));
        Assert.Equal(HttpStatusCode.OK, (await _f.RawLogin(login, Kit.StrongPassword)).StatusCode);
    }

    [Fact] // SEC-15
    public async Task SqlInjectionInLogin_IsHarmless()
    {
        var resp = await _f.RawLogin("' OR '1'='1' --", "' OR '1'='1' --");
        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        // Таблица пользователей на месте, администратор входит.
        Assert.Equal(HttpStatusCode.OK, (await _f.RawLogin("admin", ApiFactory.AdminPassword)).StatusCode);
    }

    [Fact]
    public async Task Login_WithEmptyOrHugeInput_Returns401NotServerError()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _f.RawLogin("", "")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _f.RawLogin(new string('a', 5000), new string('b', 5000))).StatusCode);
        using var c = _f.CreateClient();
        var r = await c.PostAsync("/api/auth/login", new StringContent("{not json", System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [Fact] // SEC-04 (на уровне БД)
    public async Task PasswordHash_InDatabase_IsArgon2id_NotPlaintext()
    {
        var hashes = _f.RawQuery("SELECT PasswordHash FROM Users WHERE Login='admin'");
        Assert.Single(hashes);
        Assert.StartsWith("$argon2id$", hashes[0]);
        Assert.DoesNotContain(ApiFactory.AdminPassword, hashes[0]);
        await Task.CompletedTask;
    }

    [Fact] // SEC-23
    public async Task Refresh_WithoutCsrfHeader_Rejected()
    {
        var s = await _f.Admin();
        using var c = _f.CreateClient();
        var resp = await c.SendAsync(Kit.WithRefresh("/api/auth/refresh", s.RefreshCookie, csrf: false));
        Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
        // и с заголовком — работает
        var ok = await c.SendAsync(Kit.WithRefresh("/api/auth/refresh", s.RefreshCookie));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [Fact]
    public async Task Refresh_WithoutCookie_Returns401()
    {
        using var c = _f.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.SendAsync(Kit.WithRefresh("/api/auth/refresh", null))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.SendAsync(Kit.WithRefresh("/api/auth/refresh", "garbage"))).StatusCode);
    }

    [Fact] // SEC-03
    public async Task CreateUser_WithWeakPassword_Returns400()
    {
        var admin = await _f.Admin();
        foreach (var pw in new[] { "12345", "alllowercase1", "Short1!" })
        {
            var r = await admin.Client.PostJ("/api/users", new CreateUserRequest(Kit.Uniq("weak"), "Weak", Role.Student, pw));
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
            Assert.Contains("Пароль", await r.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task DeactivatedUser_LosesAccessImmediately()
    {
        var admin = await _f.Admin();
        var login = Kit.Uniq("deact");
        var u = await admin.CreateUser(login, Role.Student);
        var s = await _f.LoginAs(login, Kit.StrongPassword);
        Assert.Equal(HttpStatusCode.OK, (await s.Client.GetAsync("/api/my/tests")).StatusCode);

        var upd = await admin.Client.PutJ($"/api/users/{u.Id}", new UpdateUserRequest(null, null, false));
        Assert.Equal(HttpStatusCode.OK, upd.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await s.Client.GetAsync("/api/my/tests")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _f.RawLogin(login, Kit.StrongPassword)).StatusCode);
    }

    [Fact]
    public async Task PasswordReset_RevokesSessions_AndUnlocks()
    {
        var admin = await _f.Admin();
        var login = Kit.Uniq("reset");
        var u = await admin.CreateUser(login, Role.Student);
        var s = await _f.LoginAs(login, Kit.StrongPassword);
        for (var i = 0; i < 5; i++) await _f.RawLogin(login, "Bad#Password" + i);

        var r = await admin.Client.PostJ($"/api/users/{u.Id}/reset-password", new ResetPasswordRequest("N3w#Password99"));
        Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);

        using var c = _f.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.SendAsync(Kit.WithRefresh("/api/auth/refresh", s.RefreshCookie))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _f.RawLogin(login, "N3w#Password99")).StatusCode);
    }

    [Fact]
    public async Task Admin_CannotDeactivateOrDemoteSelf()
    {
        var admin = await _f.Admin();
        var r = await admin.Client.PutJ($"/api/users/{admin.UserId}", new UpdateUserRequest(null, null, false));
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
    }
}

public class TokenTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _f;
    public TokenTests(ApiFactory f) => _f = f;

    [Fact] // SEC-11
    public async Task ReusedRefreshToken_RevokesChain()
    {
        var s = await _f.Admin();
        using var c = _f.CreateClient();

        var r1 = await c.SendAsync(Kit.WithRefresh("/api/auth/refresh", s.RefreshCookie));
        Assert.Equal(HttpStatusCode.OK, r1.StatusCode);
        var fresh = Kit.RefreshCookieOf(r1);
        Assert.NotNull(fresh);
        Assert.NotEqual(s.RefreshCookie, fresh);

        // Повторное предъявление старого токена — 401 …
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.SendAsync(Kit.WithRefresh("/api/auth/refresh", s.RefreshCookie))).StatusCode);
        // … и новый токен из той же цепочки тоже отозван.
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.SendAsync(Kit.WithRefresh("/api/auth/refresh", fresh))).StatusCode);

        await s.CheckAudit(a => Assert.Contains(AuditActions.RefreshReuse, a));
    }

    [Fact]
    public async Task RefreshToken_IsStoredOnlyAsHash()
    {
        var s = await _f.Admin();
        var rows = _f.RawQuery("SELECT TokenHash FROM RefreshTokens");
        Assert.NotEmpty(rows);
        Assert.DoesNotContain(rows, h => h.Contains(s.RefreshCookie!));
        Assert.All(rows, h => Assert.Equal(64, h.Length));
    }

    [Fact] // SEC-12
    public async Task AccessToken_RejectedAfterLogout()
    {
        var s = await _f.Admin();
        Assert.Equal(HttpStatusCode.OK, (await s.Client.GetAsync("/api/users")).StatusCode);

        var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        req.Headers.Add("X-Requested-With", "XMLHttpRequest");
        req.Headers.Add("Cookie", "refresh_token=" + s.RefreshCookie);
        Assert.Equal(HttpStatusCode.NoContent, (await s.Client.SendAsync(req)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await s.Client.GetAsync("/api/users")).StatusCode);
        using var c = _f.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.SendAsync(Kit.WithRefresh("/api/auth/refresh", s.RefreshCookie))).StatusCode);
    }

    [Fact]
    public async Task Logout_WithoutCsrfHeader_Rejected()
    {
        var s = await _f.Admin();
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Client.PostAsync("/api/auth/logout", null)).StatusCode);
    }

    [Fact] // SEC-13
    public async Task ExpiredToken_Rejected()
    {
        var s = await _f.Admin();
        Assert.Equal(HttpStatusCode.OK, (await s.Client.GetAsync("/api/users")).StatusCode);
        _f.Clock.Advance(TimeSpan.FromMinutes(10).Add(TimeSpan.FromSeconds(1)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await s.Client.GetAsync("/api/users")).StatusCode);
    }

    [Fact]
    public async Task ForgedAndGarbageTokens_Rejected()
    {
        using var c = _f.CreateClient();
        foreach (var t in new[] { "garbage", "a.b.c", "eyJhbGciOiJub25lIn0.eyJzdWIiOiIxIiwicm9sZSI6IkFkbWluIn0." })
        {
            var req = new HttpRequestMessage(HttpMethod.Get, "/api/users");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", t);
            Assert.Equal(HttpStatusCode.Unauthorized, (await c.SendAsync(req)).StatusCode);
        }
    }

    [Fact]
    public async Task TamperedRoleClaim_Rejected()
    {
        var s = await _f.DemoStudent();
        var parts = s.AccessToken.Split('.');
        var payload = System.Text.Encoding.UTF8.GetString(Base64Url(parts[1])).Replace("\"Student\"", "\"Admin\"");
        var forged = parts[0] + "." + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(payload)).TrimEnd('=').Replace('+', '-').Replace('/', '_') + "." + parts[2];
        using var c = _f.CreateClient();
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/users");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", forged);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.SendAsync(req)).StatusCode);
    }

    private static byte[] Base64Url(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight((s.Length + 3) / 4 * 4, '='));
    }
}

public class AuthorizationTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _f;
    public AuthorizationTests(ApiFactory f) => _f = f;

    [Fact]
    public async Task Anonymous_IsRejected_OnProtectedEndpoints()
    {
        using var c = _f.CreateClient();
        foreach (var url in new[] { "/api/users", "/api/groups", "/api/audit", "/api/questions", "/api/tests", "/api/my/tests", "/api/results" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync(url)).StatusCode);
    }

    [Fact] // SEC-06
    public async Task Student_Cannot_Call_Teacher_Or_Admin_Endpoints()
    {
        var s = await _f.DemoStudent();
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Client.PostJ("/api/tests", new TestInput("x", 10, 1, DateTime.UtcNow, DateTime.UtcNow.AddDays(1), new()))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Client.GetAsync("/api/questions")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Client.GetAsync("/api/audit")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Client.GetAsync("/api/audit/verify")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Client.GetAsync("/api/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Client.PostAsync("/api/admin/backup", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Client.GetAsync($"/api/tests/{Guid.NewGuid()}/results")).StatusCode);
    }

    [Fact]
    public async Task Teacher_Cannot_Call_Admin_Or_Student_Endpoints()
    {
        var t = await _f.Teacher();
        Assert.Equal(HttpStatusCode.Forbidden, (await t.Client.GetAsync("/api/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await t.Client.GetAsync("/api/audit")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await t.Client.GetAsync("/api/my/tests")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await t.Client.PostJ("/api/groups", new CreateGroupRequest("x"))).StatusCode);
    }

    [Fact]
    public async Task Admin_Cannot_Use_Teacher_Or_Student_Endpoints()
    {
        var a = await _f.Admin();
        Assert.Equal(HttpStatusCode.Forbidden, (await a.Client.GetAsync("/api/questions")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await a.Client.GetAsync("/api/my/tests")).StatusCode);
    }

    [Fact] // SEC-05
    public async Task Student_Cannot_Read_Foreign_Result()
    {
        var sc = await Scenario.Create(_f);
        var alice = await sc.NewStudent("alice");
        var bob = await sc.NewStudent("bob");
        var attemptId = await sc.CompleteCorrectly(alice);

        Assert.Equal(HttpStatusCode.OK, (await alice.Client.GetAsync($"/api/results/{attemptId}")).StatusCode);

        var resp = await bob.Client.GetAsync($"/api/results/{attemptId}");
        Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
        var text = await resp.Content.ReadAsStringAsync();
        Assert.DoesNotContain("score", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(alice.Login, text);

        // чужую попытку нельзя ни читать, ни менять, ни завершать
        Assert.Equal(HttpStatusCode.NotFound, (await bob.Client.GetAsync($"/api/attempts/{attemptId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.Client.PostAsync($"/api/attempts/{attemptId}/finish", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.Client.PostJ($"/api/attempts/{attemptId}/events", new EventRequest("blur", null))).StatusCode);
        // и в своём списке результатов не видит
        var mine = await (await bob.Client.GetAsync("/api/results")).Read<List<ResultRow>>();
        Assert.DoesNotContain(mine, r => r.AttemptId == attemptId);
    }

    [Fact]
    public async Task Teacher_Cannot_See_Other_Teachers_Tests_Questions_Or_Results()
    {
        var sc = await Scenario.Create(_f);
        var student = await sc.NewStudent();
        var attemptId = await sc.CompleteCorrectly(student);

        var admin = await _f.Admin();
        var otherLogin = Kit.Uniq("teach");
        await admin.CreateUser(otherLogin, Role.Teacher);
        var other = await _f.LoginAs(otherLogin, Kit.StrongPassword);

        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.GetAsync($"/api/tests/{sc.TestId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.GetAsync($"/api/tests/{sc.TestId}/results")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.GetAsync($"/api/tests/{sc.TestId}/stats")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.GetAsync($"/api/tests/{sc.TestId}/export.csv")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.GetAsync($"/api/results/{attemptId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.GetAsync($"/api/questions/{sc.Questions[0].Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.DeleteAsync($"/api/tests/{sc.TestId}")).StatusCode);
        Assert.Empty(await (await other.Client.GetAsync("/api/questions")).Read<List<QuestionDto>>());

        // нельзя собрать тест из чужих вопросов
        var r = await other.Client.PostJ("/api/tests", new TestInput("Чужие вопросы", 10, 1, DateTime.UtcNow, DateTime.UtcNow.AddDays(1), new() { sc.Questions[0].Id }));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [Fact]
    public async Task Student_Cannot_Start_Test_Not_Assigned_To_Their_Group()
    {
        var sc = await Scenario.Create(_f, assign: false);
        var s = await sc.NewStudent();
        Assert.Equal(HttpStatusCode.NotFound, (await sc.TryStart(s)).StatusCode);
    }
}
