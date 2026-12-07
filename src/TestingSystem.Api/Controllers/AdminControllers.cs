using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TestingSystem.Api.Infrastructure;
using TestingSystem.Api.Services;
using TestingSystem.Domain;
using TestingSystem.Infrastructure;
using TestingSystem.Security.Audit;
using TestingSystem.Security.Authentication;

namespace TestingSystem.Api.Controllers;

[ApiController]
[Route("api/users")]
[Authorize(Roles = "Admin")]
public class UsersController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IPasswordHasher _hasher;
    private readonly IAuditService _audit;
    private readonly ICurrentUser _me;
    private readonly AuthService _auth;

    public UsersController(AppDbContext db, IPasswordHasher hasher, IAuditService audit, ICurrentUser me, AuthService auth)
    {
        _db = db; _hasher = hasher; _audit = audit; _me = me; _auth = auth;
    }

    [HttpGet]
    public async Task<List<UserDto>> List() =>
        (await _db.Users.AsNoTracking().OrderBy(u => u.Login).ToListAsync()).Select(AuthService.ToDto).ToList();

    [HttpPost]
    public async Task<ActionResult<UserDto>> Create(CreateUserRequest req)
    {
        var login = (req.Login ?? "").Trim().ToLowerInvariant();
        if (login.Length is < 3 or > 64 || !login.All(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-'))
            throw new ApiException(400, "Логин: 3–64 символа, буквы, цифры, '.', '_', '-'.");
        if (string.IsNullOrWhiteSpace(req.FullName) || req.FullName.Length > 128) throw new ApiException(400, "Укажите ФИО (до 128 символов).");
        if (!Enum.IsDefined(req.Role)) throw new ApiException(400, "Неизвестная роль.");
        var errors = PasswordPolicy.Validate(req.Password, login);
        if (errors.Count > 0) throw new ApiException(400, string.Join(" ", errors));
        if (await _db.Users.AnyAsync(u => u.Login == login)) throw new ApiException(409, "Логин уже занят.");

        var user = new User { Login = login, FullName = req.FullName.Trim(), Role = req.Role, PasswordHash = _hasher.Hash(req.Password!) };
        _db.Users.Add(user);
        await _db.SaveChangesAsync();
        await _audit.WriteAsync(AuditActions.UserCreated, $"user={user.Id:N}; login={login}; role={user.Role}", _me.Id, _me.Ip);
        return Created($"/api/users/{user.Id}", AuthService.ToDto(user));
    }

    [HttpPut("{id:guid}")]
    public async Task<UserDto> Update(Guid id, UpdateUserRequest req)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == id) ?? throw new ApiException(404, "Пользователь не найден.");
        if (id == _me.Id && (req.IsActive == false || (req.Role.HasValue && req.Role != user.Role)))
            throw new ApiException(409, "Нельзя заблокировать себя или изменить собственную роль.");
        if (req.FullName != null)
        {
            if (string.IsNullOrWhiteSpace(req.FullName) || req.FullName.Length > 128) throw new ApiException(400, "Некорректное ФИО.");
            user.FullName = req.FullName.Trim();
        }
        if (req.Role.HasValue)
        {
            if (!Enum.IsDefined(req.Role.Value)) throw new ApiException(400, "Неизвестная роль.");
            user.Role = req.Role.Value;
        }
        if (req.IsActive.HasValue)
        {
            user.IsActive = req.IsActive.Value;
            if (!user.IsActive) await _auth.RevokeAllForUserAsync(user.Id);
        }
        await _db.SaveChangesAsync();
        await _audit.WriteAsync(AuditActions.UserUpdated,
            $"user={user.Id:N}; role={user.Role}; active={user.IsActive}", _me.Id, _me.Ip);
        return AuthService.ToDto(user);
    }

    [HttpPost("{id:guid}/reset-password")]
    public async Task<IActionResult> ResetPassword(Guid id, ResetPasswordRequest req)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == id) ?? throw new ApiException(404, "Пользователь не найден.");
        var errors = PasswordPolicy.Validate(req.NewPassword, user.Login);
        if (errors.Count > 0) throw new ApiException(400, string.Join(" ", errors));
        user.PasswordHash = _hasher.Hash(req.NewPassword!);
        user.RegisterSuccess(); // снимает блокировку
        await _auth.RevokeAllForUserAsync(user.Id); // старые сессии недействительны
        await _db.SaveChangesAsync();
        await _audit.WriteAsync(AuditActions.PasswordReset, $"user={user.Id:N}", _me.Id, _me.Ip);
        return NoContent();
    }
}

