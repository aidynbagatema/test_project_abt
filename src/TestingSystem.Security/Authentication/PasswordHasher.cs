using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;

namespace TestingSystem.Security.Authentication;

public interface IPasswordHasher
{
    string Hash(string password);
    bool Verify(string password, string hash);
}

/// <summary>Argon2id (параметры OWASP: m=19 МиБ, t=2, p=1). Формат: $argon2id$v=19$m=..,t=..,p=..$salt$hash.</summary>
public sealed class PasswordHasher : IPasswordHasher
{
    private const int SaltSize = 16, HashSize = 32;
    private readonly int _memoryKib, _iterations, _parallelism;

    public PasswordHasher(int memoryKib = 19456, int iterations = 2, int parallelism = 1)
    {
        _memoryKib = memoryKib; _iterations = iterations; _parallelism = parallelism;
    }

    public string Hash(string password)
    {
        if (string.IsNullOrEmpty(password)) throw new ArgumentException("Пустой пароль недопустим.", nameof(password));
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var hash = Compute(password, salt, _memoryKib, _iterations, _parallelism, HashSize);
        return $"$argon2id$v=19$m={_memoryKib},t={_iterations},p={_parallelism}${B64(salt)}${B64(hash)}";
    }

    public bool Verify(string password, string stored)
    {
        if (password.Length == 0)
        {
            Compute("x", new byte[SaltSize], _memoryKib, _iterations, _parallelism, HashSize); // выравниваем время
            return false; // пустой пароль не принимается никогда
        }
        try
        {
            var parts = stored.Split('$', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 5 || parts[0] != "argon2id") return false;
            var prm = parts[2].Split(',').Select(p => p.Split('=')).ToDictionary(a => a[0], a => int.Parse(a[1]));
            var salt = FromB64(parts[3]);
            var expected = FromB64(parts[4]);
            var actual = Compute(password, salt, prm["m"], prm["t"], prm["p"], expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (Exception e) when (e is FormatException or KeyNotFoundException or IndexOutOfRangeException or OverflowException)
        {
            return false;
        }
    }

    private static byte[] Compute(string password, byte[] salt, int m, int t, int p, int len)
    {
        using var argon = new Argon2id(Encoding.UTF8.GetBytes(password))
        {
            Salt = salt, MemorySize = m, Iterations = t, DegreeOfParallelism = p
        };
        return argon.GetBytes(len);
    }

    private static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=');
    private static byte[] FromB64(string s) => Convert.FromBase64String(s.PadRight((s.Length + 3) / 4 * 4, '='));
}
