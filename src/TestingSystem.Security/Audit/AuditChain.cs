using System.Security.Cryptography;
using System.Text;
using TestingSystem.Domain;

namespace TestingSystem.Security.Audit;

public sealed record ChainReport(bool IsValid, int Checked, long? FirstBrokenId, string? Reason);

/// <summary>
/// Hash_n = HMAC(key, Hash_{n-1} | Id | At | ActorId | Action | Details | Ip).
/// Поля кодируются с указанием длины, чтобы разделитель внутри данных не давал коллизий.
/// Ключ делает невозможным пересчёт всей цепочки без доступа к секретам.
/// </summary>
public static class AuditChain
{
    public static string ComputeHash(byte[] key, AuditLog e)
    {
        var sb = new StringBuilder();
        void F(string v) => sb.Append(v.Length).Append(':').Append(v).Append(';');
        F(e.PrevHash); F(e.Id.ToString());
        F(DateTime.SpecifyKind(e.At, DateTimeKind.Utc).Ticks.ToString());
        F(e.ActorId?.ToString("N") ?? ""); F(e.Action); F(e.Details); F(e.Ip);
        return Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }

    public static ChainReport Verify(byte[] key, IEnumerable<AuditLog> entriesInOrder)
    {
        var prevHash = "";
        var count = 0;
        foreach (var e in entriesInOrder)
        {
            count++;
            if (e.PrevHash != prevHash)
                return new ChainReport(false, count, e.Id, "Нарушена связь с предыдущей записью (запись удалена или заменена).");
            if (!CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(ComputeHash(key, e)), Encoding.ASCII.GetBytes(e.Hash ?? "")))
                return new ChainReport(false, count, e.Id, "Содержимое записи изменено.");
            prevHash = e.Hash;
        }
        return new ChainReport(true, count, null, null);
    }
}
