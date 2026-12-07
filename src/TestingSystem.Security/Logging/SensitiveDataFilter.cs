using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace TestingSystem.Security.Logging;

/// <summary>Маскирует пароли, токены и ключи в тексте логов (NFR-10).</summary>
public static partial class SensitiveDataFilter
{
    public const string Mask = "***";

    [GeneratedRegex("""(?i)("?(?:password|passwd|pwd|newPassword|secret|refresh_?token|access_?token|token|api_?key|TS_[A-Z_]*KEY)"?\s*[:=]\s*)("[^"]*"|[^\s,;&}]+)""")]
    private static partial Regex KeyValue();

    [GeneratedRegex("(?i)(bearer\\s+)[A-Za-z0-9._~+/=-]+")]
    private static partial Regex Bearer();

    [GeneratedRegex("eyJ[A-Za-z0-9_-]{5,}\\.[A-Za-z0-9_-]{5,}\\.[A-Za-z0-9_-]*")]
    private static partial Regex Jwt();

    [GeneratedRegex("(?i)(refresh_token=)[^;\\s]+")]
    private static partial Regex Cookie();

    public static string Sanitize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        text = Bearer().Replace(text, "$1" + Mask);
        text = Jwt().Replace(text, Mask);
        text = Cookie().Replace(text, "$1" + Mask);
        text = KeyValue().Replace(text, m => m.Groups[1].Value + (m.Groups[2].Value.StartsWith('"') ? "\"" + Mask + "\"" : Mask));
        return text;
    }
}

/// <summary>Провайдер логов в консоль, пропускающий все сообщения через <see cref="SensitiveDataFilter"/>.</summary>
public sealed class MaskingLoggerProvider : ILoggerProvider
{
    private readonly TextWriter _out;
    private readonly LogLevel _min;
    public MaskingLoggerProvider(TextWriter? output = null, LogLevel min = LogLevel.Information)
    {
        _out = output ?? Console.Out; _min = min;
    }

    public ILogger CreateLogger(string categoryName) => new MaskingLogger(categoryName, _out, _min);
    public void Dispose() { }

    private sealed class MaskingLogger : ILogger
    {
        private readonly string _cat; private readonly TextWriter _out; private readonly LogLevel _min;
        public MaskingLogger(string cat, TextWriter o, LogLevel min) { _cat = cat; _out = o; _min = min; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level >= _min && level != LogLevel.None;

        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> fmt)
        {
            if (!IsEnabled(level)) return;
            var sb = new StringBuilder();
            sb.Append(DateTime.UtcNow.ToString("HH:mm:ss")).Append(' ').Append(level).Append(' ').Append(_cat)
              .Append(": ").Append(SensitiveDataFilter.Sanitize(fmt(state, ex)));
            if (ex != null) sb.AppendLine().Append(SensitiveDataFilter.Sanitize(ex.ToString()));
            lock (_out) _out.WriteLine(sb.ToString());
        }
    }
}
