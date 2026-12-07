using Microsoft.EntityFrameworkCore;
using TestingSystem.Api.Infrastructure;
using TestingSystem.Domain;
using TestingSystem.Infrastructure;
using TestingSystem.Security.Audit;
using TestingSystem.Security.Authentication;

namespace TestingSystem.Api.Services;

public sealed record AuthResult(AccessToken Access, NewRefreshToken Refresh, UserDto User);

public sealed class AuthService
{
    private static string? _dummyHash;
    private readonly AppDbContext _db;
    private readonly IPasswordHasher _hasher;
    private readonly IJwtTokenService _jwt;
    private readonly RefreshTokenService _refresh;
    private readonly IAuditService _audit;
    private readonly TimeProvider _clock;

    public AuthService(AppDbContext db, IPasswordHasher hasher, IJwtTokenService jwt, RefreshTokenService refresh,
        IAuditService audit, TimeProvider clock)
    {
        _db = db; _hasher = hasher; _jwt = jwt; _refresh = refresh; _audit = audit; _clock = clock;
    }

    public static UserDto ToDto(User u) => new(u.Id, u.Login, u.FullName, u.Role, u.IsActive);

    public async Task<AuthResult> LoginAsync(string? login, string? password, string ip)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        login = (login ?? "").Trim().ToLowerInvariant();
        password ??= "";
        // Один и тот же ответ для «нет пользователя» и «неверный пароль»; хеш считается в обоих случаях (выравнивание времени).
        if (login.Length is 0 or > 64 || password.Length > PasswordPolicy.MaxLength)
        {
            _hasher.Verify(password.Length > PasswordPolicy.MaxLength ? "" : password, DummyHash());
            throw new ApiException(401, "Неверный логин или пароль.");
        }

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Login == login);
        if (user == null || !user.IsActive)
        {
            _hasher.Verify(password, DummyHash());
            await _audit.WriteAsync(AuditActions.LoginFailed, $"login={Trim(login)}", user?.Id, ip);
            throw new ApiException(401, "Неверный логин или пароль.");
        }

        if (user.IsLockedOut(now))
        {
            await _audit.WriteAsync(AuditActions.LoginBlocked, $"login={Trim(login)}", user.Id, ip);
            throw new ApiException(423, "Учётная запись временно заблокирована из-за неудачных попыток входа.");
        }

        if (!_hasher.Verify(password, user.PasswordHash))
        {
            user.RegisterFailure(now);
            await _db.SaveChangesAsync();
            await _audit.WriteAsync(AuditActions.LoginFailed,
                $"login={Trim(login)}{(user.LockoutEnd.HasValue ? "; account locked" : "")}", user.Id, ip);
            throw new ApiException(401, "Неверный логин или пароль.");
        }

        user.RegisterSuccess();
        var result = await IssueAsync(user, Guid.NewGuid());
        await _audit.WriteAsync(AuditActions.LoginSuccess, "", user.Id, ip);
        return result;
    }

    public async Task<AuthResult> RefreshAsync(string? plainToken, string ip)
    {
        if (string.IsNullOrEmpty(plainToken)) throw new ApiException(401, "Сессия недействительна.");
        var now = _clock.GetUtcNow().UtcDateTime;
        var hash = RefreshTokenService.Hash(plainToken);
        var token = await _db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash);
        if (token == null) throw new ApiException(401, "Сессия недействительна.");

        if (token.RevokedAt != null)
        {
            // Повторное предъявление уже использованного токена — признак кражи: гасим всю цепочку.
            await RevokeFamilyAsync(token.FamilyId, now);
            await _db.SaveChangesAsync();
            await _audit.WriteAsync(AuditActions.RefreshReuse, $"family={token.FamilyId:N}", token.UserId, ip);
            throw new ApiException(401, "Сессия недействительна.");
        }
        if (token.ExpiresAt <= now) throw new ApiException(401, "Сессия истекла.");

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == token.UserId);
        if (user == null || !user.IsActive || user.IsLockedOut(now)) throw new ApiException(401, "Сессия недействительна.");

        var result = await IssueAsync(user, token.FamilyId, replacing: token, now);
        return result;
    }

    public async Task LogoutAsync(ICurrentUser who, string? plainRefresh)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        if (!string.IsNullOrEmpty(plainRefresh))
        {
            var hash = RefreshTokenService.Hash(plainRefresh);
            var t = await _db.RefreshTokens.FirstOrDefaultAsync(x => x.TokenHash == hash && x.UserId == who.Id);
            if (t != null) await RevokeFamilyAsync(t.FamilyId, now);
        }
        if (who.Jti != null && who.TokenExpiresAt is { } exp)
            _db.RevokedAccessTokens.Add(new RevokedAccessToken { Jti = who.Jti, ExpiresAt = exp });
        // Чистим записи, чей срок и так истёк.
        var stale = await _db.RevokedAccessTokens.Where(r => r.ExpiresAt < now).ToListAsync();
        _db.RevokedAccessTokens.RemoveRange(stale);
        await _db.SaveChangesAsync();
        await _audit.WriteAsync(AuditActions.Logout, "", who.Id, who.Ip);
    }

    public async Task RevokeAllForUserAsync(Guid userId)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var tokens = await _db.RefreshTokens.Where(t => t.UserId == userId && t.RevokedAt == null).ToListAsync();
        foreach (var t in tokens) t.RevokedAt = now;
    }

    private async Task<AuthResult> IssueAsync(User user, Guid family, RefreshToken? replacing = null, DateTime? now = null)
    {
        var access = _jwt.Create(user);
        var refresh = _refresh.Generate();
        var entity = new RefreshToken { UserId = user.Id, FamilyId = family, TokenHash = refresh.Hash, ExpiresAt = refresh.ExpiresAt };
        _db.RefreshTokens.Add(entity);
        if (replacing != null)
        {
            replacing.RevokedAt = now ?? _clock.GetUtcNow().UtcDateTime;
            replacing.ReplacedById = entity.Id;
        }
        await _db.SaveChangesAsync();
        return new AuthResult(access, refresh, ToDto(user));
    }

    private async Task RevokeFamilyAsync(Guid family, DateTime now)
    {
        var tokens = await _db.RefreshTokens.Where(t => t.FamilyId == family && t.RevokedAt == null).ToListAsync();
        foreach (var t in tokens) t.RevokedAt = now;
    }

    private string DummyHash() => _dummyHash ??= _hasher.Hash("dummy-password-for-timing");
    private static string Trim(string s) => s.Length > 64 ? s[..64] : s;
}
