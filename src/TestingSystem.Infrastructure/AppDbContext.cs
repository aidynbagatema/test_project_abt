using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using TestingSystem.Domain;
using TestingSystem.Security.Cryptography;

namespace TestingSystem.Infrastructure;

public class AppDbContext : DbContext
{
    private readonly IEncryptor _encryptor;

    public AppDbContext(DbContextOptions<AppDbContext> options, IEncryptor encryptor) : base(options)
    {
        _encryptor = encryptor;
        // Расшифровка при материализации сущности из БД.
        ChangeTracker.Tracked += OnTracked;
    }

    public DbSet<User> Users => Set<User>();
    public DbSet<Group> Groups => Set<Group>();
    public DbSet<GroupMember> GroupMembers => Set<GroupMember>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<RevokedAccessToken> RevokedAccessTokens => Set<RevokedAccessToken>();
    public DbSet<Subject> Subjects => Set<Subject>();
    public DbSet<Question> Questions => Set<Question>();
    public DbSet<AnswerOption> AnswerOptions => Set<AnswerOption>();
    public DbSet<Test> Tests => Set<Test>();
    public DbSet<TestQuestion> TestQuestions => Set<TestQuestion>();
    public DbSet<TestAssignment> TestAssignments => Set<TestAssignment>();
    public DbSet<Attempt> Attempts => Set<Attempt>();
    public DbSet<AttemptAnswer> AttemptAnswers => Set<AttemptAnswer>();
    public DbSet<AttemptEvent> AttemptEvents => Set<AttemptEvent>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        // SQLite отдаёт DateTime с Kind=Unspecified — всегда трактуем как UTC.
        b.Properties<DateTime>().HaveConversion<UtcConverter>();
        b.Properties<DateTime?>().HaveConversion<NullableUtcConverter>();
    }

    protected override void OnModelCreating(ModelBuilder m)
    {
        // Guid-ключи генерируются приложением; без этого EF считает новые дочерние сущности с заданным Id изменёнными (UPDATE вместо INSERT).
        foreach (var et in m.Model.GetEntityTypes())
            foreach (var p in et.GetProperties().Where(p => p.IsPrimaryKey() && p.ClrType == typeof(Guid)))
                p.ValueGenerated = Microsoft.EntityFrameworkCore.Metadata.ValueGenerated.Never;

        m.Entity<User>(e =>
        {
            e.HasIndex(x => x.Login).IsUnique();
            e.Property(x => x.Login).HasMaxLength(64);
            e.Property(x => x.Role).HasConversion<string>().HasMaxLength(16);
        });
        m.Entity<Group>(e => e.HasIndex(x => x.Name).IsUnique());
        m.Entity<GroupMember>(e =>
        {
            e.HasKey(x => new { x.UserId, x.GroupId });
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Group>().WithMany(g => g.Members).HasForeignKey(x => x.GroupId).OnDelete(DeleteBehavior.Cascade);
        });
        m.Entity<RefreshToken>(e =>
        {
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.FamilyId);
        });
        m.Entity<RevokedAccessToken>(e => e.HasKey(x => x.Jti));

        m.Entity<Subject>(e =>
        {
            e.HasIndex(x => x.Name).IsUnique();
            e.Property(x => x.Name).HasMaxLength(120);
        });
        m.Entity<Question>(e =>
        {
            e.HasOne<Subject>().WithMany().HasForeignKey(x => x.SubjectId).OnDelete(DeleteBehavior.Restrict);
            e.Ignore(x => x.Text); e.Ignore(x => x.CorrectText); e.Ignore(x => x.Corrupted);
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(16);
            e.HasMany(x => x.Options).WithOne().HasForeignKey(o => o.QuestionId).OnDelete(DeleteBehavior.Cascade);
        });
        m.Entity<AnswerOption>(e =>
        {
            e.Ignore(x => x.Text); e.Ignore(x => x.IsCorrect); e.Ignore(x => x.Corrupted);
        });

        m.Entity<Test>(e =>
        {
            e.HasOne<Subject>().WithMany().HasForeignKey(x => x.SubjectId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Questions).WithOne().HasForeignKey(q => q.TestId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Assignments).WithOne().HasForeignKey(a => a.TestId).OnDelete(DeleteBehavior.Cascade);
        });
        m.Entity<TestQuestion>(e =>
            e.HasOne(x => x.Question).WithMany().HasForeignKey(x => x.QuestionId).OnDelete(DeleteBehavior.Restrict));
        m.Entity<TestAssignment>(e => e.HasKey(x => new { x.TestId, x.GroupId }));

        m.Entity<Attempt>(e =>
        {
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.ReviewState).HasConversion<string>().HasMaxLength(16).HasDefaultValue(ReviewState.None);
            e.HasOne(x => x.Test).WithMany().HasForeignKey(x => x.TestId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Answers).WithOne().HasForeignKey(a => a.AttemptId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Events).WithOne().HasForeignKey(a => a.AttemptId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.TestId, x.StudentId });
        });
        m.Entity<AttemptAnswer>(e => e.HasIndex(x => new { x.AttemptId, x.TestQuestionId }).IsUnique());

        m.Entity<AuditLog>(e =>
        {
            e.Property(x => x.Id).ValueGeneratedNever(); // Id входит в хеш и назначается AuditService
        });
    }

    // ---------- Прозрачное шифрование полей (AES-256-GCM, AAD = тип|id|поле) ----------

    private static string Aad(string type, Guid id, string field) => $"{type}|{id:D}|{field}";

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EncryptPending();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken ct = default)
    {
        EncryptPending();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, ct);
    }

    private void EncryptPending()
    {
        foreach (var entry in ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified))
        {
            switch (entry.Entity)
            {
                case Question q:
                    q.TextEnc = _encryptor.Encrypt(q.Text, Aad("Question", q.Id, "Text"));
                    q.CorrectTextEnc = _encryptor.Encrypt(q.CorrectText, Aad("Question", q.Id, "CorrectText"));
                    break;
                case AnswerOption o:
                    o.TextEnc = _encryptor.Encrypt(o.Text, Aad("AnswerOption", o.Id, "Text"));
                    o.IsCorrectEnc = _encryptor.Encrypt(o.IsCorrect ? "1" : "0", Aad("AnswerOption", o.Id, "IsCorrect"));
                    break;
            }
        }
    }

    private void OnTracked(object? sender, EntityTrackedEventArgs e)
    {
        if (!e.FromQuery) return;
        switch (e.Entry.Entity)
        {
            case Question q:
                try
                {
                    q.Text = _encryptor.Decrypt(q.TextEnc, Aad("Question", q.Id, "Text"));
                    q.CorrectText = _encryptor.Decrypt(q.CorrectTextEnc, Aad("Question", q.Id, "CorrectText"));
                }
                catch (CryptographicException) { q.Corrupted = true; q.Text = ""; q.CorrectText = ""; }
                break;
            case AnswerOption o:
                try
                {
                    o.Text = _encryptor.Decrypt(o.TextEnc, Aad("AnswerOption", o.Id, "Text"));
                    o.IsCorrect = _encryptor.Decrypt(o.IsCorrectEnc, Aad("AnswerOption", o.Id, "IsCorrect")) == "1";
                }
                catch (CryptographicException) { o.Corrupted = true; o.Text = ""; o.IsCorrect = false; }
                break;
        }
    }

    private sealed class UtcConverter : ValueConverter<DateTime, DateTime>
    {
        public UtcConverter() : base(v => v.ToUniversalTime(), v => DateTime.SpecifyKind(v, DateTimeKind.Utc)) { }
    }

    private sealed class NullableUtcConverter : ValueConverter<DateTime?, DateTime?>
    {
        public NullableUtcConverter() : base(
            v => v.HasValue ? v.Value.ToUniversalTime() : v,
            v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v) { }
    }
}
