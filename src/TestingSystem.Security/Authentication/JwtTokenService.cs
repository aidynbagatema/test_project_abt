using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using TestingSystem.Domain;

namespace TestingSystem.Security.Authentication;

public sealed record AccessToken(string Token, string Jti, DateTime ExpiresAt);

public interface IJwtTokenService
{
    AccessToken Create(User user);
    TokenValidationParameters ValidationParameters { get; }
}

/// <summary>Access JWT: HS256, 10 минут, jti для отзыва, роль в claim «role».</summary>
public sealed class JwtTokenService : IJwtTokenService
{
    public const string Issuer = "TestingSystem";
    public const string Audience = "TestingSystem.Web";
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private readonly SymmetricSecurityKey _key;
    private readonly TimeProvider _clock;
    private readonly JsonWebTokenHandler _handler = new();

    public JwtTokenService(SecurityKeys keys, TimeProvider clock)
    {
        _key = new SymmetricSecurityKey(keys.Jwt);
        _clock = clock;
    }

    public AccessToken Create(User user)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var exp = now + Lifetime;
        var jti = Guid.NewGuid().ToString("N");
        var token = _handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = Audience,
            IssuedAt = now,
            NotBefore = now,
            Expires = exp,
            Claims = new Dictionary<string, object>
            {
                ["sub"] = user.Id.ToString(),
                ["jti"] = jti,
                ["name"] = user.Login,
                ["role"] = user.Role.ToString()
            },
            SigningCredentials = new SigningCredentials(_key, SecurityAlgorithms.HmacSha256)
        });
        return new AccessToken(token, jti, exp);
    }

    public TokenValidationParameters ValidationParameters => new()
    {
        ValidateIssuer = true, ValidIssuer = Issuer,
        ValidateAudience = true, ValidAudience = Audience,
        ValidateIssuerSigningKey = true, IssuerSigningKey = _key,
        ValidAlgorithms = new[] { SecurityAlgorithms.HmacSha256 }, // запрет alg=none и подмены алгоритма
        RequireExpirationTime = true,
        ValidateLifetime = true,
        ClockSkew = TimeSpan.Zero,
        LifetimeValidator = (nbf, exp, _, _) =>
        {
            var now = _clock.GetUtcNow().UtcDateTime;
            return exp.HasValue && exp.Value > now && (!nbf.HasValue || nbf.Value <= now);
        },
        NameClaimType = "name",
        RoleClaimType = "role"
    };
}
