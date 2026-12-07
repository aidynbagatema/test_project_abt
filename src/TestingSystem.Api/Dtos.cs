using TestingSystem.Domain;

namespace TestingSystem.Api;

// ---- auth ----
public record LoginRequest(string? Login, string? Password);
public record UserDto(Guid Id, string Login, string FullName, Role Role, bool IsActive);
public record LoginResponse(string AccessToken, DateTime ExpiresAt, UserDto User);
public record RefreshResponse(string AccessToken, DateTime ExpiresAt);

// ---- admin ----
public record CreateUserRequest(string? Login, string? FullName, Role Role, string? Password);
public record UpdateUserRequest(string? FullName, Role? Role, bool? IsActive);
public record ResetPasswordRequest(string? NewPassword);
public record GroupDto(Guid Id, string Name, List<Guid> MemberIds);
public record CreateGroupRequest(string? Name);
public record SetMembersRequest(List<Guid>? UserIds);

// ---- questions / tests ----
public record OptionInput(string? Text, bool IsCorrect);
public record QuestionInput(QuestionType Type, string? Text, string? CorrectText, decimal Points, List<OptionInput>? Options, Guid? SubjectId = null);
public record OptionDto(Guid Id, string Text, bool IsCorrect);
public record QuestionDto(Guid Id, QuestionType Type, string Text, string CorrectText, decimal Points, bool Corrupted, List<OptionDto> Options, Guid? SubjectId = null);
public record SubjectInput(string? Name);
public record SubjectDto(Guid Id, string Name, int QuestionCount, int TestCount, bool CanManage);
public record TestInput(string? Title, int DurationMinutes, int MaxAttempts, DateTime AvailableFrom, DateTime AvailableTo, List<Guid>? QuestionIds, Guid? SubjectId = null);
public record TestDto(Guid Id, string Title, int DurationMinutes, int MaxAttempts, DateTime AvailableFrom, DateTime AvailableTo,
    List<Guid> QuestionIds, List<Guid> GroupIds, bool HasAttempts, Guid? SubjectId = null);
public record AssignRequest(List<Guid>? GroupIds);

// ---- attempts ----
public record StartAttemptRequest(string? DeviceId);
public record AnswerPayload(List<Guid>? OptionIds, string? Text);
public record EventRequest(string? Type, string? Details);
public record MyTestDto(Guid Id, string Title, int DurationMinutes, int MaxAttempts, DateTime AvailableFrom, DateTime AvailableTo,
    int AttemptsUsed, Guid? ActiveAttemptId, bool IsAvailableNow, string? SubjectName = null);
public record AttemptOptionView(Guid Id, string Text);
public record AttemptQuestionView(Guid TestQuestionId, QuestionType Type, string Text, decimal Points,
    List<AttemptOptionView> Options, AnswerPayload? Answer);
public record AttemptView(Guid Id, Guid TestId, string Title, AttemptStatus Status, DateTime Deadline, DateTime ServerTime,
    List<AttemptQuestionView> Questions);

// ---- results ----
public record ResultQuestionView(Guid TestQuestionId, QuestionType Type, string Text, decimal Points, decimal Earned, bool IsCorrect,
    List<Guid> SelectedOptionIds, string? TextAnswer, List<OptionDto> Options, string? CorrectText,
    bool NeedsReview = false, decimal? ManualPoints = null, decimal SuggestedPoints = 0);
public record ResultDto(Guid AttemptId, Guid TestId, string TestTitle, Guid StudentId, string StudentLogin, int Number,
    DateTime? FinishedAt, bool IntegrityOk, decimal? Score, decimal? MaxScore, int SuspicionScore, bool Flagged,
    List<ResultQuestionView>? Questions, string ReviewState = "None", decimal? AutoScore = null, decimal? AutoMax = null);
public record ResultRow(Guid AttemptId, string StudentLogin, string StudentName, int Number, DateTime? FinishedAt,
    bool IntegrityOk, decimal? Score, decimal? MaxScore, int SuspicionScore, bool Flagged, string ReviewState = "None");
public record ReviewGrade(Guid TestQuestionId, decimal Points);
public record ReviewRequest(List<ReviewGrade>? Grades);
public record QuestionStat(Guid TestQuestionId, string Text, int Answered, int Correct, double CorrectRate);
public record TestStats(int Attempts, double AverageScorePercent, List<QuestionStat> Questions);

// ---- события антисписывания (для преподавателя) ----
public record AttemptEventDto(string Type, DateTime At, string Details);
public record AttemptEventsDto(Guid AttemptId, string StudentLogin, int SuspicionScore, bool Flagged, int Heartbeats,
    Dictionary<string, int> Counts, List<AttemptEventDto> Events);
