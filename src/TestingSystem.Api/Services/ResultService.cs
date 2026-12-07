using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using TestingSystem.Api.Infrastructure;
using TestingSystem.Domain;
using TestingSystem.Infrastructure;
using TestingSystem.Security.Audit;
using TestingSystem.Security.Cryptography;

namespace TestingSystem.Api.Services;

public sealed class ResultService
{
    private readonly AppDbContext _db;
    private readonly ICurrentUser _me;
    private readonly IResultSigner _signer;
    private readonly IAuditService _audit;

    public ResultService(AppDbContext db, ICurrentUser me, IResultSigner signer, IAuditService audit)
    {
        _db = db; _me = me; _signer = signer; _audit = audit;
    }

    private IQueryable<Attempt> FullAttempts() => _db.Attempts
        .Include(a => a.Answers)
        .Include(a => a.Test!).ThenInclude(t => t.Questions).ThenInclude(q => q.Question!).ThenInclude(q => q.Options)
        .AsSplitQuery();

    /// <summary>Подпись проверяется при каждом чтении; при несовпадении оценка не отдаётся (SEC-08).</summary>
    private async Task<bool> CheckIntegrityAsync(Attempt a)
    {
        if (_signer.Verify(a)) return true;
        await _audit.WriteAsync(AuditActions.IntegrityViolation, $"attempt={a.Id:N}; test={a.TestId:N}", _me.Id, _me.Ip);
        return false;
    }

    public async Task<ResultDto> GetForStudentAsync(Guid attemptId)
    {
        var a = await FullAttempts().FirstOrDefaultAsync(x => x.Id == attemptId && x.StudentId == _me.Id)
            ?? throw new ApiException(404, "Результат не найден."); // чужая попытка неотличима от несуществующей (IDOR)
        if (a.Status != AttemptStatus.Finished) throw new ApiException(409, "Попытка ещё не завершена.");
        var student = await _db.Users.AsNoTracking().FirstAsync(u => u.Id == a.StudentId);
        return await BuildAsync(a, student, withDetails: true);
    }

    public async Task<ResultDto> GetForTeacherAsync(Guid attemptId)
    {
        var a = await FullAttempts().FirstOrDefaultAsync(x => x.Id == attemptId
                && _db.Tests.Any(t => t.Id == x.TestId && t.AuthorId == _me.Id))
            ?? throw new ApiException(404, "Результат не найден.");
        if (a.Status != AttemptStatus.Finished) throw new ApiException(409, "Попытка ещё не завершена.");
        var student = await _db.Users.AsNoTracking().FirstAsync(u => u.Id == a.StudentId);
        return await BuildAsync(a, student, withDetails: true);
    }

