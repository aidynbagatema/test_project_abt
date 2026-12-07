using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TestingSystem.Api.Infrastructure;
using TestingSystem.Api.Services;
using TestingSystem.Infrastructure;
using TestingSystem.Security;
using TestingSystem.Security.AntiCheat;
using TestingSystem.Security.Audit;
using TestingSystem.Security.Authentication;
using TestingSystem.Security.Cryptography;
using TestingSystem.Security.Http;
using TestingSystem.Security.Logging;

var builder = WebApplication.CreateBuilder(args);

// Логи проходят через маскирование паролей, токенов и ключей.
builder.Logging.ClearProviders();
builder.Logging.AddProvider(new MaskingLoggerProvider());
builder.WebHost.ConfigureKestrel(o =>
{
    o.AddServerHeader = false;
    o.Limits.MaxRequestBodySize = 1_000_000;
});

DotEnv.AddTo(builder.Configuration, builder.Environment.ContentRootPath);

var services = builder.Services;
var env = builder.Environment;

// ---- модуль защиты ----
services.TryAddSingleton(TimeProvider.System);
services.AddSingleton(sp => KeyProvider.Load(sp.GetRequiredService<IConfiguration>(), env.IsDevelopment(),
    Path.Combine(env.ContentRootPath, ".dev-keys.json")));
services.AddSingleton<IPasswordHasher, PasswordHasher>(_ => new PasswordHasher());
services.AddSingleton<IEncryptor, AesGcmEncryptor>();
services.AddSingleton<IResultSigner, ResultSigner>();
services.AddSingleton<IJwtTokenService, JwtTokenService>();
services.AddSingleton<RefreshTokenService>();
services.AddSingleton<ISuspicionScorer, SuspicionScorer>();
services.AddSingleton<IAuditService, AuditService>();
services.AddAppRateLimiting();

// ---- данные ----
services.AddInfrastructure();

// ---- прикладной слой ----
services.AddHttpContextAccessor();
services.AddScoped<ICurrentUser, CurrentUser>();
services.AddScoped<AuthService>();
services.AddScoped<AttemptService>();
services.AddScoped<ResultService>();

// ---- аутентификация / авторизация ----
services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IJwtTokenService>((o, jwt) =>
    {
        o.MapInboundClaims = false; // claim-ы остаются «sub», «role», «jti»
        o.RequireHttpsMetadata = false;
        o.TokenValidationParameters = jwt.ValidationParameters;
        o.Events = new JwtBearerEvents
        {
            // Токен отозван (logout) или пользователь заблокирован / сменил роль — отказ до истечения срока токена.
            OnTokenValidated = async ctx =>
            {
                var db = ctx.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
                var jti = ctx.Principal?.FindFirst("jti")?.Value;
                var sub = Guid.TryParse(ctx.Principal?.FindFirst("sub")?.Value, out var g) ? g : Guid.Empty;
                var role = ctx.Principal?.FindFirst("role")?.Value;
                if (jti == null || await db.RevokedAccessTokens.AnyAsync(r => r.Jti == jti))
                {
                    ctx.Fail("revoked");
                    return;
                }
                var user = await db.Users.AsNoTracking().Where(u => u.Id == sub)
                    .Select(u => new { u.IsActive, Role = u.Role.ToString() }).FirstOrDefaultAsync();
                if (user is not { IsActive: true } || user.Role != role) ctx.Fail("user");
            }
        };
    });
services.AddAuthorization(o =>
    o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build()); // по умолчанию всё закрыто

// За обратным прокси (Render и т.п.): берём реальный IP клиента и схему https из X-Forwarded-*.
services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownNetworks.Clear();
    o.KnownProxies.Clear();
    o.ForwardLimit = 1;
});

services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

var app = builder.Build();

// Ключи проверяются на старте: в Production без ключей приложение не запускается.
_ = app.Services.GetRequiredService<SecurityKeys>();

var cfg = app.Configuration;
await DbSeeder.InitializeAsync(app.Services, seedDemo: env.IsDevelopment() && cfg.GetValue("Seed:Demo", true), cfg);

if (cfg.GetValue("Backup:OnStartup", true))
{
    try
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (db.Database.IsSqlite()) scope.ServiceProvider.GetRequiredService<IBackupService>().CreateBackup();
    }
    catch (Exception e)
    {
        app.Logger.LogWarning(e, "Не удалось создать резервную копию при старте.");
    }
}

app.UseForwardedHeaders();

// Проверка живости для хостинга: отвечает до редиректа на https и без авторизации.
app.Map("/healthz", b => b.Run(ctx => ctx.Response.WriteAsync("ok")));

app.UseMiddleware<ErrorHandlingMiddleware>();
app.UseMiddleware<SecurityHeadersMiddleware>();
if (!env.IsDevelopment()) app.UseHttpsRedirection();
app.UseDefaultFiles();
app.UseStaticFiles(); // собранный фронтенд (wwwroot); в разработке папки нет
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapFallbackToFile("{*path:regex(^(?!api/).*$)}", "index.html").AllowAnonymous(); // SPA: клиентские маршруты react-router

// Только для автотестов (SEC-22): включается конфигурацией, по умолчанию выключен.
if (cfg.GetValue("Diagnostics:EnableFailEndpoint", false))
    app.MapGet("/api/_diagnostics/fail", () =>
    {
        throw new InvalidOperationException("secret internal detail password=hunter2");
    }).AllowAnonymous();

app.Run();

public partial class Program;
