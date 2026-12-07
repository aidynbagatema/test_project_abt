using System.Security.Cryptography;
using System.Text;

namespace TestingSystem.Security.Cryptography;

public interface IEncryptor
{
    string Encrypt(string plain, string aad);
    string Decrypt(string cipher, string aad);
}

/// <summary>
/// AES-256-GCM. Формат: v1.nonce.ciphertext.tag (Base64). AAD (тип записи, id, поле)
/// привязывает шифртекст к месту хранения: перенос в другую запись или поле ломает проверку тега.
/// </summary>
public sealed class AesGcmEncryptor : IEncryptor
{
    private const string Version = "v1";
    private readonly byte[] _key;

    public AesGcmEncryptor(SecurityKeys keys)
    {
        if (keys.Encryption.Length != 32) throw new ArgumentException("Нужен ключ AES-256 (32 байта).");
        _key = keys.Encryption;
    }

    public string Encrypt(string plain, string aad)
    {
        var data = Encoding.UTF8.GetBytes(plain);
        var nonce = RandomNumberGenerator.GetBytes(AesGcm.NonceByteSizes.MaxSize); // 12 байт, новый для каждого значения
        var cipher = new byte[data.Length];
        var tag = new byte[AesGcm.TagByteSizes.MaxSize];
        using var aes = new AesGcm(_key, tag.Length);
        aes.Encrypt(nonce, data, cipher, tag, Encoding.UTF8.GetBytes(aad));
        return string.Join('.', Version, Convert.ToBase64String(nonce), Convert.ToBase64String(cipher), Convert.ToBase64String(tag));
    }

    /// <exception cref="CryptographicException">Формат неверен или проверка тега/AAD не пройдена.</exception>
    public string Decrypt(string cipher, string aad)
    {
        var parts = cipher.Split('.');
        if (parts.Length != 4 || parts[0] != Version) throw new CryptographicException("Неподдерживаемый формат шифртекста.");
        try
        {
            var nonce = Convert.FromBase64String(parts[1]);
            var ct = Convert.FromBase64String(parts[2]);
            var tag = Convert.FromBase64String(parts[3]);
            var plain = new byte[ct.Length];
            using var aes = new AesGcm(_key, tag.Length);
            aes.Decrypt(nonce, ct, tag, plain, Encoding.UTF8.GetBytes(aad));
            return Encoding.UTF8.GetString(plain);
        }
        catch (FormatException e) { throw new CryptographicException("Повреждённый шифртекст.", e); }
        catch (ArgumentException e) { throw new CryptographicException("Повреждённый шифртекст.", e); }
    }
}