    /// <summary>Журнал событий попытки по своему тесту. Heartbeat свёрнут в счётчик — иначе он заслоняет значимые события.</summary>
    public async Task<AttemptEventsDto> GetEventsAsync(Guid attemptId)
    {
        var a = await _db.Attempts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == attemptId
                && _db.Tests.Any(t => t.Id == x.TestId && t.AuthorId == _me.Id))
            ?? throw new ApiException(404, "Попытка не найдена.");
        var login = await _db.Users.AsNoTracking().Where(u => u.Id == a.StudentId).Select(u => u.Login).FirstAsync();
        var all = await _db.AttemptEvents.AsNoTracking().Where(e => e.AttemptId == attemptId).OrderBy(e => e.At).ToListAsync();
        var notable = all.Where(e => e.Type != "heartbeat").ToList();
        return new AttemptEventsDto(a.Id, login, a.SuspicionScore, a.Flagged, all.Count - notable.Count,
            notable.GroupBy(e => e.Type).ToDictionary(g => g.Key, g => g.Count()),
            notable.Select(e => new AttemptEventDto(e.Type, e.At, e.Details)).ToList());
    }

    public async Task<List<ResultRow>> ListMineAsync()
    {
        var attempts = await _db.Attempts.Include(a => a.Test)
            .Where(a => a.StudentId == _me.Id && a.Status == AttemptStatus.Finished)
            .OrderByDescending(a => a.StartedAt).ToListAsync();
        var me = await _db.Users.AsNoTracking().FirstAsync(u => u.Id == _me.Id);
        var rows = new List<ResultRow>();
        foreach (var a in attempts) rows.Add(await ToRowAsync(a, me));
        return rows;
    }

    public async Task<List<ResultRow>> ListForTestAsync(Guid testId)
    {
        await RequireOwnTestAsync(testId);
        var attempts = await _db.Attempts.Where(a => a.TestId == testId && a.Status == AttemptStatus.Finished)
            .OrderBy(a => a.StudentId).ThenBy(a => a.Number).ToListAsync();
        var ids = attempts.Select(a => a.StudentId).Distinct().ToList();
        var users = await _db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id);
        var rows = new List<ResultRow>();
        foreach (var a in attempts) rows.Add(await ToRowAsync(a, users[a.StudentId]));
        return rows;
    }

    public async Task<TestStats> StatsAsync(Guid testId)
    {
        var test = await RequireOwnTestAsync(testId);
        var attempts = await FullAttempts().Where(a => a.TestId == testId && a.Status == AttemptStatus.Finished).ToListAsync();
        var valid = new List<Attempt>();
        foreach (var a in attempts) if (a.ReviewState != ReviewState.Pending && await CheckIntegrityAsync(a)) valid.Add(a);

        var tqs = await _db.TestQuestions.Include(x => x.Question!).ThenInclude(q => q.Options)
            .Where(x => x.TestId == testId).OrderBy(x => x.Position).ToListAsync();
        var qstats = tqs.Select(tq =>
        {
            var answered = 0; var correct = 0;
            foreach (var a in valid)
            {
                var row = a.Answers.FirstOrDefault(x => x.TestQuestionId == tq.Id);
                var ans = Grader.Parse(row?.AnswerJson);
                if (ans != null) answered++;
                var isCorrect = a.ReviewState != ReviewState.None && tq.Question!.Type == QuestionType.Text
                    ? (row?.ManualPoints ?? 0) >= tq.Question.Points
                    : Grader.IsCorrect(tq.Question!, ans);
                if (isCorrect) correct++;
            }
            return new QuestionStat(tq.Id, tq.Question!.Text, answered, correct, valid.Count == 0 ? 0 : (double)correct / valid.Count);
        }).ToList();

        var avg = valid.Count == 0 ? 0 : valid.Where(a => a.MaxScore > 0).Select(a => (double)(a.Score / a.MaxScore) * 100).DefaultIfEmpty(0).Average();
        return new TestStats(valid.Count, Math.Round(avg, 2), qstats);
    }

    public async Task<byte[]> ExportCsvAsync(Guid testId)
    {
        var rows = await ListForTestAsync(testId);
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(';', "Логин", "ФИО", "Попытка", "Балл", "Максимум", "Процент", "Подозрительность", "Отмечена", "Целостность", "Завершена (UTC)", "Проверка"));
        foreach (var r in rows)
        {
            var pct = r.Score.HasValue && r.MaxScore is > 0 ? (r.Score.Value / r.MaxScore.Value * 100).ToString("0.##", CultureInfo.InvariantCulture) : "";
            sb.AppendLine(string.Join(';', Csv(r.StudentLogin), Csv(r.StudentName), r.Number.ToString(CultureInfo.InvariantCulture),
                Csv(r.Score?.ToString(CultureInfo.InvariantCulture)), Csv(r.MaxScore?.ToString(CultureInfo.InvariantCulture)), Csv(pct),
                r.SuspicionScore.ToString(CultureInfo.InvariantCulture), r.Flagged ? "да" : "нет",
                r.IntegrityOk ? "ок" : "НАРУШЕНА", Csv(r.FinishedAt?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
                r.ReviewState == "Pending" ? "ждёт проверки" : r.ReviewState == "Reviewed" ? "проверено" : ""));
        }
        await _audit.WriteAsync(AuditActions.ResultsExported, $"test={testId:N}; rows={rows.Count}", _me.Id, _me.Ip);
        return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(); // UTF-8 BOM для Excel
    }

    /// <summary>Экранирование ячейки CSV; значения, начинающиеся с = + - @, превращаются в текст (защита от CSV-инъекции).</summary>
    public static string Csv(string? value)
    {
        value ??= "";
        if (value.Length > 0 && "=+-@\t\r".Contains(value[0])) value = "'" + value;
        if (value.IndexOfAny(new[] { ';', '"', '\n', '\r' }) >= 0) value = "\"" + value.Replace("\"", "\"\"") + "\"";
        return value;
    }

    // ------------------------------------------------------------------

    private async Task<Test> RequireOwnTestAsync(Guid testId) =>
        await _db.Tests.FirstOrDefaultAsync(t => t.Id == testId && t.AuthorId == _me.Id)
        ?? throw new ApiException(404, "Тест не найден.");

    private async Task<ResultRow> ToRowAsync(Attempt a, User student)
    {
        var ok = await CheckIntegrityAsync(a);
        var hide = !ok || a.ReviewState == ReviewState.Pending; // до проверки текстовых ответов итог не показываем
        return new ResultRow(a.Id, student.Login, student.FullName, a.Number, a.FinishedAt, ok,
            hide ? null : a.Score, hide ? null : a.MaxScore, a.SuspicionScore, a.Flagged, a.ReviewState.ToString());
    }

    private async Task<ResultDto> BuildAsync(Attempt a, User student, bool withDetails)
    {
        var ok = await CheckIntegrityAsync(a);
        List<ResultQuestionView>? details = null;
        decimal autoEarned = 0, autoMax = 0;
        if (ok && withDetails)
        {
            details = new();
            foreach (var tq in a.Test!.Questions.OrderBy(x => x.Position))
            {
                var q = tq.Question!;
                var row = a.Answers.FirstOrDefault(x => x.TestQuestionId == tq.Id);
                var ans = Grader.Parse(row?.AnswerJson);
                var suggested = Grader.IsCorrect(q, ans) ? q.Points : 0;
                var needs = a.ReviewState != ReviewState.None && q.Type == QuestionType.Text;
                var earned = needs ? row?.ManualPoints ?? 0 : suggested;
                if (!needs) { autoEarned += suggested; autoMax += q.Points; }
                details.Add(new ResultQuestionView(tq.Id, q.Type, q.Text, q.Points, earned, earned >= q.Points,
                    ans?.OptionIds ?? new(), ans?.Text,
                    q.Options.Select(o => new OptionDto(o.Id, o.Text, o.IsCorrect)).ToList(),
                    q.Type == QuestionType.Text ? q.CorrectText : null,
                    needs, row?.ManualPoints, suggested));
            }
        }
        var pending = a.ReviewState == ReviewState.Pending;
        return new ResultDto(a.Id, a.TestId, a.Test!.Title, a.StudentId, student.Login, a.Number, a.FinishedAt, ok,
            ok && !pending ? a.Score : null, ok && !pending ? a.MaxScore : null, a.SuspicionScore, a.Flagged, details,
            a.ReviewState.ToString(), ok && a.ReviewState != ReviewState.None ? autoEarned : null, ok && a.ReviewState != ReviewState.None ? autoMax : null);
    }

    /// <summary>
    /// Ручная проверка. Итог = автоматически проверенные вопросы + баллы преподавателя за текстовые.
    /// После сохранения оценка пересчитывается и подписывается заново, действие пишется в журнал аудита.
    /// </summary>
    public async Task<ResultDto> ReviewAsync(Guid attemptId, ReviewRequest req)
    {
        var a = await FullAttempts().FirstOrDefaultAsync(x => x.Id == attemptId
                && _db.Tests.Any(t => t.Id == x.TestId && t.AuthorId == _me.Id))
            ?? throw new ApiException(404, "Результат не найден.");
        if (a.Status != AttemptStatus.Finished) throw new ApiException(409, "Попытка ещё не завершена.");
        if (a.ReviewState == ReviewState.None) throw new ApiException(409, "В этой работе нет ответов для ручной проверки.");
        if (!await CheckIntegrityAsync(a)) throw new ApiException(409, "Целостность результата нарушена — проверка невозможна.");

        var tqs = a.Test!.Questions.ToList();
        foreach (var g in req.Grades ?? new())
        {
            var tq = tqs.FirstOrDefault(x => x.Id == g.TestQuestionId && x.Question!.Type == QuestionType.Text)
                ?? throw new ApiException(400, "Оценивать можно только текстовые вопросы этого теста.");
            if (g.Points < 0 || g.Points > tq.Question!.Points)
                throw new ApiException(400, $"Баллы за вопрос: от 0 до {tq.Question.Points}.");
            var row = a.Answers.FirstOrDefault(x => x.TestQuestionId == tq.Id);
            if (row == null)
            {
                if (g.Points > 0) throw new ApiException(400, "На этот вопрос студент не отвечал — можно поставить только 0.");
                continue;
            }
            row.ManualPoints = Math.Round(g.Points, 2);
        }

        decimal score = 0; var allGraded = true;
        foreach (var tq in tqs)
        {
            var q = tq.Question!;
            var row = a.Answers.FirstOrDefault(x => x.TestQuestionId == tq.Id);
            if (q.Type == QuestionType.Text)
            {
                score += row?.ManualPoints ?? 0;
                var answered = !string.IsNullOrWhiteSpace(Grader.Parse(row?.AnswerJson)?.Text);
                if (answered && row!.ManualPoints == null) allGraded = false;
            }
            else if (Grader.IsCorrect(q, Grader.Parse(row?.AnswerJson))) score += q.Points;
        }
        a.Score = score;
        a.ReviewState = allGraded ? ReviewState.Reviewed : ReviewState.Pending;
        a.ResultSignature = _signer.Sign(a);
        await _db.SaveChangesAsync();
        await _audit.WriteAsync(AuditActions.AttemptReviewed, $"attempt={a.Id:N}; score={a.Score}/{a.MaxScore}; state={a.ReviewState}", _me.Id, _me.Ip);
        return await GetForTeacherAsync(attemptId);
    }
}
