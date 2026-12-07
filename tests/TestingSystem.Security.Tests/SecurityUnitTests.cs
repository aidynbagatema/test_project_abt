using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TestingSystem.Domain;
using TestingSystem.Security;
using TestingSystem.Security.AntiCheat;
using TestingSystem.Security.Audit;
using TestingSystem.Security.Authentication;
using TestingSystem.Security.Cryptography;
using TestingSystem.Security.Logging;

namespace TestingSystem.Security.Tests;

internal static class Keys
{
    public static SecurityKeys Create() => new(
        RandomNumberGenerator.GetBytes(32), RandomNumberGenerator.GetBytes(32),
        RandomNumberGenerator.GetBytes(32), RandomNumberGenerator.GetBytes(32));
}

public class PasswordPolicyTests // SEC-03
{
    [Theory]
    [InlineData("12345")]
    [InlineData("alllowercase")]          // один класс
    [InlineData("ALLUPPER12")]            // два класса
    [InlineData("Short1!")]               // короче 10
    public void WeakPasswords_AreRejected(string pw) =>
        Assert.NotEmpty(PasswordPolicy.Validate(pw));

    [Theory]
    [InlineData("Abcdefgh12")]            // 3 класса
    [InlineData("correct-Horse-battery")] // 3 класса
    [InlineData("Aa1!Aa1!Aa1!")]
    public void StrongPasswords_AreAccepted(string pw) =>
        Assert.Empty(PasswordPolicy.Validate(pw));

    [Fact] public void Empty_IsRejected() => Assert.NotEmpty(PasswordPolicy.Validate(""));
    [Fact] public void TooLong_IsRejected() => Assert.NotEmpty(PasswordPolicy.Validate(new string('a', 129) + "A1"));
    [Fact] public void ContainingLogin_IsRejected() => Assert.NotEmpty(PasswordPolicy.Validate("Ivanov12345!", "ivanov"));
}

public class PasswordHasherTests // SEC-04
{
    // Облегчённые параметры, чтобы тесты были быстрыми; формат и логика те же.
    private readonly PasswordHasher _h = new(memoryKib: 256, iterations: 1, parallelism: 1);

    [Fact]
    public void Hash_IsArgon2id_AndNotThePassword()
    {
        var hash = _h.Hash("Secret#12345");
        Assert.StartsWith("$argon2id$v=19$", hash);
        Assert.DoesNotContain("Secret#12345", hash);
    }

    [Fact]
    public void Salt_MakesHashesDifferent() =>
        Assert.NotEqual(_h.Hash("Same#Password1"), _h.Hash("Same#Password1"));

    [Fact]
    public void Verify_AcceptsCorrect_RejectsWrong()
    {
        var hash = _h.Hash("Secret#12345");
        Assert.True(_h.Verify("Secret#12345", hash));
        Assert.False(_h.Verify("secret#12345", hash));
    }

    [Theory]
    [InlineData("")]
    [InlineData("plaintext")]
    [InlineData("$argon2id$v=19$m=x,t=1,p=1$AAAA$BBBB")]
    [InlineData("$argon2id$v=19$m=256,t=1,p=1$!!!$!!!")]
    public void Verify_GarbageHash_ReturnsFalse_NoException(string stored) =>
        Assert.False(_h.Verify("whatever", stored));

    [Fact]
    public void EmptyPassword_NeverVerifies_AndCannotBeHashed()
    {
        Assert.False(_h.Verify("", _h.Hash("Secret#12345")));
        Assert.Throws<ArgumentException>(() => _h.Hash(""));
    }

    [Fact]
    public void Verify_UsesParametersFromStoredHash()
    {
        var old = new PasswordHasher(128, 1, 1).Hash("Pass#word123");
        Assert.True(new PasswordHasher(256, 2, 1).Verify("Pass#word123", old));
    }
}

public class EncryptionTests // SEC-09
{
    private readonly AesGcmEncryptor _e = new(Keys.Create());

    [Fact]
    public void RoundTrip_Works_WithUnicode()
    {
        var c = _e.Encrypt("Столица Франции — Париж 🗼", "Question|1|Text");
        Assert.Equal("Столица Франции — Париж 🗼", _e.Decrypt(c, "Question|1|Text"));
    }

    [Fact]
    public void Format_IsV1_NonceCipherTag_AndNonceIsRandom()
    {
        var a = _e.Encrypt("x", "aad").Split('.');
        var b = _e.Encrypt("x", "aad").Split('.');
        Assert.Equal(4, a.Length);
        Assert.Equal("v1", a[0]);
        Assert.Equal(12, Convert.FromBase64String(a[1]).Length);
        Assert.Equal(16, Convert.FromBase64String(a[3]).Length);
        Assert.NotEqual(a[1], b[1]);
    }

