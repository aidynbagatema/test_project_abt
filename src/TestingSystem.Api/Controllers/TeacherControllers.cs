using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TestingSystem.Api.Infrastructure;
using TestingSystem.Api.Services;
using TestingSystem.Domain;
using TestingSystem.Infrastructure;
using TestingSystem.Security.Audit;

namespace TestingSystem.Api.Controllers;

[ApiController]
[Route("api/questions")]
[Authorize(Roles = "Teacher")]
public class QuestionsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IAuditService _audit;
    private readonly ICurrentUser _me;
    public QuestionsController(AppDbContext db, IAuditService audit, ICurrentUser me) { _db = db; _audit = audit; _me = me; }

    private static QuestionDto ToDto(Question q) => new(q.Id, q.Type, q.Text, q.CorrectText, q.Points, q.Corrupted,
        q.Options.Select(o => new OptionDto(o.Id, o.Text, o.IsCorrect)).ToList(), q.SubjectId);

    [HttpGet]
    public async Task<List<QuestionDto>> List() =>
        (await _db.Questions.Include(q => q.Options).Where(q => q.AuthorId == _me.Id).ToListAsync()).Select(ToDto).ToList();

    [HttpGet("{id:guid}")]
    public async Task<QuestionDto> Get(Guid id) => ToDto(await Own(id));

    [HttpPost]
    public async Task<ActionResult<QuestionDto>> Create(QuestionInput input)
    {
        var q = new Question { AuthorId = _me.Id };
        await EnsureSubjectAsync(input.SubjectId);
        Apply(q, input);
        _db.Questions.Add(q);
        await _db.SaveChangesAsync();
        await _audit.WriteAsync(AuditActions.QuestionChanged, $"question={q.Id:N}; created", _me.Id, _me.Ip);
        return Created($"/api/questions/{q.Id}", ToDto(q));
    }

    [HttpPut("{id:guid}")]
    public async Task<QuestionDto> Update(Guid id, QuestionInput input)
    {
        var q = await Own(id);
        await EnsureSubjectAsync(input.SubjectId);
        if (q.SubjectId != input.SubjectId && await _db.TestQuestions.AnyAsync(t => t.QuestionId == id))
            throw new ApiException(409, "Вопрос используется в тесте — сменить предмет нельзя.");
        _db.AnswerOptions.RemoveRange(q.Options);
        q.Options = new();
        Apply(q, input);
        await _db.SaveChangesAsync();
        await _audit.WriteAsync(AuditActions.QuestionChanged, $"question={q.Id:N}; updated", _me.Id, _me.Ip);
        return ToDto(q);
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var q = await Own(id);
        if (await _db.TestQuestions.AnyAsync(t => t.QuestionId == id))
            throw new ApiException(409, "Вопрос используется в тесте и не может быть удалён.");
        _db.Questions.Remove(q);
        await _db.SaveChangesAsync();
        await _audit.WriteAsync(AuditActions.QuestionChanged, $"question={id:N}; deleted", _me.Id, _me.Ip);
        return NoContent();
    }

    private async Task<Question> Own(Guid id) =>
        await _db.Questions.Include(q => q.Options).FirstOrDefaultAsync(q => q.Id == id && q.AuthorId == _me.Id)
        ?? throw new ApiException(404, "Вопрос не найден.");

    private async Task EnsureSubjectAsync(Guid? subjectId)
    {
        if (subjectId is { } sid && !await _db.Subjects.AnyAsync(x => x.Id == sid)) throw new ApiException(400, "Предмет не найден.");
    }

    private static void Apply(Question q, QuestionInput i)
    {
        if (!Enum.IsDefined(i.Type)) throw new ApiException(400, "Неизвестный тип вопроса.");
        if (string.IsNullOrWhiteSpace(i.Text) || i.Text.Length > 4000) throw new ApiException(400, "Текст вопроса: 1–4000 символов.");
        if (i.Points is <= 0 or > 100) throw new ApiException(400, "Баллы: от 0 (не включая) до 100.");
        var opts = i.Options ?? new();
        if (opts.Count > 10 || opts.Any(o => string.IsNullOrWhiteSpace(o.Text) || o.Text!.Length > 1000))
            throw new ApiException(400, "Варианты: не более 10, текст 1–1000 символов.");
        switch (i.Type)
        {
            case QuestionType.Single:
                if (opts.Count < 2 || opts.Count(o => o.IsCorrect) != 1) throw new ApiException(400, "Одиночный выбор: минимум 2 варианта и ровно один верный.");
                break;
            case QuestionType.Multiple:
                if (opts.Count < 2 || !opts.Any(o => o.IsCorrect)) throw new ApiException(400, "Множественный выбор: минимум 2 варианта и хотя бы один верный.");
                break;
            default:
                if (opts.Count > 0) throw new ApiException(400, "Для текстового вопроса варианты не задаются.");
                if (string.IsNullOrWhiteSpace(i.CorrectText) || i.CorrectText.Length > 1000) throw new ApiException(400, "Укажите правильный ответ (до 1000 символов).");
                break;
        }
        q.SubjectId = i.SubjectId;
        q.Type = i.Type;
        q.Text = i.Text.Trim();
        q.CorrectText = i.Type == QuestionType.Text ? i.CorrectText!.Trim() : "";
        q.Points = i.Points;
        foreach (var o in opts)
            q.Options.Add(new AnswerOption { QuestionId = q.Id, Text = o.Text!.Trim(), IsCorrect = o.IsCorrect });
    }
}

