namespace TestingSystem.Api.Infrastructure;

/// <summary>
/// Подгрузка локального файла .env (в .gitignore) как источника конфигурации.
/// Значения из переменных окружения и user-secrets приоритетнее: из .env берутся только отсутствующие ключи,
/// пустые значения (шаблон .env.example) игнорируются. Ключи вида A__B превращаются в A:B.
/// </summary>
public static class DotEnv
{
    public static Dictionary<string, string?> Parse(string text)
    {
        var result = new Dictionary<string, string?>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (line.StartsWith("export ", StringComparison.Ordinal)) line = line[7..].TrimStart();
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim().Replace("__", ":");
            var value = line[(eq + 1)..].Trim();
            if (value.Length >= 2 && (value[0] == '"' && value[^1] == '"' || value[0] == '\'' && value[^1] == '\''))
                value = value[1..^1];
            if (value.Length > 0) result[key] = value;
        }
        return result;
    }

    /// <summary>Ищет .env в каталоге приложения и до трёх уровней выше (корень репозитория).</summary>
    public static string? Find(string startDir)
    {
        var dir = new DirectoryInfo(startDir);
        for (var i = 0; i < 4 && dir != null; i++, dir = dir.Parent)
        {
            var p = Path.Combine(dir.FullName, ".env");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    public static void AddTo(ConfigurationManager cfg, string startDir)
    {
        var path = Find(startDir);
        if (path == null) return;
        var missing = Parse(File.ReadAllText(path)).Where(kv => string.IsNullOrEmpty(cfg[kv.Key])).ToDictionary(kv => kv.Key, kv => kv.Value);
        if (missing.Count > 0) cfg.AddInMemoryCollection(missing);
    }
}