    [Fact]
    public void CiphertextMovedBetweenRecords_Fails() =>
        Assert.ThrowsAny<CryptographicException>(() =>
            _e.Decrypt(_e.Encrypt("secret", "Question|A|Text"), "Question|B|Text"));

    [Fact]
    public void CiphertextMovedBetweenFields_Fails() =>
        Assert.ThrowsAny<CryptographicException>(() =>
            _e.Decrypt(_e.Encrypt("secret", "Question|A|Text"), "Question|A|CorrectText"));

    [Fact]
    public void TamperedCiphertext_Fails()
    {
        var p = _e.Encrypt("secret value", "aad").Split('.');
        var ct = Convert.FromBase64String(p[2]);
        ct[0] ^= 0x01;
        p[2] = Convert.ToBase64String(ct);
        Assert.ThrowsAny<CryptographicException>(() => _e.Decrypt(string.Join('.', p), "aad"));
    }

    [Fact]
    public void WrongKey_Fails() =>
        Assert.ThrowsAny<CryptographicException>(() =>
            new AesGcmEncryptor(Keys.Create()).Decrypt(_e.Encrypt("x", "aad"), "aad"));

    [Theory]
    [InlineData("")]
    [InlineData("v2.a.b.c")]
    [InlineData("v1.!!.!!.!!")]
    [InlineData("v1.AAAA.AAAA.AAAA")]
    public void Garbage_ThrowsCryptographicException(string s) =>
        Assert.ThrowsAny<CryptographicException>(() => _e.Decrypt(s, "aad"));

    [Fact]
    public void Constructor_RejectsWrongKeyLength() =>
        Assert.Throws<ArgumentException>(() =>
            new AesGcmEncryptor(new SecurityKeys(new byte[16], new byte[32], new byte[32], new byte[32])));
}

public class ResultSignerTests // SEC-08 (unit-level)
{
    private readonly ResultSigner _s = new(Keys.Create());

    private static Attempt Finished() => new()
    {
        Id = Guid.NewGuid(), StudentId = Guid.NewGuid(), TestId = Guid.NewGuid(),
        Score = 7.5m, MaxScore = 10m, FinishedAt = new DateTime(2026, 5, 1, 10, 0, 0, DateTimeKind.Utc)
    };

    [Fact]
    public void SignedAttempt_Verifies()
    {
        var a = Finished(); a.ResultSignature = _s.Sign(a);
        Assert.True(_s.Verify(a));
    }

    [Fact]
    public void ChangingAnySignedField_BreaksSignature()
    {
        void Case(Action<Attempt> tamper)
        {
            var a = Finished(); a.ResultSignature = _s.Sign(a);
            tamper(a);
            Assert.False(_s.Verify(a));
        }
        Case(a => a.Score = 10m);
        Case(a => a.MaxScore = 5m);
        Case(a => a.StudentId = Guid.NewGuid());
        Case(a => a.TestId = Guid.NewGuid());
        Case(a => a.Id = Guid.NewGuid());
        Case(a => a.FinishedAt = a.FinishedAt!.Value.AddSeconds(1));
    }

    [Fact]
    public void DifferentKey_DoesNotVerify()
    {
        var a = Finished(); a.ResultSignature = _s.Sign(a);
        Assert.False(new ResultSigner(Keys.Create()).Verify(a));
    }

    [Fact]
    public void MissingSignature_DoesNotVerify() => Assert.False(_s.Verify(Finished()));

    [Fact]
    public void KindOfDateTime_DoesNotChangeSignature()
    {
        var a = Finished(); var sig = _s.Sign(a);
        a.FinishedAt = DateTime.SpecifyKind(a.FinishedAt!.Value, DateTimeKind.Unspecified);
        Assert.Equal(sig, _s.Sign(a));
    }
}

