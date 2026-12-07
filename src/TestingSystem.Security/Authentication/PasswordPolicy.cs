namespace TestingSystem.Security.Authentication;

/// <summary>NFR-01: ≥10 символов, не менее 3 из 4 классов символов.</summary>
public static class PasswordPolicy
{
    public const int MinLength = 10;
    public const int MaxLength = 128; // ограничение от DoS через огромные пароли

    public static IReadOnlyList<string> Validate(string? password, string? login = null)
    {
        var errors = new List<string>();
        if (string.IsNullOrEmpty(password))
        {
            errors.Add("Пароль не задан.");
            return errors;
        }
        if (password.Length < MinLength) errors.Add($"Пароль должен содержать не менее {MinLength} символов.");
        if (password.Length > MaxLength) errors.Add($"Пароль не должен превышать {MaxLength} символов.");

        var classes = 0;
        if (password.Any(char.IsLower)) classes++;
        if (password.Any(char.IsUpper)) classes++;
        if (password.Any(char.IsDigit)) classes++;
        if (password.Any(c => !char.IsLetterOrDigit(c))) classes++;
        if (classes < 3) errors.Add("Пароль должен содержать символы не менее чем трёх видов: строчные, прописные, цифры, спецсимволы.");

        if (!string.IsNullOrWhiteSpace(login) && password.Contains(login, StringComparison.OrdinalIgnoreCase))
            errors.Add("Пароль не должен содержать логин.");
        return errors;
    }
}