[ApiController]
[Route("api/groups")]
public class GroupsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IAuditService _audit;
    private readonly ICurrentUser _me;
    public GroupsController(AppDbContext db, IAuditService audit, ICurrentUser me) { _db = db; _audit = audit; _me = me; }

    [HttpGet]
    [Authorize(Roles = "Admin,Teacher")]
    public async Task<List<GroupDto>> List() =>
        (await _db.Groups.AsNoTracking().Include(g => g.Members).OrderBy(g => g.Name).ToListAsync())
        .Select(g => new GroupDto(g.Id, g.Name, g.Members.Select(m => m.UserId).ToList())).ToList();

    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<ActionResult<GroupDto>> Create(CreateGroupRequest req)
    {
        var name = (req.Name ?? "").Trim();
        if (name.Length is 0 or > 64) throw new ApiException(400, "Название группы: 1–64 символа.");
        if (await _db.Groups.AnyAsync(g => g.Name == name)) throw new ApiException(409, "Группа с таким названием уже есть.");
        var g = new Group { Name = name };
        _db.Groups.Add(g);
        await _db.SaveChangesAsync();
        await _audit.WriteAsync(AuditActions.GroupChanged, $"group={g.Id:N}; created", _me.Id, _me.Ip);
        return Created($"/api/groups/{g.Id}", new GroupDto(g.Id, g.Name, new()));
    }

    [HttpPut("{id:guid}/members")]
    [Authorize(Roles = "Admin")]
    public async Task<GroupDto> SetMembers(Guid id, SetMembersRequest req)
    {
        var g = await _db.Groups.Include(x => x.Members).FirstOrDefaultAsync(x => x.Id == id)
            ?? throw new ApiException(404, "Группа не найдена.");
        var ids = (req.UserIds ?? new()).Distinct().ToList();
        var students = await _db.Users.Where(u => ids.Contains(u.Id) && u.Role == Role.Student).Select(u => u.Id).ToListAsync();
        if (students.Count != ids.Count) throw new ApiException(400, "В группу можно включать только существующих студентов.");
        g.Members.Clear();
        foreach (var uid in ids) g.Members.Add(new GroupMember { GroupId = id, UserId = uid });
        await _db.SaveChangesAsync();
        await _audit.WriteAsync(AuditActions.GroupChanged, $"group={id:N}; members={ids.Count}", _me.Id, _me.Ip);
        return new GroupDto(g.Id, g.Name, ids);
    }
}

[ApiController]
[Authorize(Roles = "Admin")]
public class AuditController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IAuditService _audit;
    private readonly IBackupService _backup;
    private readonly ICurrentUser _me;

    public AuditController(AppDbContext db, IAuditService audit, IBackupService backup, ICurrentUser me)
    {
        _db = db; _audit = audit; _backup = backup; _me = me;
    }

    [HttpGet("api/audit")]
    public async Task<object> List([FromQuery] int skip = 0, [FromQuery] int take = 50)
    {
        take = Math.Clamp(take, 1, 200);
        skip = Math.Max(0, skip);
        var items = await _db.AuditLogs.AsNoTracking().OrderByDescending(a => a.Id).Skip(skip).Take(take)
            .Select(a => new { a.Id, a.At, a.ActorId, a.Action, a.Details, a.Ip, a.Hash }).ToListAsync();
        return new { total = await _db.AuditLogs.CountAsync(), items };
    }

    [HttpGet("api/audit/verify")]
    public async Task<ChainReport> Verify() => await _audit.VerifyChainAsync();

    [HttpPost("api/admin/backup")]
    public async Task<object> Backup()
    {
        var path = _backup.CreateBackup();
        await _audit.WriteAsync(AuditActions.BackupCreated, Path.GetFileName(path), _me.Id, _me.Ip);
        return new { file = Path.GetFileName(path) };
    }
}