public class AuditChainTests // SEC-20
{
    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);

    private static List<AuditLog> Build(int n)
    {
        var list = new List<AuditLog>();
        for (var i = 1; i <= n; i++)
        {
            var e = new AuditLog
            {
                Id = i, At = new DateTime(2026, 1, 1, 0, 0, i, DateTimeKind.Utc), ActorId = Guid.NewGuid(),
                Action = "Act" + i, Details = "d" + i, Ip = "127.0.0.1", PrevHash = i == 1 ? "" : list[^1].Hash
            };
            e.Hash = AuditChain.ComputeHash(Key, e);
            list.Add(e);
        }
        return list;
    }

    [Fact]
    public void IntactChain_IsValid()
    {
        var r = AuditChain.Verify(Key, Build(10));
        Assert.True(r.IsValid);
        Assert.Equal(10, r.Checked);
        Assert.Null(r.FirstBrokenId);
    }

    [Fact]
    public void EmptyChain_IsValid() => Assert.True(AuditChain.Verify(Key, Array.Empty<AuditLog>()).IsValid);

    [Fact]
    public void Modification_IsDetected_AtThatRecord()
    {
        var chain = Build(10);
        chain[4].Details = "tampered";
        var r = AuditChain.Verify(Key, chain);
        Assert.False(r.IsValid);
        Assert.Equal(5, r.FirstBrokenId);
    }

    [Fact]
    public void Deletion_IsDetected_AtNextRecord()
    {
        var chain = Build(10);
        chain.RemoveAt(3); // удалили запись Id=4
        var r = AuditChain.Verify(Key, chain);
        Assert.False(r.IsValid);
        Assert.Equal(5, r.FirstBrokenId);
    }

    [Fact]
    public void DeletingFirstRecord_IsDetected()
    {
        var chain = Build(5); chain.RemoveAt(0);
        Assert.Equal(2, AuditChain.Verify(Key, chain).FirstBrokenId);
    }

    [Fact]
    public void Reordering_IsDetected()
    {
        var chain = Build(5);
        (chain[1], chain[2]) = (chain[2], chain[1]);
        Assert.False(AuditChain.Verify(Key, chain).IsValid);
    }

    [Fact]
    public void RecomputingHashesWithoutKey_IsDetected()
    {
        // Злоумышленник правит запись и пересчитывает хеш всей цепочки, но не знает ключ аудита.
        var chain = Build(6);
        var wrongKey = RandomNumberGenerator.GetBytes(32);
        chain[2].Details = "forged";
        for (var i = 2; i < chain.Count; i++)
        {
            chain[i].PrevHash = chain[i - 1].Hash;
            chain[i].Hash = AuditChain.ComputeHash(wrongKey, chain[i]);
        }
        Assert.False(AuditChain.Verify(Key, chain).IsValid);
    }

    [Fact]
    public void FieldBoundaries_AreUnambiguous()
    {
        var a = new AuditLog { Id = 1, Action = "ab", Details = "c" };
        var b = new AuditLog { Id = 1, Action = "a", Details = "bc" };
        Assert.NotEqual(AuditChain.ComputeHash(Key, a), AuditChain.ComputeHash(Key, b));
    }

    private sealed class MemoryStore : IAuditStore
    {
        public readonly List<AuditLog> Items = new();
        public Task<AuditLog?> GetLastAsync(CancellationToken ct = default) => Task.FromResult(Items.LastOrDefault());
        public Task AddAsync(AuditLog e, CancellationToken ct = default) { Items.Add(e); return Task.CompletedTask; }
        public Task<IReadOnlyList<AuditLog>> ReadAllOrderedAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AuditLog>>(Items.OrderBy(i => i.Id).ToList());
    }

    [Fact]
    public async Task AuditService_BuildsVerifiableChain_AndDetectsTampering()
    {
        var keys = new SecurityKeys(new byte[32], new byte[32], Key, new byte[32]);
        var store = new MemoryStore();
        var svc = new AuditService(store, keys, TimeProvider.System);
        for (var i = 0; i < 5; i++) await svc.WriteAsync("Action", $"n={i}", Guid.NewGuid(), "::1");

        Assert.True((await svc.VerifyChainAsync()).IsValid);
        Assert.Equal(new long[] { 1, 2, 3, 4, 5 }, store.Items.Select(i => i.Id));

        store.Items[2].Action = "Changed";
        Assert.Equal(3, (await svc.VerifyChainAsync()).FirstBrokenId);
    }

    [Fact]
    public async Task AuditService_ConcurrentWrites_StayLinear()
    {
        var store = new MemoryStore();
        var svc = new AuditService(store, new SecurityKeys(new byte[32], new byte[32], Key, new byte[32]), TimeProvider.System);
        await Task.WhenAll(Enumerable.Range(0, 40).Select(i => svc.WriteAsync("A", i.ToString(), null, "ip")));
        Assert.True((await svc.VerifyChainAsync()).IsValid);
        Assert.Equal(40, store.Items.Count);
    }
}

public class SuspicionScorerTests // SEC-24
{
    private readonly SuspicionScorer _s = new();
    private static readonly DateTime T0 = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    private static AttemptEvent Ev(string type, int sec = 0) => new() { Type = type, At = T0.AddSeconds(sec) };