[ApiController]
[Route("api/tests")]
public class TestsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IAuditService _audit;
    private readonly ICurrentUser _me;
    private readonly ResultService _results;
    private readonly AttemptService _attempts;

    public TestsController(AppDbContext db, IAuditService audit, ICurrentUser me, ResultService results, AttemptService attempts)
    {
        _db = db; _audit = audit; _me = me; _results = results; _attempts = attempts;
    }

    private static TestDto ToDto(Test t, bool hasAttempts) => new(t.Id, t.Title, t.DurationMinutes, t.MaxAttempts, t.AvailableFrom, t.AvailableTo,
        t.Questions.OrderBy(q => q.Position).Select(q => q.QuestionId).ToList(), t.Assignments.Select(a => a.GroupId).ToList(), hasAttempts, t.SubjectId);

    private Task<bool> HasAttempts(Guid testId) => _db.Attempts.AnyAsync(a => a.TestId == testId);

    // ---------- преподаватель ----------

    [HttpGet]
    [Authorize(Roles = "Teacher")]
    public async Task<List<TestDto>> List()
    {
        var tests = await _db.Tests.Include(t => t.Questions).Include(t => t.Assignments).AsNoTracking()
            .Where(t => t.AuthorId == _me.Id).OrderBy(t => t.AvailableFrom).ToListAsync();
        var ids = tests.Select(t => t.Id).ToList();
        var used = (await _db.Attempts.Where(a => ids.Contains(a.TestId)).Select(a => a.TestId).Distinct().ToListAsync()).ToHashSet();
        return tests.Select(t => ToDto(t, used.Contains(t.Id))).ToList();
    }

    [HttpGet("{id:guid}")]
    [Authorize(Roles = "Teacher")]
    public async Task<TestDto> Get(Guid id) => ToDto(await Own(id), await HasAttempts(id));

    /// <summary>Проверка полей теста; возвращает упорядоченный список id вопросов (только свои).</summary>
    private async Task<List<Guid>> ValidateAsync(TestInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Title) || input.Title.Length > 200) throw new ApiException(400, "Название теста: 1–200 символов.");
        if (input.DurationMinutes is < 1 or > 600) throw new ApiException(400, "Длительность: 1–600 минут.");
        if (input.MaxAttempts is < 1 or > 20) throw new ApiException(400, "Число попыток: 1–20.");
        if (input.AvailableTo <= input.AvailableFrom) throw new ApiException(400, "Окно доступа задано неверно.");
        var qids = (input.QuestionIds ?? new()).Distinct().ToList();
        if (qids.Count == 0) throw new ApiException(400, "Добавьте хотя бы один вопрос.");
        if (input.SubjectId is { } sid && !await _db.Subjects.AnyAsync(x => x.Id == sid)) throw new ApiException(400, "Предмет не найден.");
        var own = await _db.Questions.Where(q => qids.Contains(q.Id) && q.AuthorId == _me.Id).Select(q => new { q.Id, q.SubjectId }).ToListAsync();
        if (own.Count != qids.Count) throw new ApiException(400, "Можно использовать только свои вопросы.");
        if (input.SubjectId != null && own.Any(q => q.SubjectId != input.SubjectId))
            throw new ApiException(400, "Все вопросы теста должны относиться к выбранному предмету.");
        return qids;
    }

    [HttpPost]
    [Authorize(Roles = "Teacher")]
    public async Task<ActionResult<TestDto>> Create(TestInput input)
    {
        var qids = await ValidateAsync(input);
        var t = new Test
        {
            AuthorId = _me.Id, SubjectId = input.SubjectId, Title = input.Title!.Trim(), DurationMinutes = input.DurationMinutes, MaxAttempts = input.MaxAttempts,
            AvailableFrom = input.AvailableFrom.ToUniversalTime(), AvailableTo = input.AvailableTo.ToUniversalTime()
        };
        for (var i = 0; i < qids.Count; i++) t.Questions.Add(new TestQuestion { TestId = t.Id, QuestionId = qids[i], Position = i });
        _db.Tests.Add(t);
        await _db.SaveChangesAsync();
        await _audit.WriteAsync(AuditActions.TestChanged, $"test={t.Id:N}; created", _me.Id, _me.Ip);
        return Created($"/api/tests/{t.Id}", ToDto(t, false));
    }

    /// <summary>Редактирование допустимо, пока нет ни одной попытки: иначе поменялись бы условия уже начатых и подписанных результатов.</summary>
    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Teacher")]
    public async Task<TestDto> Update(Guid id, TestInput input)
    {
        var t = await Own(id);
        if (await HasAttempts(id)) throw new ApiException(409, "По тесту уже есть попытки — редактирование невозможно.");
        var qids = await ValidateAsync(input);

        t.SubjectId = input.SubjectId;
        t.Title = input.Title!.Trim();
        t.DurationMinutes = input.DurationMinutes;
        t.MaxAttempts = input.MaxAttempts;
        t.AvailableFrom = input.AvailableFrom.ToUniversalTime();
        t.AvailableTo = input.AvailableTo.ToUniversalTime();
        _db.TestQuestions.RemoveRange(t.Questions);
        t.Questions = new();
        for (var i = 0; i < qids.Count; i++) t.Questions.Add(new TestQuestion { TestId = id, QuestionId = qids[i], Position = i });
        await _db.SaveChangesAsync();
        await _audit.WriteAsync(AuditActions.TestChanged, $"test={id:N}; updated", _me.Id, _me.Ip);
        return ToDto(t, false);
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Teacher")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var t = await Own(id);
        if (await _db.Attempts.AnyAsync(a => a.TestId == id)) throw new ApiException(409, "По тесту есть попытки — удаление невозможно.");
        _db.Tests.Remove(t);
        await _db.SaveChangesAsync();
        await _audit.WriteAsync(AuditActions.TestChanged, $"test={id:N}; deleted", _me.Id, _me.Ip);
        return NoContent();
    }

    [HttpPut("{id:guid}/assignments")]
    [Authorize(Roles = "Teacher")]
    public async Task<TestDto> Assign(Guid id, AssignRequest req)
    {
        var t = await Own(id);
        var gids = (req.GroupIds ?? new()).Distinct().ToList();
        if (await _db.Groups.CountAsync(g => gids.Contains(g.Id)) != gids.Count) throw new ApiException(400, "Неизвестная группа.");
        t.Assignments.Clear();
        foreach (var g in gids) t.Assignments.Add(new TestAssignment { TestId = id, GroupId = g });
        await _db.SaveChangesAsync();
        await _audit.WriteAsync(AuditActions.TestChanged, $"test={id:N}; groups={gids.Count}", _me.Id, _me.Ip);
        return ToDto(t, await HasAttempts(id));
    }

    [HttpGet("{id:guid}/results")]
    [Authorize(Roles = "Teacher")]
    public Task<List<ResultRow>> Results(Guid id) => _results.ListForTestAsync(id);

    [HttpGet("{id:guid}/stats")]
    [Authorize(Roles = "Teacher")]
    public Task<TestStats> Stats(Guid id) => _results.StatsAsync(id);

    [HttpGet("{id:guid}/export.csv")]
    [Authorize(Roles = "Teacher")]
    public async Task<IActionResult> Export(Guid id) =>
        File(await _results.ExportCsvAsync(id), "text/csv; charset=utf-8", $"results-{id:N}.csv");

    // ---------- студент ----------

    [HttpPost("{id:guid}/attempts")]
    [Authorize(Roles = "Student")]
    public async Task<ActionResult<AttemptView>> Start(Guid id, StartAttemptRequest req) =>
        StatusCode(201, await _attempts.StartAsync(id, req.DeviceId));

    private async Task<Test> Own(Guid id) =>
        await _db.Tests.Include(t => t.Questions).Include(t => t.Assignments)
            .FirstOrDefaultAsync(t => t.Id == id && t.AuthorId == _me.Id)
        ?? throw new ApiException(404, "Тест не найден.");
}

