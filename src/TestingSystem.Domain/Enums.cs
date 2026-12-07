namespace TestingSystem.Domain;

public enum Role { Admin = 1, Teacher = 2, Student = 3 }
public enum QuestionType { Single = 1, Multiple = 2, Text = 3 }
public enum AttemptStatus { InProgress = 1, Finished = 2 }
/// <summary>Ручная проверка: None — не требуется; Pending — ждёт проверки текстовых ответов; Reviewed — преподаватель проверил.</summary>
public enum ReviewState { None = 0, Pending = 1, Reviewed = 2 }
