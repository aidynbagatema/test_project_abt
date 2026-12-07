using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using TestingSystem.Api.Infrastructure;
using TestingSystem.Domain;
using TestingSystem.Infrastructure;
using TestingSystem.Security.AntiCheat;
using TestingSystem.Security.Audit;
using TestingSystem.Security.Cryptography;

namespace TestingSystem.Api.Services;

/// <summary>Проверка ответов и детерминированное перемешивание по seed попытки.</summary>
public static class Grader
{
    public static string Normalize(string? s) =>
        Regex.Replace((s ?? "").Trim(), @"\s+", " ").ToLowerInvariant();

    public static bool IsCorrect(Question q, AnswerPayload? a)
    {
        if (a == null) return false;
        switch (q.Type)
        {
            case QuestionType.Single:
            {
                var sel = (a.OptionIds ?? new()).Distinct().ToList();
                var correct = q.Options.Where(o => o.IsCorrect).Select(o => o.Id).ToHashSet();
                return sel.Count == 1 && correct.Count == 1 && correct.Contains(sel[0]);
            }
            case QuestionType.Multiple:
            {
                var sel = (a.OptionIds ?? new()).ToHashSet();
                var correct = q.Options.Where(o => o.IsCorrect).Select(o => o.Id).ToHashSet();
                return correct.Count > 0 && sel.SetEquals(correct);
            }
            default:
            {
                var expected = Normalize(q.CorrectText);
                return expected.Length > 0 && Normalize(a.Text) == expected;
            }
        }
    }

    public static AnswerPayload? Parse(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<AnswerPayload>(json); } catch (JsonException) { return null; }
    }

    public static List<T> Shuffle<T>(IEnumerable<T> items, int seed)
    {
        var list = items.ToList();
        var rnd = new Random(seed);
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = rnd.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
        return list;
    }
}

public sealed class AttemptService
{
    private const int MaxEventsPerAttempt = 5000;
    private readonly AppDbContext _db;
    private readonly ICurrentUser _me;
    private readonly IAuditService _audit;
    private readonly IResultSigner _signer;
    private readonly ISuspicionScorer _scorer;
    private readonly TimeProvider _clock;

    public AttemptService(AppDbContext db, ICurrentUser me, IAuditService audit, IResultSigner signer,
        ISuspicionScorer scorer, TimeProvider clock)
    {
        _db = db; _me = me; _audit = audit; _signer = signer; _scorer = scorer; _clock = clock;
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    public async Task<List<MyTestDto>> ListMyTestsAsync()
    {
        var groupIds = await _db.GroupMembers.Where(m => m.UserId == _me.Id).Select(m => m.GroupId).ToListAsync();
        var tests = await _db.Tests
            .Where(t => _db.TestAssignments.Any(a => a.TestId == t.Id && groupIds.Contains(a.GroupId)))
            .ToListAsync();
        var attempts = await _db.Attempts.Where(a => a.StudentId == _me.Id).ToListAsync();
        var subjects = await _db.Subjects.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name);
        var now = Now;
        return tests.OrderBy(t => t.AvailableFrom).Select(t =>
        {
            var mine = attempts.Where(a => a.TestId == t.Id).ToList();
            var active = mine.FirstOrDefault(a => a.Status == AttemptStatus.InProgress && a.Deadline > now);
            return new MyTestDto(t.Id, t.Title, t.DurationMinutes, t.MaxAttempts, t.AvailableFrom, t.AvailableTo,
                mine.Count, active?.Id, t.IsAvailable(now), t.SubjectId is { } sid && subjects.TryGetValue(sid, out var sn) ? sn : null);
        }).ToList();
    }

