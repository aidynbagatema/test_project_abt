using System.Security.Cryptography;
using System.Text;
using TestingSystem.Domain;

namespace TestingSystem.Security.AntiCheat;

public static class AttemptEventTypes
{
    public const string Blur = "blur", VisibilityHidden = "visibility_hidden", Copy = "copy", Paste = "paste",
        FullscreenExit = "fullscreen_exit", DevtoolsHint = "devtools_hint", Heartbeat = "heartbeat",
        DeviceMismatch = "device_mismatch";

    public static readonly IReadOnlySet<string> ClientAllowed = new HashSet<string>
        { Blur, VisibilityHidden, Copy, Paste, FullscreenExit, DevtoolsHint, Heartbeat };
}

public interface ISuspicionScorer
{
    int Score(IEnumerable<AttemptEvent> events);
    bool IsFlagged(int score);
}

/// <summary>Баллы подозрительности по весам событий + штраф за пропуск heartbeat.</summary>
public sealed class SuspicionScorer : ISuspicionScorer
{
    public const int Threshold = 30;
    public static readonly TimeSpan HeartbeatGap = TimeSpan.FromSeconds(45); // клиент шлёт каждые ~15 с

    private static readonly Dictionary<string, int> Weights = new()
    {
        [AttemptEventTypes.Blur] = 3,
        [AttemptEventTypes.VisibilityHidden] = 5,
        [AttemptEventTypes.Copy] = 7,
        [AttemptEventTypes.Paste] = 10,
        [AttemptEventTypes.FullscreenExit] = 8,
        [AttemptEventTypes.DevtoolsHint] = 10,
        [AttemptEventTypes.DeviceMismatch] = 15,
    };
    private const int MissedHeartbeatWeight = 3;

    public int Score(IEnumerable<AttemptEvent> events)
    {
        var list = events.OrderBy(e => e.At).ToList();
        var score = list.Sum(e => Weights.GetValueOrDefault(e.Type));
        var beats = list.Where(e => e.Type == AttemptEventTypes.Heartbeat).Select(e => e.At).ToList();
        for (var i = 1; i < beats.Count; i++)
            if (beats[i] - beats[i - 1] > HeartbeatGap) score += MissedHeartbeatWeight;
        return score;
    }

    public bool IsFlagged(int score) => score >= Threshold;
}

/// <summary>Привязка попытки к устройству: сервер хранит только хеш случайного deviceId.</summary>
public static class DeviceBinding
{
    public static string Hash(string deviceId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(deviceId))).ToLowerInvariant();

    public static bool Matches(string storedHash, string? deviceId)
    {
        if (string.IsNullOrEmpty(deviceId) || string.IsNullOrEmpty(storedHash)) return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(storedHash), Encoding.ASCII.GetBytes(Hash(deviceId)));
    }
}
