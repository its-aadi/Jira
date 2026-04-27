using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JiraClone.Pages.Account;

[Authorize]
public class ProfileModel : PageModel
{
    public string? Email { get; private set; }
    public string? UserId { get; private set; }

    public void OnGet()
    {
        Email = User.FindFirst(ClaimTypes.Email)?.Value;
        UserId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    }
}
