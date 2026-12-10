using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using TestingSystem.Domain;

namespace TestingSystem.Security.Cryptography;

public interface IResultSigner
{
    string Sign(Attempt attempt);
    bool Verify(Attempt attempt);
}

/// <summary>HMAC-SHA256 над AttemptId|StudentId|TestId|Score|MaxScore|FinishedAtUtc. Ключ подписи ≠ ключ шифрования.</summary>
public sealed class ResultSigner : IResultSigner
{
    private readonly byte[] _key;
    public ResultSigner(SecurityKeys keys) => _key = keys.Signing;

    public static string Canonical(Attempt a) => string.Join('|', new[] {
        a.Id.ToString("D"), a.StudentId.ToString("D"), a.TestId.ToString("D"),
        a.Score.ToString("0.0000", CultureInfo.InvariantCulture),
        a.MaxScore.ToString("0.0000", CultureInfo.InvariantCulture),
        // Округление до микросекунд: PostgreSQL хранит timestamp с точностью 1 мкс, а DateTime — 100 нс.
        // Без этого подпись, посчитанная до записи, не совпадает с подписью после чтения из Postgres (SQLite хранит полную точность).
        (a.FinishedAt.HasValue ? DateTime.SpecifyKind(a.FinishedAt.Value, DateTimeKind.Utc).Ticks / 10 * 10 : 0)
            .ToString(CultureInfo.InvariantCulture) }
        // Статус ручной проверки входит в подпись, только если он есть: подписи прежних результатов остаются действительными.
        .Concat(a.ReviewState == ReviewState.None ? Array.Empty<string>() : new[] { "R:" + a.ReviewState }));

    public string Sign(Attempt attempt) =>
        Convert.ToHexString(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(Canonical(attempt)))).ToLowerInvariant();

    public bool Verify(Attempt attempt)
    {
        if (string.IsNullOrEmpty(attempt.ResultSignature)) return false;
        var expected = Encoding.ASCII.GetBytes(Sign(attempt));
        var actual = Encoding.ASCII.GetBytes(attempt.ResultSignature);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }
}
