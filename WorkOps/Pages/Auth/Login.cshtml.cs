using System.ComponentModel.DataAnnotations;
using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Auth;

[AllowAnonymous]
public class LoginModel : PageModel
{
    private readonly IWorkOpsRepository _repository;
    private readonly IJwtTokenService _jwtTokenService;

    public LoginModel(IWorkOpsRepository repository, IJwtTokenService jwtTokenService)
    {
        _repository = repository;
        _jwtTokenService = jwtTokenService;
    }

    [BindProperty]
    public LoginInput Input { get; set; } = new();

    [BindProperty(SupportsGet = true)]
    public bool Registered { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    [BindProperty(SupportsGet = true)]
    public bool Expired { get; set; }

    public IActionResult OnGet()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return RedirectToLocalOrDashboard();
        }

        if (Expired)
        {
            TempData.SetError("You were signed out after a period of inactivity. Log in to continue.");
        }

        if (Registered)
        {
            TempData.SetSuccess("Account created successfully. You can log in now.");
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
        {
            return Page();
        }

        var isValid = await _repository.ValidateUserCredentialsAsync(Input.Email, Input.Password);
        if (!isValid)
        {
            const string invalidCredentials = "Invalid email or password.";
            ModelState.AddModelError(string.Empty, invalidCredentials);
            TempData.SetError(invalidCredentials);
            return Page();
        }

        var login = await _repository.GetUserLoginContextByEmailAsync(Input.Email);
        if (login is null)
        {
            const string invalidCredentials = "Invalid email or password.";
            ModelState.AddModelError(string.Empty, invalidCredentials);
            TempData.SetError(invalidCredentials);
            return Page();
        }

        var isBusinessAdmin = string.Equals(login.Role, UserRoles.BusinessAdmin, StringComparison.OrdinalIgnoreCase);
        if (!isBusinessAdmin)
        {
            if (login.OrgId is null)
            {
                const string msg = "Your account is not linked to an organization. Contact support.";
                ModelState.AddModelError(string.Empty, msg);
                TempData.SetError(msg);
                return Page();
            }

            if (!string.Equals(login.OrgStatus, OrganizationStatuses.Active, StringComparison.OrdinalIgnoreCase))
            {
                var msg = string.Equals(login.OrgStatus, OrganizationStatuses.Suspended, StringComparison.OrdinalIgnoreCase)
                    ? "This organization is suspended. Contact your Business Admin."
                    : "This organization is not active yet. Wait for approval or contact support.";
                ModelState.AddModelError(string.Empty, msg);
                TempData.SetError(msg);
                return Page();
            }
        }

        var email = Input.Email.Trim().ToLowerInvariant();
        var rawRefresh = _jwtTokenService.CreateRawRefreshToken();
        var hash = JwtTokenService.HashRefreshTokenStatic(rawRefresh);
        var ua = Request.Headers.UserAgent.ToString();
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
        var sessionId = await _repository.CreateUserSessionAsync(login.UserId, hash, ua, ip);
        var permissions = await _repository.GetPermissionsForRoleAsync(login.Role);
        _jwtTokenService.SetAuthCookies(
            HttpContext,
            login.UserId,
            email,
            login.Role,
            permissions,
            sessionId,
            rawRefresh,
            Input.RememberMe,
            login.OrgId,
            login.OrgStatus,
            login.OrgName);
        TempData.SetSuccess("Logged in successfully.");

        if (isBusinessAdmin)
        {
            return RedirectToPage("/Dashboard");
        }

        return RedirectToLocalOrDashboard();
    }

    private IActionResult RedirectToLocalOrDashboard()
    {
        if (!string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl))
        {
            return LocalRedirect(ReturnUrl);
        }

        return RedirectToPage("/Dashboard");
    }

    public class LoginInput
    {
        [Required]
        [EmailAddress]
        [Display(Name = "Work email")]
        public string Email { get; set; } = string.Empty;

        [Required]
        [DataType(DataType.Password)]
        [Display(Name = "Password")]
        public string Password { get; set; } = string.Empty;

        [Display(Name = "Remember me")]
        public bool RememberMe { get; set; }
    }
}
