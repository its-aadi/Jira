using System.ComponentModel.DataAnnotations;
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

        var userId = await _repository.GetUserIdByEmailAsync(Input.Email);
        var userRole = await _repository.GetUserRoleByEmailAsync(Input.Email);
        if (userId is null || string.IsNullOrWhiteSpace(userRole))
        {
            const string invalidCredentials = "Invalid email or password.";
            ModelState.AddModelError(string.Empty, invalidCredentials);
            TempData.SetError(invalidCredentials);
            return Page();
        }

        var email = Input.Email.Trim().ToLowerInvariant();
        var rawRefresh = _jwtTokenService.CreateRawRefreshToken();
        var hash = JwtTokenService.HashRefreshTokenStatic(rawRefresh);
        var ua = Request.Headers.UserAgent.ToString();
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
        var sessionId = await _repository.CreateUserSessionAsync(userId.Value, hash, ua, ip);
        var permissions = await _repository.GetPermissionsForRoleAsync(userRole);
        _jwtTokenService.SetAuthCookies(HttpContext, userId.Value, email, userRole, permissions, sessionId, rawRefresh, Input.RememberMe);
        TempData.SetSuccess("Logged in successfully.");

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
