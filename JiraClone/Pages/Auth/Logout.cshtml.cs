using JiraClone.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JiraClone.Pages.Auth;

[AllowAnonymous]
public class LogoutModel : PageModel
{
    private readonly IJiraRepository _repository;
    private readonly IJwtTokenService _jwt;

    public LogoutModel(IJiraRepository repository, IJwtTokenService jwt)
    {
        _repository = repository;
        _jwt = jwt;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (Request.Cookies.TryGetValue(AuthCookies.Session, out var s) && Guid.TryParse(s, out var sessionId))
        {
            await _repository.RevokeUserSessionAsync(sessionId);
        }

        _jwt.ClearAuthCookies(HttpContext);
        return Redirect("/login");
    }
}
