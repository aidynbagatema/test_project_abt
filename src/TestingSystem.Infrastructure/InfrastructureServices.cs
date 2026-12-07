using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TestingSystem.Domain;
using TestingSystem.Security.Audit;
using TestingSystem.Security.Authentication;

namespace TestingSystem.Infrastructure;

public sealed class EfAuditStore : IAuditStore
{
    private readonly IServiceScopeFactory _scopes;
    // Отдельный scope: запись аудита не должна зависеть от состояния основного DbContext запроса.
    public EfAuditStore(IServiceScopeFactory scopes) => _scopes = scopes;

    public async Task<AuditLog?> GetLastAsync(CancellationToken ct = default)
    {
        using var s = _scopes.CreateScope();
        var db = s.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.AuditLogs.AsNoTracking().OrderByDescending(a => a.Id).FirstOrDefaultAsync(ct);
    }

    public async Task AddAsync(AuditLog entry, CancellationToken ct = default)
    {
        using var s = _scopes.CreateScope();
        var db = s.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AuditLogs.Add(entry);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<AuditLog>> ReadAllOrderedAsync(CancellationToken ct = default)
    {
        using var s = _scopes.CreateScope();
        var db = s.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.AuditLogs.AsNoTracking().OrderBy(a => a.Id).ToListAsync(ct);
    }
}

public interface IBackupService
{
    string CreateBackup();
}

/// <summary>Резервная копия SQLite через VACUUM INTO (согласованный снимок). Для PostgreSQL используйте pg_dump.</summary>
public sealed class BackupService : IBackupService
{
    private readonly AppDbContext _db;
    private readonly IConfiguration _cfg;
    private readonly TimeProvider _clock;

    public BackupService(AppDbContext db, IConfiguration cfg, TimeProvider clock)
    {
        _db = db; _cfg = cfg; _clock = clock;
    }

    public const int KeepLast = 10;

    /// <summary>Хранятся только последние <see cref="KeepLast"/> копий (имена содержат время — сортировка по имени = по времени).</summary>
    private static void PruneOld(string dir)
    {
        var old = Directory.GetFiles(dir, "backup-*.db").OrderByDescending(f => f, StringComparer.Ordinal).Skip(KeepLast);
        foreach (var f in old) { try { File.Delete(f); } catch (IOException) { } }
    }

