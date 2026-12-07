using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace TestingSystem.Security;

/// <summary>Набор секретов приложения. Значения никогда не пишутся в БД и репозиторий.</summary>
public sealed record SecurityKeys(byte[] Encryption, byte[] Signing, byte[] Audit, byte[] Jwt);

public static class KeyProvider
{
    public const string EncryptionVar = "TS_ENCRYPTION_KEY";
    public const string SigningVar = "TS_SIGNING_KEY";
    public const string AuditVar = "TS_AUDIT_KEY";
    public const string JwtVar = "TS_JWT_KEY";
    private static readonly string[] All = { EncryptionVar, SigningVar, AuditVar, JwtVar };

    /// <summary>
    /// Загружает ключи из конфигурации (переменные окружения / user-secrets).
    /// В Development недостающие ключи генерируются в файл <paramref name="devKeysPath"/>;
    /// в остальных средах отсутствие ключа — ошибка запуска.
    /// </summary>
    public static SecurityKeys Load(IConfiguration cfg, bool isDevelopment, string devKeysPath)
    {
        var values = All.ToDictionary(n => n, n => cfg[n]);
        var missing = values.Where(kv => string.IsNullOrWhiteSpace(kv.Value)).Select(kv => kv.Key).ToList();

        if (missing.Count > 0)
        {
            if (!isDevelopment)
                throw new InvalidOperationException(
                    "Не заданы обязательные ключи: " + string.Join(", ", missing) +
                    ". В Production приложение не запускается без ключей.");

            var dev = ReadDevFile(devKeysPath);
            var changed = false;
            foreach (var name in missing)
            {
                if (!dev.TryGetValue(name, out var v) || string.IsNullOrWhiteSpace(v))
                {
                    dev[name] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
                    changed = true;
                }
                values[name] = dev[name];
            }
            if (changed)
                File.WriteAllText(devKeysPath, JsonSerializer.Serialize(dev, new JsonSerializerOptions { WriteIndented = true }));
        }

        var keys = new SecurityKeys(
            Decode(EncryptionVar, values[EncryptionVar]!, exact: 32),
            Decode(SigningVar, values[SigningVar]!),
            Decode(AuditVar, values[AuditVar]!),
            Decode(JwtVar, values[JwtVar]!));

        // Разные назначения — разные ключи: компрометация одного не должна открывать остальные.
        var set = new[] { keys.Encryption, keys.Signing, keys.Audit, keys.Jwt };
        for (var i = 0; i < set.Length; i++)
            for (var j = i + 1; j < set.Length; j++)
                if (set[i].Length == set[j].Length && CryptographicOperations.FixedTimeEquals(set[i], set[j]))
                    throw new InvalidOperationException("Ключи " + All[i] + " и " + All[j] + " должны отличаться.");
        return keys;
    }

    private static byte[] Decode(string name, string b64, int? exact = null)
    {
        byte[] bytes;
        try { bytes = Convert.FromBase64String(b64); }
        catch (FormatException) { throw new InvalidOperationException($"{name}: значение не является Base64."); }
        var bad = exact is int n ? bytes.Length != n : bytes.Length < 32;
        if (bad)
            throw new InvalidOperationException($"{name}: неверная длина ключа ({(exact is int e ? $"ровно {e}" : "не менее 32")} байт).");
        return bytes;
    }

    private static Dictionary<string, string> ReadDevFile(string path)
    {
        if (!File.Exists(path)) return new();
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? new(); }
        catch (JsonException) { return new(); }
    }
}