/// <summary>Справочник предметов. Предмет можно добавить из роли преподавателя или администратора; виден всем преподавателям.</summary>
[ApiController]
[Route("api/subjects")]
[Authorize(Roles = "Teacher,Admin")]
public class SubjectsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IAuditService _audit;
    private readonly ICurrentUser _me;
    public SubjectsController(AppDbContext db, IAuditService audit, ICurrentUser me) { _db = db; _audit = audit; _me = me; }

    private bool IsAdmin => User.IsInRole("Admin");

    [HttpGet]
    public async Task<List<SubjectDto>> List()
    {
        var subjects = await _db.Subjects.AsNoTracking().OrderBy(s => s.Name).ToListAsync();
        // Преподаватель видит счётчики по своим вопросам и тестам, администратор — по всем.
        var qs = _db.Questions.AsNoTracking().Where(q => q.SubjectId != null);
        var ts = _db.Tests.AsNoTracking().Where(t => t.SubjectId != null);
        if (!IsAdmin) { qs = qs.Where(q => q.AuthorId == _me.Id); ts = ts.Where(t => t.AuthorId == _me.Id); }
        var qc = (await qs.GroupBy(q => q.SubjectId).Select(g => new { g.Key, N = g.Count() }).ToListAsync()).ToDictionary(x => x.Key!.Value, x => x.N);
        var tc = (await ts.GroupBy(t => t.SubjectId).Select(g => new { g.Key, N = g.Count() }).ToListAsync()).ToDictionary(x => x.Key!.Value, x => x.N);
        return subjects.Select(s => new SubjectDto(s.Id, s.Name, qc.GetValueOrDefault(s.Id), tc.GetValueOrDefault(s.Id), IsAdmin || s.CreatedById == _me.Id)).ToList();
    }

    private async Task<string> CheckNameAsync(string? raw, Guid? exceptId)
    {
        var name = (raw ?? "").Trim();
        if (name.Length is < 2 or > 120) throw new ApiException(400, "Название предмета: 2–120 символов.");
        var all = await _db.Subjects.AsNoTracking().Select(s => new { s.Id, s.Name }).ToListAsync();
        if (all.Any(s => s.Id != exceptId && string.Equals(s.Name, name, StringComparison.CurrentCultureIgnoreCase)))
            throw new ApiException(409, "Такой предмет уже есть.");
        return name;
    }

    [HttpPost]
    public async Task<ActionResult<SubjectDto>> Create(SubjectInput input)
    {
        var s = new Subject { Name = await CheckNameAsync(input.Name, null), CreatedById = _me.Id };
        _db.Subjects.Add(s);
        await _db.SaveChangesAsync();
        await _audit.WriteAsync(AuditActions.SubjectChanged, $"subject={s.Id:N}; created", _me.Id, _me.Ip);
        return Created($"/api/subjects/{s.Id}", new SubjectDto(s.Id, s.Name, 0, 0, true));
    }

    [HttpPut("{id:guid}")]
    public async Task<SubjectDto> Rename(Guid id, SubjectInput input)
    {
        var s = await Manageable(id);
        s.Name = await CheckNameAsync(input.Name, id);
        await _db.SaveChangesAsync();
        await _audit.WriteAsync(AuditActions.SubjectChanged, $"subject={id:N}; renamed", _me.Id, _me.Ip);
        return new SubjectDto(s.Id, s.Name, 0, 0, true);
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var s = await Manageable(id);
        if (await _db.Questions.AnyAsync(q => q.SubjectId == id) || await _db.Tests.AnyAsync(t => t.SubjectId == id))
            throw new ApiException(409, "В предмете есть вопросы или тесты — удаление невозможно.");
        _db.Subjects.Remove(s);
        await _db.SaveChangesAsync();
        await _audit.WriteAsync(AuditActions.SubjectChanged, $"subject={id:N}; deleted", _me.Id, _me.Ip);
        return NoContent();
    }

    /// <summary>Менять и удалять предмет может его создатель или администратор.</summary>
    private async Task<Subject> Manageable(Guid id)
    {
        var s = await _db.Subjects.FirstOrDefaultAsync(x => x.Id == id) ?? throw new ApiException(404, "Предмет не найден.");
        if (!IsAdmin && s.CreatedById != _me.Id) throw new ApiException(403, "Изменять предмет может его создатель или администратор.");
        return s;
    }
}
