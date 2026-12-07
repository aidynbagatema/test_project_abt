using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace TestingSystem.Security.Http;

/// <summary>NFR-08: CSP, HSTS, X-Frame-Options, X-Content-Type-Options, Referrer-Policy. Заголовки ставятся в OnStarting, поэтому есть и у ответов с ошибками.</summary>
public sealed class SecurityHeadersMiddleware
{
    private readonly RequestDelegate _next;
    public SecurityHeadersMiddleware(RequestDelegate next) => _next = next;

    public Task InvokeAsync(HttpContext ctx)
    {
        ctx.Response.OnStarting(() =>
        {
            var h = ctx.Response.Headers;
            h["Content-Security-Policy"] =
                "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; " +
                "connect-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";
            h["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains";
            h["X-Frame-Options"] = "DENY";
            h["X-Content-Type-Options"] = "nosniff";
            h["Referrer-Policy"] = "no-referrer";
            h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
            if (ctx.Request.Path.StartsWithSegments("/api"))
            {
                h["Cache-Control"] = "no-store";
                h["Pragma"] = "no-cache";
            }
            return Task.CompletedTask;
        });
        return _next(ctx);
    }
}

/// <summary>Защита cookie-эндпоинтов (refresh/logout) от CSRF: нужен заголовок, который кросс-сайтовая форма отправить не может.</summary>
public static class CsrfGuard
{
    public const string HeaderName = "X-Requested-With";
    public const string HeaderValue = "XMLHttpRequest";

    public static bool IsValid(HttpRequest request) =>
        request.Headers.TryGetValue(HeaderName, out var v) && v == HeaderValue;
}

public static class RateLimitPolicies
{
    public const string Login = "login";
    public const string Answers = "answers";
}

public static class RateLimitingExtensions
{
    /// <summary>NFR-09. Лимиты читаются из конфигурации лениво (после сборки хоста): RateLimit:LoginPerMinute, RateLimit:AnswersPerMinute.</summary>
    public static IServiceCollection AddAppRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(o => o.RejectionStatusCode = StatusCodes.Status429TooManyRequests);
        services.AddOptions<RateLimiterOptions>().Configure<IConfiguration>((o, cfg) =>
        {
            var login = cfg.GetValue("RateLimit:LoginPerMinute", 10);
            var answers = cfg.GetValue("RateLimit:AnswersPerMinute", 120);

            o.AddPolicy(RateLimitPolicies.Login, ctx =>
                RateLimitPartition.GetFixedWindowLimiter(
                    ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = login, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));

            o.AddPolicy(RateLimitPolicies.Answers, ctx =>
                RateLimitPartition.GetFixedWindowLimiter(
                    ctx.User.FindFirstValue("sub") ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = answers, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        });
        return services;
    }
}
