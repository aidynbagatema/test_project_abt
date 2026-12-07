using System.Net;
using System.Text.Json;
using TestingSystem.Api;
using TestingSystem.Api.Services;
using TestingSystem.Domain;
using TestingSystem.Security.Audit;

namespace TestingSystem.Api.Tests;

public class AttemptTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _f;
    public AttemptTests(ApiFactory f) => _f = f;

    [Fact] // SEC-07
    public async Task ActiveAttempt_DoesNotLeakCorrectAnswers()
    {
        var sc = await Scenario.Create(_f);
        var s = await sc.NewStudent();
        var started = await s.Client.PostJ($"/api/tests/{sc.TestId}/attempts", new StartAttemptRequest(s.DeviceId));
        var startJson = await started.Content.ReadAsStringAsync();
        var attempt = JsonSerializer.Deserialize<AttemptView>(startJson, Json.Options)!;
        var reload = await (await s.Client.GetAsync($"/api/attempts/{attempt.Id}")).Content.ReadAsStringAsync();

        foreach (var json in new[] { startJson, reload })
        {
            Assert.DoesNotContain("isCorrect", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("correctText", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Москва", json); // правильный текстовый ответ
        }
        // результат активной попытки недоступен
        Assert.Equal(HttpStatusCode.Conflict, (await s.Client.GetAsync($"/api/results/{attempt.Id}")).StatusCode);
    }

    [Fact] // SEC-16
    public async Task ParallelAttempt_Rejected()
    {
        var sc = await Scenario.Create(_f, maxAttempts: 3);
        var s = await sc.NewStudent();
        await sc.Start(s);
        Assert.Equal(HttpStatusCode.Conflict, (await sc.TryStart(s)).StatusCode);
    }

    [Fact] // SEC-17
    public async Task DeviceMismatch_Rejected_And_RaisesSuspicion()
    {
        var sc = await Scenario.Create(_f);
        var s = await sc.NewStudent();
        var a = await sc.Start(s);
        var qid = a.Questions[0].TestQuestionId;

        s.Client.DefaultRequestHeaders.Remove("X-Device-Id");
        s.Client.DefaultRequestHeaders.Add("X-Device-Id", "another-device");
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Client.PutJ($"/api/attempts/{a.Id}/answers/{qid}", new AnswerPayload(new(), "x"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Client.GetAsync($"/api/attempts/{a.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sc.Finish(s, a.Id)).StatusCode);

        // без заголовка тоже отказ
        s.Client.DefaultRequestHeaders.Remove("X-Device-Id");
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Client.GetAsync($"/api/attempts/{a.Id}")).StatusCode);

        // законное устройство продолжает работать; в журнале и у преподавателя виден след
        s.Client.DefaultRequestHeaders.Add("X-Device-Id", s.DeviceId);
        Assert.Equal(HttpStatusCode.OK, (await sc.Finish(s, a.Id)).StatusCode);
        var rows = await (await sc.Teacher.Client.GetAsync($"/api/tests/{sc.TestId}/results")).Read<List<ResultRow>>();
        Assert.True(rows.Single(r => r.AttemptId == a.Id).SuspicionScore >= 45); // 4 × device_mismatch (по 15)
        await sc.Admin.CheckAudit(x => Assert.Contains(AuditActions.DeviceMismatch, x));
    }

    [Fact] // SEC-19
    public async Task Finish_IsIdempotent()
    {
        var sc = await Scenario.Create(_f);
        var s = await sc.NewStudent();
        var a = await sc.Start(s);
        await sc.Answer(s, a, sc.Correct);

        Assert.Equal(HttpStatusCode.OK, (await sc.Finish(s, a.Id)).StatusCode);
        var sig1 = _f.RawQuery($"SELECT ResultSignature, Score, FinishedAt FROM Attempts WHERE Id='{a.Id.ToString().ToUpperInvariant()}'").Single();

        // после завершения можно «исправить» ответ? Нет.
        var late = await s.Client.PutJ($"/api/attempts/{a.Id}/answers/{a.Questions[0].TestQuestionId}", sc.Wrong(a.Questions[0]));
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await sc.Finish(s, a.Id)).StatusCode);
        var sig2 = _f.RawQuery($"SELECT ResultSignature, Score, FinishedAt FROM Attempts WHERE Id='{a.Id.ToString().ToUpperInvariant()}'").Single();
        Assert.Equal(sig1, sig2);

        var finished = _f.RawQuery("SELECT COUNT(*) FROM AuditLogs WHERE Action='AttemptFinished' AND Details LIKE '%" + a.Id.ToString("N") + "%'").Single();
        Assert.Equal("1", finished);
    }

    [Fact]
    public async Task AllCorrectAnswers_GiveFullScore_And_ResultShowsCorrectAnswers()
    {
        var sc = await Scenario.Create(_f);
        var s = await sc.NewStudent();
        var id = await sc.CompleteCorrectly(s, review: false);

        // до проверки преподавателем итоговая оценка скрыта, видна только автоматически проверенная часть
        var pending = await (await s.Client.GetAsync($"/api/results/{id}")).Read<ResultDto>();
        Assert.Equal("Pending", pending.ReviewState);
        Assert.Null(pending.Score);
        Assert.Equal(3m, pending.AutoScore);
        Assert.Equal(3m, pending.AutoMax);
        var rowPending = (await (await s.Client.GetAsync("/api/results")).Read<List<ResultRow>>()).Single(r => r.AttemptId == id);
        Assert.Null(rowPending.Score);

        await sc.Approve(id);
        var res = await (await s.Client.GetAsync($"/api/results/{id}")).Read<ResultDto>();
        Assert.Equal("Reviewed", res.ReviewState);
        Assert.True(res.IntegrityOk);
        Assert.Equal(4m, res.MaxScore);
        Assert.Equal(4m, res.Score);
        Assert.All(res.Questions!, q => Assert.True(q.IsCorrect));
        Assert.Contains(res.Questions!, q => q.Options.Any(o => o.IsCorrect)); // после завершения правильные ответы показываются
        Assert.Equal("Москва", res.Questions!.Single(q => q.Type == QuestionType.Text).CorrectText);
    }

    [Fact] // FUN-05
    public async Task Grading_AllTypes()
    {
        var sc = await Scenario.Create(_f, maxAttempts: 5);
        var s = await sc.NewStudent();

        // всё неверно → 0
        var a1 = await sc.Start(s);
        await sc.Answer(s, a1, sc.Wrong);
        await sc.Finish(s, a1.Id);
        await sc.Approve(a1.Id);
        Assert.Equal(0m, (await (await s.Client.GetAsync($"/api/results/{a1.Id}")).Read<ResultDto>()).Score);

        // без ответов → 0
        var a2 = await sc.Start(s);
        await sc.Finish(s, a2.Id);
        await sc.Approve(a2.Id);
        Assert.Equal(0m, (await (await s.Client.GetAsync($"/api/results/{a2.Id}")).Read<ResultDto>()).Score);

        // multiple: неполное совпадение — 0; текст: регистр и пробелы не важны
        var a3 = await sc.Start(s);
        foreach (var q in a3.Questions)
        {
            AnswerPayload p;
            if (q.Type == QuestionType.Text) p = new AnswerPayload(null, "   мОСКВА  ");
            else if (q.Type == QuestionType.Multiple)
                p = new AnswerPayload(sc.Correct(q).OptionIds!.Take(1).ToList(), null); // только один из двух верных
            else p = sc.Correct(q);
            Assert.Equal(HttpStatusCode.NoContent, (await s.Client.PutJ($"/api/attempts/{a3.Id}/answers/{q.TestQuestionId}", p)).StatusCode);
        }
        await sc.Finish(s, a3.Id);
        await sc.Approve(a3.Id);
        var r3 = await (await s.Client.GetAsync($"/api/results/{a3.Id}")).Read<ResultDto>();
        Assert.Equal(2m, r3.Score); // single (1) + text (1); multiple — 0
    }

    [Fact] // ручная проверка текстовых ответов
    public async Task ManualReview_RulesAndSignature()
    {
        var sc = await Scenario.Create(_f);
        var s = await sc.NewStudent(); var other = await sc.NewStudent();
        var id = await sc.CompleteCorrectly(s, review: false);
        var res = await (await sc.Teacher.Client.GetAsync($"/api/results/{id}")).Read<ResultDto>();
        var text = res.Questions!.Single(q => q.NeedsReview);
        Assert.Equal(1m, text.SuggestedPoints); // автоподсказка: точное совпадение

        // студент не может выставлять оценки
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Client.PutJ($"/api/results/{id}/review", new ReviewRequest(new() { new ReviewGrade(text.TestQuestionId, 1) }))).StatusCode);
        // баллы вне диапазона и оценка нетекстового вопроса отклоняются
        Assert.Equal(HttpStatusCode.BadRequest, (await sc.Teacher.Client.PutJ($"/api/results/{id}/review", new ReviewRequest(new() { new ReviewGrade(text.TestQuestionId, 5) }))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await sc.Teacher.Client.PutJ($"/api/results/{id}/review", new ReviewRequest(new() { new ReviewGrade(res.Questions!.First(q => !q.NeedsReview).TestQuestionId, 1) }))).StatusCode);
        // чужой преподаватель не видит работу
        var stranger = await sc.NewTeacher();
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.Client.PutJ($"/api/results/{id}/review", new ReviewRequest(new() { new ReviewGrade(text.TestQuestionId, 1) }))).StatusCode);

        // преподаватель засчитывает ответ частично (0.5) → итог пересчитан, статус «проверено»
        var done = await (await sc.Teacher.Client.PutJ($"/api/results/{id}/review", new ReviewRequest(new() { new ReviewGrade(text.TestQuestionId, 0.5m) }))).Read<ResultDto>();
        Assert.Equal("Reviewed", done.ReviewState);
        Assert.True(done.IntegrityOk);
        Assert.Equal(3.5m, done.Score);
        Assert.Equal(3.5m, (await (await s.Client.GetAsync($"/api/results/{id}")).Read<ResultDto>()).Score);

        // подмена статуса «проверено» → «ждёт проверки» ломает подпись
        _f.RawExec("UPDATE Attempts SET ReviewState = 'Pending' WHERE Id = @id", ("@id", id.ToString().ToUpperInvariant()));
        Assert.False((await (await s.Client.GetAsync($"/api/results/{id}")).Read<ResultDto>()).IntegrityOk);
        await sc.Admin.CheckAudit(a => { Assert.Contains(AuditActions.AttemptReviewed, a); Assert.Contains(AuditActions.IntegrityViolation, a); });
    }

    [Fact]
    public async Task InvalidAnswers_AreRejected()
    {
        var sc = await Scenario.Create(_f);
        var s = await sc.NewStudent();
        var a = await sc.Start(s);
        var single = a.Questions.Single(q => q.Type == QuestionType.Single);
        var text = a.Questions.Single(q => q.Type == QuestionType.Text);
        string Url(Guid q) => $"/api/attempts/{a.Id}/answers/{q}";

        Assert.Equal(HttpStatusCode.BadRequest, (await s.Client.PutJ(Url(single.TestQuestionId), new AnswerPayload(new() { Guid.NewGuid() }, null))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Client.PutJ(Url(single.TestQuestionId), new AnswerPayload(single.Options.Select(o => o.Id).ToList(), null))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Client.PutJ(Url(text.TestQuestionId), new AnswerPayload(new() { single.Options[0].Id }, null))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Client.PutJ(Url(text.TestQuestionId), new AnswerPayload(null, new string('x', 2001)))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await s.Client.PutJ(Url(Guid.NewGuid()), new AnswerPayload(null, "x"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Client.PostJ($"/api/attempts/{a.Id}/events", new EventRequest("hack", null))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Client.PostJ($"/api/attempts/{a.Id}/events", new EventRequest("device_mismatch", null))).StatusCode); // серверное событие клиент слать не может
    }

    [Fact] // FUN-06
    public async Task AttemptLimit_IsEnforced()
    {
        var sc = await Scenario.Create(_f, maxAttempts: 2);
        var s = await sc.NewStudent();
        await sc.CompleteCorrectly(s);
        await sc.CompleteCorrectly(s);
        Assert.Equal(HttpStatusCode.Conflict, (await sc.TryStart(s)).StatusCode);
    }

    [Fact] // FUN-07
    public async Task OutsideAvailabilityWindow_StartDenied()
    {
        var future = await Scenario.Create(_f, fromOffset: TimeSpan.FromHours(2), toOffset: TimeSpan.FromHours(3));
        Assert.Equal(HttpStatusCode.Conflict, (await future.TryStart(await future.NewStudent())).StatusCode);

        var past = await Scenario.Create(_f, fromOffset: TimeSpan.FromHours(-3), toOffset: TimeSpan.FromHours(-2));
        Assert.Equal(HttpStatusCode.Conflict, (await past.TryStart(await past.NewStudent())).StatusCode);
    }

    [Fact] // FUN-02
    public async Task DifferentStudents_GetDifferentOrder()
    {
        // 8 вопросов: вероятность совпадения порядка случайно — 1/40320.
        var teacher = await _f.Teacher();
        var ids = new List<Guid>();
        for (var i = 0; i < 8; i++)
            ids.Add((await Scenario.CreateQuestion(teacher, new QuestionInput(QuestionType.Single, $"Вопрос {i} {Kit.Uniq("")}", null, 1m,
                new() { new("A", true), new("B", false), new("C", false), new("D", false), new("E", false), new("F", false) }))).Id);
        var groups = await (await teacher.Client.GetAsync("/api/groups")).Read<List<GroupDto>>();
        var now = _f.Clock.Now;
        var test = await (await teacher.Client.PostJ("/api/tests", new TestInput("Порядок", 30, 1, now.AddHours(-1), now.AddDays(1), ids))).Read<TestDto>();
        await teacher.Client.PutJ($"/api/tests/{test.Id}/assignments", new AssignRequest(new() { groups[0].Id }));

        var sc = await Scenario.Create(_f); // только для создания студентов в группе
        var s1 = await sc.NewStudent(); var s2 = await sc.NewStudent();
        var a1 = await sc.Start(s1, test.Id); var a2 = await sc.Start(s2, test.Id);

        Assert.NotEqual(a1.Questions.Select(q => q.TestQuestionId), a2.Questions.Select(q => q.TestQuestionId));

        // Варианты ответов тоже перемешиваются: сравниваем порядок текстов по одному и тому же вопросу.
        var byText2 = a2.Questions.ToDictionary(q => q.Text);
        Assert.Contains(a1.Questions, q1 =>
            !q1.Options.Select(o => o.Text).SequenceEqual(byText2[q1.Text].Options.Select(o => o.Text)));
    }

    [Fact] // FUN-03
    public async Task Reload_KeepsOrder_And_RestoresAnswers()
    {
        var sc = await Scenario.Create(_f);
        var s = await sc.NewStudent();
        var a = await sc.Start(s);
        var first = a.Questions[0];
        var payload = first.Type == QuestionType.Text ? new AnswerPayload(null, "черновик") : sc.Correct(first);
        await s.Client.PutJ($"/api/attempts/{a.Id}/answers/{first.TestQuestionId}", payload);

        var reloaded = await (await s.Client.GetAsync($"/api/attempts/{a.Id}")).Read<AttemptView>();
        Assert.Equal(a.Questions.Select(q => q.TestQuestionId), reloaded.Questions.Select(q => q.TestQuestionId));
        Assert.Equal(a.Questions.Select(q => string.Join(",", q.Options.Select(o => o.Id))),
                     reloaded.Questions.Select(q => string.Join(",", q.Options.Select(o => o.Id))));
        var restored = reloaded.Questions[0].Answer!;
        Assert.Equal(payload.Text, restored.Text);
        Assert.Equal(payload.OptionIds ?? new(), restored.OptionIds!.ToList());

        // «Мои тесты» знает об активной попытке — клиент может её восстановить
        var my = await (await s.Client.GetAsync("/api/my/tests")).Read<List<MyTestDto>>();
        Assert.Equal(a.Id, my.Single(t => t.Id == sc.TestId).ActiveAttemptId);
    }

    [Fact] // SEC-24 (интеграция)
    public async Task SuspiciousEvents_FlagTheAttemptForTeacher()
    {
        var sc = await Scenario.Create(_f);
        var s = await sc.NewStudent();
        var a = await sc.Start(s);
        for (var i = 0; i < 5; i++) await sc.SendEvent(s, a.Id, "blur");
        for (var i = 0; i < 2; i++) await sc.SendEvent(s, a.Id, "paste");
        await sc.Finish(s, a.Id);

        var row = (await (await sc.Teacher.Client.GetAsync($"/api/tests/{sc.TestId}/results")).Read<List<ResultRow>>()).Single(r => r.AttemptId == a.Id);
        Assert.Equal(35, row.SuspicionScore);
        Assert.True(row.Flagged);
    }

    [Fact]
    public async Task CleanAttempt_IsNotFlagged()
    {
        var sc = await Scenario.Create(_f);
        var s = await sc.NewStudent();
        var a = await sc.Start(s);
        await sc.SendEvent(s, a.Id, "heartbeat");
        await sc.SendEvent(s, a.Id, "blur");
        await sc.Finish(s, a.Id);
        var row = (await (await sc.Teacher.Client.GetAsync($"/api/tests/{sc.TestId}/results")).Read<List<ResultRow>>()).Single();
        Assert.False(row.Flagged);
    }

    [Fact] // FUN-09
    public async Task Statistics_AverageAndPerQuestionRates()
    {
        var sc = await Scenario.Create(_f);
        var good = await sc.NewStudent(); var bad = await sc.NewStudent();
        await sc.CompleteCorrectly(good);
        var a = await sc.Start(bad); await sc.Answer(bad, a, sc.Wrong); await sc.Finish(bad, a.Id); await sc.Approve(a.Id);

        var stats = await (await sc.Teacher.Client.GetAsync($"/api/tests/{sc.TestId}/stats")).Read<TestStats>();
        Assert.Equal(2, stats.Attempts);
        Assert.Equal(50.0, stats.AverageScorePercent);
        Assert.Equal(3, stats.Questions.Count);
        Assert.All(stats.Questions, q => Assert.Equal(0.5, q.CorrectRate));
    }

    [Fact] // FUN-08
    public async Task CsvExport_HasBom_AndNeutralizesFormulas()
    {
        var sc = await Scenario.Create(_f);
        var login = Kit.Uniq("csv");
        var user = await sc.Admin.CreateUser(login, Role.Student, fullName: "=HYPERLINK(\"http://evil\";\"x\")");
        var groups = await (await sc.Admin.Client.GetAsync("/api/groups")).Read<List<GroupDto>>();
        var members = groups.First(g => g.Id == sc.GroupId).MemberIds; members.Add(user.Id);
        await sc.Admin.Client.PutJ($"/api/groups/{sc.GroupId}/members", new SetMembersRequest(members));
        var s = await _f.LoginAs(login, Kit.StrongPassword);
        await sc.CompleteCorrectly(s);

        var resp = await sc.Teacher.Client.GetAsync($"/api/tests/{sc.TestId}/export.csv");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.StartsWith("text/csv", resp.Content.Headers.ContentType!.ToString());
        var bytes = await resp.Content.ReadAsByteArrayAsync();
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        var text = System.Text.Encoding.UTF8.GetString(bytes[3..]);
        Assert.Contains(login, text);
        Assert.DoesNotContain(";=HYPERLINK", text);
        Assert.Contains("'=HYPERLINK", text);
        await sc.Admin.CheckAudit(a => Assert.Contains(AuditActions.ResultsExported, a));
    }

    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+cmd", "'+cmd")]
    [InlineData("-2", "'-2")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("обычный", "обычный")]
    [InlineData("a;b", "\"a;b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData(null, "")]
    public void Csv_Escaping(string? input, string expected) => Assert.Equal(expected, ResultService.Csv(input));
}

/// <summary>Тесты со сдвигом времени — отдельный класс, чтобы не влиять на остальные.</summary>
public class DeadlineTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _f;
    public DeadlineTests(ApiFactory f) => _f = f;

    [Fact] // SEC-18
    public async Task AnswerAfterDeadline_Rejected_And_AttemptAutoFinished()
    {
        var sc = await Scenario.Create(_f, duration: 1);
        var s = await sc.NewStudent();
        var a = await sc.Start(s);
        var qs = a.Questions;
        // успеваем ответить на один вопрос
        await s.Client.PutJ($"/api/attempts/{a.Id}/answers/{qs[0].TestQuestionId}", qs[0].Type == QuestionType.Text ? new AnswerPayload(null, "Москва") : sc.Correct(qs[0]));

        _f.Clock.Advance(TimeSpan.FromMinutes(2)); // токен (10 мин) ещё жив
        var late = await s.Client.PutJ($"/api/attempts/{a.Id}/answers/{qs[1].TestQuestionId}", sc.Correct(qs[1]));
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);

        // FUN-04: попытка автозавершена, балл рассчитан только по ответам, данным вовремя
        await sc.Approve(a.Id);
        var res = await (await s.Client.GetAsync($"/api/results/{a.Id}")).Read<ResultDto>();
        Assert.True(res.IntegrityOk);
        Assert.Equal(qs[0].Type == QuestionType.Multiple ? 2m : 1m, res.Score);
        Assert.Equal(4m, res.MaxScore);
        // FinishedAt не позже дедлайна
        Assert.True(res.FinishedAt <= a.Deadline);
    }

    [Fact]
    public async Task OpeningExpiredAttempt_AutoFinishes()
    {
        var sc = await Scenario.Create(_f, duration: 1);
        var s = await sc.NewStudent();
        var a = await sc.Start(s);
        _f.Clock.Advance(TimeSpan.FromMinutes(3));
        var view = await (await s.Client.GetAsync($"/api/attempts/{a.Id}")).Read<AttemptView>();
        Assert.Equal(AttemptStatus.Finished, view.Status);
        Assert.Empty(view.Questions);
        Assert.Equal(HttpStatusCode.OK, (await s.Client.GetAsync($"/api/results/{a.Id}")).StatusCode);
    }

    [Fact]
    public async Task ExpiredActiveAttempt_DoesNotBlockNextAttempt_ButCountsTowardLimit()
    {
        var sc = await Scenario.Create(_f, maxAttempts: 2, duration: 1);
        var s = await sc.NewStudent();
        await sc.Start(s);
        _f.Clock.Advance(TimeSpan.FromMinutes(2));
        await sc.Start(s); // первая автозавершена, вторая стартует
        _f.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(HttpStatusCode.Conflict, (await sc.TryStart(s)).StatusCode); // лимит 2 исчерпан
    }
}