    [Fact]
    public void NoEvents_ZeroScore() => Assert.Equal(0, _s.Score(Array.Empty<AttemptEvent>()));

    [Fact]
    public void Blur5_Paste2_IsFlagged()
    {
        var events = Enumerable.Range(0, 5).Select(i => Ev("blur", i))
            .Concat(Enumerable.Range(0, 2).Select(i => Ev("paste", 10 + i))).ToList();
        var score = _s.Score(events);
        Assert.Equal(5 * 3 + 2 * 10, score);
        Assert.True(_s.IsFlagged(score));
    }

    [Fact]
    public void SingleBlur_IsNotFlagged() => Assert.False(_s.IsFlagged(_s.Score(new[] { Ev("blur") })));

    [Fact]
    public void RegularHeartbeats_AddNothing() =>
        Assert.Equal(0, _s.Score(Enumerable.Range(0, 20).Select(i => Ev("heartbeat", i * 15))));

    [Fact]
    public void MissedHeartbeat_AddsPenalty() =>
        Assert.Equal(3, _s.Score(new[] { Ev("heartbeat", 0), Ev("heartbeat", 15), Ev("heartbeat", 120) }));

    [Fact]
    public void UnknownEventTypes_AreIgnored() => Assert.Equal(0, _s.Score(new[] { Ev("whatever") }));

    [Fact]
    public void DeviceMismatch_CountsAndOrderDoesNotMatter()
    {
        var a = new[] { Ev("device_mismatch", 5), Ev("heartbeat", 0), Ev("heartbeat", 100) };
        var b = a.Reverse().ToArray();
        Assert.Equal(_s.Score(a), _s.Score(b));
        Assert.Equal(15 + 3, _s.Score(a));
    }
}

public class DeviceBindingTests
{
    [Fact]
    public void Matches_SameDevice_NotOther()
    {
        var stored = DeviceBinding.Hash("device-1");
        Assert.True(DeviceBinding.Matches(stored, "device-1"));
        Assert.False(DeviceBinding.Matches(stored, "device-2"));
        Assert.False(DeviceBinding.Matches(stored, null));
        Assert.False(DeviceBinding.Matches(stored, ""));
    }

    [Fact]
    public void StoredValue_IsNotTheDeviceId() => Assert.DoesNotContain("device-1", DeviceBinding.Hash("device-1"));
}

public class RefreshAndJwtTests
{
    [Fact]
    public void RefreshToken_IsRandom_AndOnlyHashIsDerived()
    {
        var svc = new RefreshTokenService(TimeProvider.System);
        var a = svc.Generate(); var b = svc.Generate();
        Assert.NotEqual(a.Plain, b.Plain);
        Assert.True(a.Plain.Length >= 80); // 64 байта в Base64Url
        Assert.Equal(RefreshTokenService.Hash(a.Plain), a.Hash);
        Assert.DoesNotContain(a.Plain, a.Hash);
        Assert.Equal(64, a.Hash.Length);
    }

    [Fact]
    public async Task AccessToken_ValidatesAndExpires()
    {
        var clock = new MutableClock(DateTimeOffset.UtcNow);
        var jwt = new JwtTokenService(Keys.Create(), clock);
        var token = jwt.Create(new User { Id = Guid.NewGuid(), Login = "u", Role = Role.Teacher });
        var handler = new Microsoft.IdentityModel.JsonWebTokens.JsonWebTokenHandler();

        var ok = await handler.ValidateTokenAsync(token.Token, jwt.ValidationParameters);
        Assert.True(ok.IsValid);
        Assert.Equal("Teacher", ok.Claims["role"]);

        clock.Now += TimeSpan.FromMinutes(11);
        Assert.False((await handler.ValidateTokenAsync(token.Token, jwt.ValidationParameters)).IsValid);
    }

    [Fact]
    public async Task TokenSignedWithOtherKey_IsRejected()
    {
        var u = new User { Id = Guid.NewGuid(), Login = "u", Role = Role.Admin };
        var forged = new JwtTokenService(Keys.Create(), TimeProvider.System).Create(u);
        var real = new JwtTokenService(Keys.Create(), TimeProvider.System);
        var res = await new Microsoft.IdentityModel.JsonWebTokens.JsonWebTokenHandler()
            .ValidateTokenAsync(forged.Token, real.ValidationParameters);
        Assert.False(res.IsValid);
    }

    private sealed class MutableClock : TimeProvider
    {
        public DateTimeOffset Now;
        public MutableClock(DateTimeOffset now) => Now = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}

public class KeyProviderTests // NFR-07
{
    private static IConfiguration Cfg(Dictionary<string, string?> d) => new ConfigurationBuilder().AddInMemoryCollection(d).Build();
    private static string K(int n = 32) => Convert.ToBase64String(RandomNumberGenerator.GetBytes(n));

