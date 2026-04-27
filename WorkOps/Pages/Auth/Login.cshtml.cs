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
            ModelState.AddModelError(string.Empty, "Invalid email or password.");
            return Page();
        }

        var userId = await _repository.GetUserIdByEmailAsync(Input.Email);
        if (userId is null)
        {
            ModelState.AddModelError(string.Empty, "Invalid email or password.");
            return Page();
        }

        var email = Input.Email.Trim().ToLowerInvariant();
        var rawRefresh = _jwtTokenService.CreateRawRefreshToken();
        var hash = JwtTokenService.HashRefreshTokenStatic(rawRefresh);
        var ua = Request.Headers.UserAgent.ToString();
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
        var sessionId = await _repository.CreateUserSessionAsync(userId.Value, hash, ua, ip);
        _jwtTokenService.SetAuthCookies(HttpContext, userId.Value, email, sessionId, rawRefresh, Input.RememberMe);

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
