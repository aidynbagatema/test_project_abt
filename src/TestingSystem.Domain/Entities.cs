namespace TestingSystem.Domain;

public class User
{
    public const int MaxFailedLogins = 5;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Login { get; set; } = "";
    public string FullName { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public Role Role { get; set; }
    public int FailedLoginCount { get; set; }
    public DateTime? LockoutEnd { get; set; }
    public bool IsActive { get; set; } = true;

    public bool IsLockedOut(DateTime now) => LockoutEnd.HasValue && LockoutEnd.Value > now;

    public void RegisterFailure(DateTime now)
    {
        FailedLoginCount++;
        if (FailedLoginCount >= MaxFailedLogins)
        {
            LockoutEnd = now + LockoutDuration;
            FailedLoginCount = 0;
        }
    }

    public void RegisterSuccess()
    {
        FailedLoginCount = 0;
        LockoutEnd = null;
    }
}

public class Group
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public List<GroupMember> Members { get; set; } = new();
}

public class GroupMember
{
    public Guid UserId { get; set; }
    public Guid GroupId { get; set; }
}

public class RefreshToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public Guid FamilyId { get; set; }
    public string TokenHash { get; set; } = "";
    public DateTime ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public Guid? ReplacedById { get; set; }
}

/// <summary>Отозванный access-токен (jti) до истечения его срока.</summary>
public class RevokedAccessToken
{
    public string Jti { get; set; } = "";
    public DateTime ExpiresAt { get; set; }
}

/// <summary>Предмет (дисциплина): общий для всех преподавателей справочник, по которому группируются вопросы и тесты.</summary>
public class Subject
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public Guid CreatedById { get; set; }
}

public class Question
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AuthorId { get; set; }
    /// <summary>Предмет; null — вопросы, созданные до появления предметов.</summary>
    public Guid? SubjectId { get; set; }
    public QuestionType Type { get; set; }
    /// <summary>Открытый текст в модели; в БД хранится зашифрованным (конвертер EF).</summary>
    public string Text { get; set; } = "";
    public string CorrectText { get; set; } = "";
    public string TextEnc { get; set; } = "";
    public string CorrectTextEnc { get; set; } = "";
    /// <summary>Не удалось расшифровать (подмена шифртекста).</summary>
    public bool Corrupted { get; set; }
    public decimal Points { get; set; } = 1;
    public List<AnswerOption> Options { get; set; } = new();
}

public class AnswerOption
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid QuestionId { get; set; }
    public string Text { get; set; } = "";
    public bool IsCorrect { get; set; }
    public string TextEnc { get; set; } = "";
    public string IsCorrectEnc { get; set; } = "";
    public bool Corrupted { get; set; }
}

public class Test
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AuthorId { get; set; }
    public Guid? SubjectId { get; set; }
    public string Title { get; set; } = "";
    public int DurationMinutes { get; set; } = 30;
    public int MaxAttempts { get; set; } = 1;
    public DateTime AvailableFrom { get; set; }
    public DateTime AvailableTo { get; set; }
    public List<TestQuestion> Questions { get; set; } = new();
    public List<TestAssignment> Assignments { get; set; } = new();

    public bool IsAvailable(DateTime now) => now >= AvailableFrom && now <= AvailableTo;
}

public class TestQuestion
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TestId { get; set; }
    public Guid QuestionId { get; set; }
    public Question? Question { get; set; }
    public int Position { get; set; }
}

public class TestAssignment
{
    public Guid TestId { get; set; }
    public Guid GroupId { get; set; }
}

public class Attempt
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TestId { get; set; }
    public Test? Test { get; set; }
    public Guid StudentId { get; set; }
    public int Number { get; set; }
    public int Seed { get; set; }
    public AttemptStatus Status { get; set; } = AttemptStatus.InProgress;
    public DateTime StartedAt { get; set; }
    public DateTime Deadline { get; set; }
    public DateTime? FinishedAt { get; set; }
    public string DeviceHash { get; set; } = "";
    public decimal Score { get; set; }
    public decimal MaxScore { get; set; }
    public int SuspicionScore { get; set; }
    public bool Flagged { get; set; }
    public string ResultSignature { get; set; } = "";
    public ReviewState ReviewState { get; set; } = ReviewState.None;
    public List<AttemptAnswer> Answers { get; set; } = new();
    public List<AttemptEvent> Events { get; set; } = new();
}

public class AttemptAnswer
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AttemptId { get; set; }
    public Guid TestQuestionId { get; set; }
    public string AnswerJson { get; set; } = "";
    /// <summary>Баллы, выставленные преподавателем за текстовый ответ (null — ещё не проверено).</summary>
    public decimal? ManualPoints { get; set; }
}

public class AttemptEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AttemptId { get; set; }
    public string Type { get; set; } = "";
    public DateTime At { get; set; }
    public string Details { get; set; } = "";
}

public class AuditLog
{
    public long Id { get; set; }
    public DateTime At { get; set; }
    public Guid? ActorId { get; set; }
    public string Action { get; set; } = "";
    public string Details { get; set; } = "";
    public string Ip { get; set; } = "";
    public string PrevHash { get; set; } = "";
    public string Hash { get; set; } = "";
}