    private static Dictionary<string, string?> Full() => new()
    {
        ["TS_ENCRYPTION_KEY"] = K(), ["TS_SIGNING_KEY"] = K(), ["TS_AUDIT_KEY"] = K(), ["TS_JWT_KEY"] = K()
    };

    [Fact]
    public void Production_WithoutKeys_RefusesToStart()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => KeyProvider.Load(Cfg(new()), false, "unused.json"));
        Assert.Contains("TS_ENCRYPTION_KEY", ex.Message);
    }

    [Fact]
    public void Production_WithKeys_Loads() =>
        Assert.Equal(32, KeyProvider.Load(Cfg(Full()), false, "unused.json").Encryption.Length);

    [Fact]
    public void Development_GeneratesAndReusesDevKeys()
    {
        var path = Path.Combine(Path.GetTempPath(), "devkeys-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var first = KeyProvider.Load(Cfg(new()), true, path);
            Assert.True(File.Exists(path));
            var second = KeyProvider.Load(Cfg(new()), true, path);
            Assert.Equal(first.Encryption, second.Encryption);
            Assert.Equal(first.Jwt, second.Jwt);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void EncryptionKey_MustBe32Bytes()
    {
        var d = Full(); d["TS_ENCRYPTION_KEY"] = K(16);
        Assert.Throws<InvalidOperationException>(() => KeyProvider.Load(Cfg(d), false, "x"));
    }

    [Fact]
    public void NotBase64_IsRejected()
    {
        var d = Full(); d["TS_JWT_KEY"] = "***not base64***";
        Assert.Throws<InvalidOperationException>(() => KeyProvider.Load(Cfg(d), false, "x"));
    }

    [Fact]
    public void ReusedKey_IsRejected()
    {
        var d = Full(); d["TS_SIGNING_KEY"] = d["TS_AUDIT_KEY"];
        Assert.Throws<InvalidOperationException>(() => KeyProvider.Load(Cfg(d), false, "x"));
    }
}

public class SensitiveDataFilterTests // SEC-22 (логи)
{
    [Theory]
    [InlineData("password=hunter2", "hunter2")]
    [InlineData("{\"password\":\"hunter2\",\"login\":\"u\"}", "hunter2")]
    [InlineData("Authorization: Bearer abc.def.ghi", "abc.def.ghi")]
    [InlineData("Cookie: refresh_token=SECRETVALUE; other=1", "SECRETVALUE")]
    [InlineData("token: eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.c2lnbmF0dXJl", "eyJhbGci")]
    [InlineData("TS_JWT_KEY=c2VjcmV0c2VjcmV0", "c2VjcmV0c2VjcmV0")]
    public void Secrets_AreMasked(string input, string secret)
    {
        var o = SensitiveDataFilter.Sanitize(input);
        Assert.DoesNotContain(secret, o);
        Assert.Contains(SensitiveDataFilter.Mask, o);
    }

    [Fact]
    public void OrdinaryText_IsUntouched() =>
        Assert.Equal("Пользователь вошёл в систему", SensitiveDataFilter.Sanitize("Пользователь вошёл в систему"));

    [Fact]
    public void Logger_WritesMaskedOutput()
    {
        var sw = new StringWriter();
        using var provider = new MaskingLoggerProvider(sw);
        provider.CreateLogger("t").LogError(new InvalidOperationException("boom password=hunter2"), "failed password=hunter2");
        var text = sw.ToString();
        Assert.DoesNotContain("hunter2", text);
        Assert.Contains("failed", text);
    }
}

public class UserLockoutTests // SEC-01 (доменная логика)
{
    private static readonly DateTime Now = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void FifthFailure_LocksFor15Minutes()
    {
        var u = new User();
        for (var i = 0; i < 4; i++) { u.RegisterFailure(Now); Assert.False(u.IsLockedOut(Now)); }
        u.RegisterFailure(Now);
        Assert.True(u.IsLockedOut(Now));
        Assert.True(u.IsLockedOut(Now.AddMinutes(14)));
        Assert.False(u.IsLockedOut(Now.AddMinutes(15).AddSeconds(1)));
    }

    [Fact]
    public void Success_ResetsCounters()
    {
        var u = new User();
        u.RegisterFailure(Now); u.RegisterFailure(Now);
        u.RegisterSuccess();
        Assert.Equal(0, u.FailedLoginCount);
        Assert.Null(u.LockoutEnd);
    }
}
