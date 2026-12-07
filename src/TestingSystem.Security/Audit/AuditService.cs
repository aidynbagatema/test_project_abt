using TestingSystem.Domain;

namespace TestingSystem.Security.Audit;

/// <summary>Хранилище записей журнала. Реализуется в Infrastructure — Security не зависит от EF.</summary>
public interface IAuditStore
{
    Task<AuditLog?> GetLastAsync(CancellationToken ct = default);
    Task AddAsync(AuditLog entry, CancellationToken ct = default);
    Task<IReadOnlyList<AuditLog>> ReadAllOrderedAsync(CancellationToken ct = default);
}

public interface IAuditService
{
    Task WriteAsync(string action, string details, Guid? actorId, string ip, CancellationToken ct = default);
    Task<ChainReport> VerifyChainAsync(CancellationToken ct = default);
}

public static class AuditActions
{
    public const string LoginSuccess = "LoginSuccess", LoginFailed = "LoginFailed", LoginBlocked = "LoginBlocked",
        Logout = "Logout", RefreshReuse = "RefreshTokenReuse", UserCreated = "UserCreated", UserUpdated = "UserUpdated",
        PasswordReset = "PasswordReset", GroupChanged = "GroupChanged", QuestionChanged = "QuestionChanged",
        TestChanged = "TestChanged", AttemptStarted = "AttemptStarted", AttemptFinished = "AttemptFinished",
        IntegrityViolation = "IntegrityViolation", DeviceMismatch = "DeviceMismatch", AccessDenied = "AccessDenied",
        BackupCreated = "BackupCreated", ResultsExported = "ResultsExported", QuestionCorrupted = "QuestionCorrupted", SubjectChanged = "SubjectChanged", AttemptReviewed = "AttemptReviewed";
}

public sealed class AuditService : IAuditService
{
    private static readonly SemaphoreSlim Gate = new(1, 1); // цепочка линейна — записи сериализуются
    private readonly IAuditStore _store;
    private readonly byte[] _key;
    private readonly TimeProvider _clock;

    public AuditService(IAuditStore store, SecurityKeys keys, TimeProvider clock)
    {
        _store = store; _key = keys.Audit; _clock = clock;
    }

    public async Task WriteAsync(string action, string details, Guid? actorId, string ip, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var last = await _store.GetLastAsync(ct);
            var entry = new AuditLog
            {
                Id = (last?.Id ?? 0) + 1,
                At = _clock.GetUtcNow().UtcDateTime,
                ActorId = actorId,
                Action = action,
                Details = details,
                Ip = ip,
                PrevHash = last?.Hash ?? ""
            };
            entry.Hash = AuditChain.ComputeHash(_key, entry);
            await _store.AddAsync(entry, ct);
        }
        finally { Gate.Release(); }
    }

    public async Task<ChainReport> VerifyChainAsync(CancellationToken ct = default) =>
        AuditChain.Verify(_key, await _store.ReadAllOrderedAsync(ct));
}
