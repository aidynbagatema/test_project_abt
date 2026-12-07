using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using TestingSystem.Api.Infrastructure;
using TestingSystem.Api.Services;
using TestingSystem.Security.Authentication;
using TestingSystem.Security.Http;

namespace TestingSystem.Api.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController : ControllerBase
{
    public const string RefreshCookie = "refresh_token";
    private readonly AuthService _auth;
    private readonly ICurrentUser _me;

    public AuthController(AuthService auth, ICurrentUser me) { _auth = auth; _me = me; }

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Login)]
    public async Task<ActionResult<LoginResponse>> Login(LoginRequest req)
    {
        var r = await _auth.LoginAsync(req.Login, req.Password, _me.Ip);
        SetCookie(r.Refresh);
        return new LoginResponse(r.Access.Token, r.Access.ExpiresAt, r.User);
    }

    /// <summary>Refresh-токен в HttpOnly-cookie; CSRF-защита — обязательный заголовок X-Requested-With (SEC-23).</summary>
    [HttpPost("refresh")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Login)]
    public async Task<ActionResult<RefreshResponse>> Refresh()
    {
        if (!CsrfGuard.IsValid(Request)) throw new ApiException(403, "Недопустимый запрос.");
        var r = await _auth.RefreshAsync(Request.Cookies[RefreshCookie], _me.Ip);
        SetCookie(r.Refresh);
        return new RefreshResponse(r.Access.Token, r.Access.ExpiresAt);
    }

    [HttpPost("logout")]
    [Authorize]
    public async Task<IActionResult> Logout()
    {
        if (!CsrfGuard.IsValid(Request)) throw new ApiException(403, "Недопустимый запрос.");
        await _auth.LogoutAsync(_me, Request.Cookies[RefreshCookie]);
        Response.Cookies.Delete(RefreshCookie, new CookieOptions { Path = "/api/auth" });
        return NoContent();
    }

    private void SetCookie(NewRefreshToken t) =>
        Response.Cookies.Append(RefreshCookie, t.Plain, new CookieOptions
        {
            HttpOnly = true,
            Secure = Request.IsHttps,
            SameSite = SameSiteMode.Strict,
            Path = "/api/auth",
            Expires = t.ExpiresAt
        });
}