    public async Task<AttemptView> StartAsync(Guid testId, string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId) || deviceId.Length > 128)
            throw new ApiException(400, "Не передан идентификатор устройства.");
        var now = Now;

        var test = await _db.Tests
            .Include(t => t.Questions).ThenInclude(q => q.Question!).ThenInclude(q => q.Options)
            .FirstOrDefaultAsync(t => t.Id == testId) ?? throw new ApiException(404, "Тест не найден.");

        var assigned = await _db.TestAssignments.AnyAsync(a => a.TestId == testId &&
            _db.GroupMembers.Any(m => m.GroupId == a.GroupId && m.UserId == _me.Id));
        if (!assigned) throw new ApiException(404, "Тест не найден."); // не раскрываем существование
        if (!test.IsAvailable(now)) throw new ApiException(409, "Тест недоступен в данный период.");

        var mine = await _db.Attempts.Where(a => a.TestId == testId && a.StudentId == _me.Id).ToListAsync();
        var active = mine.FirstOrDefault(a => a.Status == AttemptStatus.InProgress);
        if (active != null)
        {
            if (active.Deadline > now) throw new ApiException(409, "У вас уже есть незавершённая попытка этого теста.");
            await FinishAsync(active.Id);
            mine = await _db.Attempts.Where(a => a.TestId == testId && a.StudentId == _me.Id).ToListAsync();
        }
        if (mine.Count >= test.MaxAttempts) throw new ApiException(409, "Лимит попыток исчерпан.");
        if (test.Questions.Count == 0) throw new ApiException(409, "В тесте нет вопросов.");
        if (test.Questions.Any(q => q.Question == null || q.Question.Corrupted || q.Question.Options.Any(o => o.Corrupted)))
        {
            await _audit.WriteAsync(AuditActions.QuestionCorrupted, $"test={testId:N}", _me.Id, _me.Ip);
            throw new ApiException(409, "Тест временно недоступен: обнаружено повреждение данных.");
        }

        var attempt = new Attempt
        {
            TestId = testId,
            StudentId = _me.Id,
            Number = mine.Count + 1,
            Seed = RandomNumberGenerator.GetInt32(int.MaxValue),
            StartedAt = now,
            Deadline = now.AddMinutes(test.DurationMinutes),
            DeviceHash = DeviceBinding.Hash(deviceId)
        };
        _db.Attempts.Add(attempt);
        await _db.SaveChangesAsync();
        await _audit.WriteAsync(AuditActions.AttemptStarted, $"attempt={attempt.Id:N}; test={testId:N}", _me.Id, _me.Ip);
        attempt.Test = test;
        return BuildView(attempt, test, new List<AttemptAnswer>());
    }

    public async Task<AttemptView> GetAsync(Guid attemptId)
    {
        var a = await LoadFullAsync(attemptId);
        if (a.Status == AttemptStatus.InProgress)
        {
            if (Now >= a.Deadline) { await FinishInternalAsync(a); }
            else await EnforceDeviceAsync(a);
        }
        return BuildView(a, a.Test!, a.Answers);
    }

    public async Task SaveAnswerAsync(Guid attemptId, Guid testQuestionId, AnswerPayload payload)
    {
        var a = await _db.Attempts.FirstOrDefaultAsync(x => x.Id == attemptId && x.StudentId == _me.Id)
            ?? throw new ApiException(404, "Попытка не найдена.");
        if (a.Status != AttemptStatus.InProgress) throw new ApiException(409, "Попытка уже завершена.");
        await EnforceDeviceAsync(a);
        if (Now >= a.Deadline)
        {
            await FinishAsync(attemptId);
            throw new ApiException(409, "Время вышло, попытка завершена автоматически.");
        }

        var tq = await _db.TestQuestions.Include(x => x.Question!).ThenInclude(q => q.Options)
            .FirstOrDefaultAsync(x => x.Id == testQuestionId && x.TestId == a.TestId)
            ?? throw new ApiException(404, "Вопрос не найден.");
        var q = tq.Question!;

        var ids = (payload.OptionIds ?? new()).Distinct().ToList();
        var text = payload.Text;
        if (q.Type == QuestionType.Text)
        {
            if (ids.Count > 0) throw new ApiException(400, "Для текстового вопроса варианты не используются.");
            if (text != null && text.Length > 2000) throw new ApiException(400, "Ответ слишком длинный.");
        }
        else
        {
            if (!string.IsNullOrEmpty(text)) throw new ApiException(400, "Для вопроса с выбором текст не используется.");
            if (ids.Any(id => q.Options.All(o => o.Id != id))) throw new ApiException(400, "Неизвестный вариант ответа.");
            if (q.Type == QuestionType.Single && ids.Count > 1) throw new ApiException(400, "Допустим только один вариант.");
            text = null;
        }

        var json = JsonSerializer.Serialize(new AnswerPayload(ids, text));
        var existing = await _db.AttemptAnswers.FirstOrDefaultAsync(x => x.AttemptId == attemptId && x.TestQuestionId == testQuestionId);
        if (existing == null)
            _db.AttemptAnswers.Add(new AttemptAnswer { AttemptId = attemptId, TestQuestionId = testQuestionId, AnswerJson = json });
        else existing.AnswerJson = json;
        await _db.SaveChangesAsync();
    }

    public async Task AddEventAsync(Guid attemptId, EventRequest req)
    {
        if (req.Type == null || !AttemptEventTypes.ClientAllowed.Contains(req.Type))
            throw new ApiException(400, "Неизвестный тип события.");
        var a = await _db.Attempts.FirstOrDefaultAsync(x => x.Id == attemptId && x.StudentId == _me.Id)
            ?? throw new ApiException(404, "Попытка не найдена.");
        if (a.Status != AttemptStatus.InProgress) throw new ApiException(409, "Попытка уже завершена.");
        await EnforceDeviceAsync(a);
        if (Now >= a.Deadline)
        {
            await FinishAsync(attemptId);
            throw new ApiException(409, "Время вышло, попытка завершена автоматически.");
        }
        if (await _db.AttemptEvents.CountAsync(e => e.AttemptId == attemptId) >= MaxEventsPerAttempt)
            throw new ApiException(400, "Превышен лимит событий.");
        await RegisterEventAsync(a, req.Type, req.Details);
    }

    public async Task<Guid> FinishAsync(Guid attemptId)
    {
        var a = await LoadFullAsync(attemptId);
        if (a.Status == AttemptStatus.InProgress)
        {
            // Явное завершение требует того же устройства; автозавершение по таймеру — нет.
            if (Now < a.Deadline) await EnforceDeviceAsync(a);
            await FinishInternalAsync(a);
        }
        return a.Id; // идемпотентно: повторный вызов ничего не пересчитывает
    }

    // ------------------------------------------------------------------

    private async Task<Attempt> LoadFullAsync(Guid id) =>
        await _db.Attempts
            .Include(a => a.Answers).Include(a => a.Events)
            .Include(a => a.Test!).ThenInclude(t => t.Questions).ThenInclude(q => q.Question!).ThenInclude(q => q.Options)
            .AsSplitQuery()
            .FirstOrDefaultAsync(a => a.Id == id && a.StudentId == _me.Id)
        ?? throw new ApiException(404, "Попытка не найдена.");

    private async Task EnforceDeviceAsync(Attempt a)
    {
        if (DeviceBinding.Matches(a.DeviceHash, _me.DeviceId)) return;
        await RegisterEventAsync(a, AttemptEventTypes.DeviceMismatch, null);
        await _audit.WriteAsync(AuditActions.DeviceMismatch, $"attempt={a.Id:N}", _me.Id, _me.Ip);
        throw new ApiException(403, "Попытка привязана к другому устройству.");
    }

    private async Task RegisterEventAsync(Attempt a, string type, string? details)
    {
        _db.AttemptEvents.Add(new AttemptEvent
        {
            AttemptId = a.Id, Type = type, At = Now,
            Details = details is { Length: > 200 } ? details[..200] : details ?? ""
        });
        await _db.SaveChangesAsync();
        var events = await _db.AttemptEvents.Where(e => e.AttemptId == a.Id).ToListAsync();
        a.SuspicionScore = _scorer.Score(events);
        a.Flagged = _scorer.IsFlagged(a.SuspicionScore);
        await _db.SaveChangesAsync();
    }

    private async Task FinishInternalAsync(Attempt a)
    {
        decimal score = 0, max = 0;
        foreach (var tq in a.Test!.Questions)
        {
            var q = tq.Question!;
            max += q.Points;
            var ans = Grader.Parse(a.Answers.FirstOrDefault(x => x.TestQuestionId == tq.Id)?.AnswerJson);
            if (Grader.IsCorrect(q, ans)) score += q.Points;
        }
        var now = Now;
        a.Score = score;
        a.MaxScore = max;
        a.FinishedAt = now > a.Deadline ? a.Deadline : now;
        a.Status = AttemptStatus.Finished;
        a.SuspicionScore = _scorer.Score(a.Events);
        a.Flagged = _scorer.IsFlagged(a.SuspicionScore);
        // Есть текстовые вопросы — итог выставит преподаватель после ручной проверки.
        a.ReviewState = a.Test!.Questions.Any(t => t.Question!.Type == QuestionType.Text) ? ReviewState.Pending : ReviewState.None;
        a.ResultSignature = _signer.Sign(a);
        await _db.SaveChangesAsync();
        await _audit.WriteAsync(AuditActions.AttemptFinished,
            $"attempt={a.Id:N}; score={score}/{max}; review={a.ReviewState}; suspicion={a.SuspicionScore}", _me.Id, _me.Ip);
    }

    private AttemptView BuildView(Attempt a, Test test, IEnumerable<AttemptAnswer> answers)
    {
        var questions = new List<AttemptQuestionView>();
        if (a.Status == AttemptStatus.InProgress)
        {
            var ordered = Grader.Shuffle(test.Questions.OrderBy(q => q.Position), a.Seed);
            for (var i = 0; i < ordered.Count; i++)
            {
                var tq = ordered[i];
                var q = tq.Question!;
                var options = q.Type == QuestionType.Text
                    ? new List<Option>()
                    : Grader.Shuffle(q.Options.OrderBy(o => o.Id), unchecked(a.Seed * 31 + i))
                        .Select(o => new Option(o.Id, o.Text)).ToList();
                var saved = Grader.Parse(answers.FirstOrDefault(x => x.TestQuestionId == tq.Id)?.AnswerJson);
                questions.Add(new AttemptQuestionView(tq.Id, q.Type, q.Text, q.Points,
                    options.Select(o => new AttemptOptionView(o.Id, o.Text)).ToList(), saved));
            }
        }
        return new AttemptView(a.Id, a.TestId, test.Title, a.Status, a.Deadline, Now, questions);
    }

    private sealed record Option(Guid Id, string Text);
}
