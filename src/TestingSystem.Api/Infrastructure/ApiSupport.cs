using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using TestingSystem.Domain;
using TestingSystem.Security.Logging;

namespace TestingSystem.Api.Infrastructure;

/// <summary>Ожидаемая бизнес-ошибка: превращается в ProblemDetails с указанным статусом.</summary>
public sealed class ApiException : Exception
{
    public int Status { get; }
    public ApiException(int status, string message) : base(message) => Status = status;
}

public interface ICurrentUser
{
    Guid Id { get; }
    Role Role { get; }
    string? Jti { get; }
    DateTime? TokenExpiresAt { get; }
    string Ip { get; }
    string? DeviceId { get; }
}

public sealed class CurrentUser : ICurrentUser
{
    private readonly IHttpContextAccessor _http;
    public CurrentUser(IHttpContextAccessor http) => _http = http;
    private HttpContext Ctx => _http.HttpContext ?? throw new InvalidOperationException("Нет HTTP-контекста.");
    private ClaimsPrincipal P => Ctx.User;

    public Guid Id => Guid.TryParse(P.FindFirstValue("sub"), out var id) ? id : throw new ApiException(401, "Требуется вход.");
    public Role Role => Enum.TryParse<Role>(P.FindFirstValue("role"), out var r) ? r : throw new ApiException(401, "Требуется вход.");
    public string? Jti => P.FindFirstValue("jti");
    public DateTime? TokenExpiresAt =>
        long.TryParse(P.FindFirstValue("exp"), out var e) ? DateTimeOffset.FromUnixTimeSeconds(e).UtcDateTime : null;
    public string Ip => Ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    public string? DeviceId => Ctx.Request.Headers["X-Device-Id"].FirstOrDefault();
}

/// <summary>Единый формат ошибок (ProblemDetails) без стек-трейсов и внутренних сообщений (T13).</summary>
public sealed class ErrorHandlingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ErrorHandlingMiddleware> _log;
    public ErrorHandlingMiddleware(RequestDelegate next, ILogger<ErrorHandlingMiddleware> log) { _next = next; _log = log; }

    public async Task InvokeAsync(HttpContext ctx)
    {
        try { await _next(ctx); }
        catch (ApiException e) { await Write(ctx, e.Status, e.Message); }
        catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested) { }
        catch (Exception e)
        {
            _log.LogError(e, "Необработанная ошибка. TraceId={TraceId}", ctx.TraceIdentifier);
            await Write(ctx, 500, "Внутренняя ошибка сервера.");
        }
    }

    private static Task Write(HttpContext ctx, int status, string detail)
    {
        if (ctx.Response.HasStarted) return Task.CompletedTask;
        ctx.Response.Clear();
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/problem+json";
        return ctx.Response.WriteAsJsonAsync(new ProblemDetails
        {
            Status = status,
            Title = status switch { 400 => "Некорректный запрос", 401 => "Не авторизован", 403 => "Доступ запрещён",
                404 => "Не найдено", 409 => "Конфликт", 423 => "Учётная запись заблокирована", _ => "Ошибка" },
            Detail = SensitiveDataFilter.Sanitize(detail),
            Extensions = { ["traceId"] = ctx.TraceIdentifier }
        }, options: null, contentType: "application/problem+json");
    }
}
