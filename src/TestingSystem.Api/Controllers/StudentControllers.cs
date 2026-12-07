using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using TestingSystem.Api.Services;
using TestingSystem.Security.Http;

namespace TestingSystem.Api.Controllers;

[ApiController]
[Authorize(Roles = "Student")]
public class AttemptsController : ControllerBase
{
    private readonly AttemptService _attempts;
    public AttemptsController(AttemptService attempts) => _attempts = attempts;

    [HttpGet("api/my/tests")]
    public Task<List<MyTestDto>> MyTests() => _attempts.ListMyTestsAsync();

    [HttpGet("api/attempts/{id:guid}")]
    public Task<AttemptView> Get(Guid id) => _attempts.GetAsync(id);

    [HttpPut("api/attempts/{id:guid}/answers/{testQuestionId:guid}")]
    [EnableRateLimiting(RateLimitPolicies.Answers)]
    public async Task<IActionResult> Answer(Guid id, Guid testQuestionId, AnswerPayload payload)
    {
        await _attempts.SaveAnswerAsync(id, testQuestionId, payload);
        return NoContent();
    }

    [HttpPost("api/attempts/{id:guid}/events")]
    [EnableRateLimiting(RateLimitPolicies.Answers)]
    public async Task<IActionResult> Event(Guid id, EventRequest req)
    {
        await _attempts.AddEventAsync(id, req);
        return NoContent();
    }

    [HttpPost("api/attempts/{id:guid}/finish")]
    public async Task<object> Finish(Guid id) => new { attemptId = await _attempts.FinishAsync(id), resultUrl = $"/api/results/{id}" };
}

[ApiController]
public class ResultsController : ControllerBase
{
    private readonly ResultService _results;
    public ResultsController(ResultService results) => _results = results;

    [HttpGet("api/results")]
    [Authorize(Roles = "Student")]
    public Task<List<ResultRow>> Mine() => _results.ListMineAsync();

    /// <summary>События антисписывания попытки — только преподавателю, только по его тестам.</summary>
    [HttpGet("api/results/{attemptId:guid}/events")]
    [Authorize(Roles = "Teacher")]
    public Task<AttemptEventsDto> Events(Guid attemptId) => _results.GetEventsAsync(attemptId);

    /// <summary>Ручная проверка текстовых ответов: преподаватель ставит баллы, итог пересчитывается и заново подписывается.</summary>
    [HttpPut("api/results/{attemptId:guid}/review")]
    [Authorize(Roles = "Teacher")]
    public Task<ResultDto> Review(Guid attemptId, ReviewRequest req) => _results.ReviewAsync(attemptId, req);

    /// <summary>Студент видит только свои попытки (иначе 404), преподаватель — попытки по своим тестам.</summary>
    [HttpGet("api/results/{attemptId:guid}")]
    [Authorize(Roles = "Student,Teacher")]
    public Task<ResultDto> Get(Guid attemptId) =>
        User.IsInRole("Teacher") ? _results.GetForTeacherAsync(attemptId) : _results.GetForStudentAsync(attemptId);
}
