using System.Security.Cryptography;
using System.Text;

namespace TestingSystem.Security.Authentication;

public sealed record NewRefreshToken(string Plain, string Hash, DateTime ExpiresAt);

/// <summary>Генерация refresh-токенов: 64 случайных байта, в БД попадает только SHA-256 хеш.</summary>
public sealed class RefreshTokenService
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);
    private readonly TimeProvider _clock;
    public RefreshTokenService(TimeProvider clock) => _clock = clock;

    public NewRefreshToken Generate()
    {
        var plain = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
        return new NewRefreshToken(plain, Hash(plain), _clock.GetUtcNow().UtcDateTime + Lifetime);
    }

    public static string Hash(string plain) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(plain))).ToLowerInvariant();
}