    public string CreateBackup()
    {
        if (!_db.Database.IsSqlite())
            throw new NotSupportedException("Встроенное копирование поддерживается только для SQLite; для PostgreSQL используйте pg_dump.");
        var dir = _cfg["Backup:Directory"] ?? "backups";
        Directory.CreateDirectory(dir);
        var path = Path.GetFullPath(Path.Combine(dir, $"backup-{_clock.GetUtcNow():yyyyMMdd-HHmmss-fff}-{Guid.NewGuid().ToString("N")[..4]}.db"));
        _db.Database.ExecuteSql($"VACUUM INTO {path}");
        PruneOld(dir);
        return path;
    }
}

public static class DbSeeder
{
    /// <summary>
    /// Создаёт схему и первого администратора. Пароль берётся из TS_ADMIN_PASSWORD, иначе генерируется
    /// и один раз выводится в консоль. Демо-пользователи создаются только при <paramref name="seedDemo"/>.
    /// </summary>
    public static async Task InitializeAsync(IServiceProvider sp, bool seedDemo, IConfiguration cfg)
    {
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var log = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Seed");

        await db.Database.EnsureCreatedAsync();
        await UpgradeSchemaAsync(db);
        if (await db.Users.AnyAsync()) return;

        var adminPassword = cfg["TS_ADMIN_PASSWORD"];
        var generated = string.IsNullOrWhiteSpace(adminPassword);
        if (generated) adminPassword = GeneratePassword();
        db.Users.Add(new User { Login = "admin", FullName = "Администратор", Role = Role.Admin, PasswordHash = hasher.Hash(adminPassword!) });
        if (generated)
            Console.WriteLine($"[seed] Создан администратор: логин 'admin', пароль '{adminPassword}'. Смените его; сообщение показывается один раз.");

        if (seedDemo)
        {
            var group = new Group { Name = "Группа-101" };
            var student = new User { Login = "student1", FullName = "Студент Демо", Role = Role.Student, PasswordHash = hasher.Hash("Student#12345") };
            db.Users.Add(new User { Login = "teacher1", FullName = "Преподаватель Демо", Role = Role.Teacher, PasswordHash = hasher.Hash("Teacher#12345") });
            db.Users.Add(student);
            db.Groups.Add(group);
            db.GroupMembers.Add(new GroupMember { GroupId = group.Id, UserId = student.Id });
            log.LogInformation("Созданы демо-пользователи teacher1 и student1 (только Development).");
        }
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// EnsureCreated не меняет уже существующую БД, поэтому таблица предметов и столбцы SubjectId
    /// добавляются здесь (идемпотентно), чтобы обновлённое приложение работало на старой базе.
    /// </summary>
    private static async Task UpgradeSchemaAsync(AppDbContext db)
    {
        var sqlite = db.Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true;
        if (sqlite)
        {
            await AddSqliteColumnAsync(db, "Attempts", "ReviewState", "TEXT NOT NULL DEFAULT 'None'");
            await AddSqliteColumnAsync(db, "AttemptAnswers", "ManualPoints", "TEXT NULL");
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS \"Subjects\" (\"Id\" TEXT NOT NULL CONSTRAINT \"PK_Subjects\" PRIMARY KEY, \"Name\" TEXT NOT NULL, \"CreatedById\" TEXT NOT NULL)");
            await db.Database.ExecuteSqlRawAsync("CREATE UNIQUE INDEX IF NOT EXISTS \"IX_Subjects_Name\" ON \"Subjects\" (\"Name\")");
            foreach (var table in new[] { "Questions", "Tests" })
            {
                var conn = db.Database.GetDbConnection();
                if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
                var has = false;
                await using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = 'SubjectId'";
                    has = Convert.ToInt32(await cmd.ExecuteScalarAsync()) > 0;
                }
                if (!has) await db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"{table}\" ADD COLUMN \"SubjectId\" TEXT NULL REFERENCES \"Subjects\"(\"Id\")");
            }
        }
        else
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Attempts\" ADD COLUMN IF NOT EXISTS \"ReviewState\" varchar(16) NOT NULL DEFAULT 'None'");
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"AttemptAnswers\" ADD COLUMN IF NOT EXISTS \"ManualPoints\" numeric NULL");
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS \"Subjects\" (\"Id\" uuid NOT NULL PRIMARY KEY, \"Name\" varchar(120) NOT NULL, \"CreatedById\" uuid NOT NULL)");
            await db.Database.ExecuteSqlRawAsync("CREATE UNIQUE INDEX IF NOT EXISTS \"IX_Subjects_Name\" ON \"Subjects\" (\"Name\")");
            foreach (var table in new[] { "Questions", "Tests" })
                await db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"{table}\" ADD COLUMN IF NOT EXISTS \"SubjectId\" uuid NULL REFERENCES \"Subjects\"(\"Id\")");
        }
    }

    private static async Task AddSqliteColumnAsync(AppDbContext db, string table, string column, string definition)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
        bool has;
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = '{column}'";
            has = Convert.ToInt32(await cmd.ExecuteScalarAsync()) > 0;
        }
        if (!has) await db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"{table}\" ADD COLUMN \"{column}\" {definition}");
    }

    private static string GeneratePassword()
    {
        const string up = "ABCDEFGHJKLMNPQRSTUVWXYZ", lo = "abcdefghijkmnpqrstuvwxyz", dg = "23456789", sp = "#$%&*?!";
        static int rnd(int n) => System.Security.Cryptography.RandomNumberGenerator.GetInt32(n);
        var chars = new List<char> { up[rnd(up.Length)], lo[rnd(lo.Length)], dg[rnd(dg.Length)], sp[rnd(sp.Length)] };
        var all = up + lo + dg + sp;
        while (chars.Count < 16) chars.Add(all[rnd(all.Length)]);
        return new string(chars.OrderBy(_ => rnd(int.MaxValue)).ToArray());
    }
}

/// <summary>Хостинги (Render, Heroku) выдают строку вида postgresql://user:pass@host:port/db; Npgsql ждёт «Host=...;».</summary>
public static class PostgresConnection
{
    public static string Normalize(string cs)
    {
        if (!cs.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) &&
            !cs.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase)) return cs;
        var uri = new Uri(cs);
        var user = uri.UserInfo.Split(':', 2);
        var b = new Npgsql.NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.IsDefaultPort || uri.Port < 0 ? 5432 : uri.Port,
            Database = uri.AbsolutePath.TrimStart('/'),
            Username = Uri.UnescapeDataString(user[0]),
            Password = user.Length > 1 ? Uri.UnescapeDataString(user[1]) : null,
            SslMode = Npgsql.SslMode.Prefer
        };
        return b.ConnectionString;
    }
}

public static class InfrastructureRegistration
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services)
    {
        // Параметры БД читаются лениво, чтобы конфигурацию можно было переопределить после сборки билдера (тесты).
        services.AddDbContext<AppDbContext>((sp, o) =>
        {
            var cfg = sp.GetRequiredService<IConfiguration>();
            var provider = cfg["Database:Provider"] ?? "Sqlite";
            var cs = cfg.GetConnectionString("Default") ?? "Data Source=testing.db";
            if (provider.Equals("Postgres", StringComparison.OrdinalIgnoreCase)) o.UseNpgsql(PostgresConnection.Normalize(cs));
            else o.UseSqlite(cs);
        });
        services.AddSingleton<IAuditStore, EfAuditStore>();
        services.AddScoped<IBackupService, BackupService>();
        return services;
    }
}
