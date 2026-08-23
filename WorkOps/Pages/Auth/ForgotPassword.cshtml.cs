using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Auth;

[AllowAnonymous]
public class ForgotPasswordModel : PageModel
{
    private readonly IWorkOpsRepository _repository;
    private readonly IEmailSender _emailSender;
    private readonly IWebHostEnvironment _environment;

    public ForgotPasswordModel(
        IWorkOpsRepository repository,
        IEmailSender emailSender,
        IWebHostEnvironment environment)
    {
        _repository = repository;
        _emailSender = emailSender;
        _environment = environment;
    }

    [BindProperty]
    public ForgotPasswordInput Input { get; set; } = new();

    public bool EmailSent { get; private set; }

    public bool EmailAvailable => _emailSender.IsEnabled;

    public IActionResult OnGet()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return RedirectToPage("/Dashboard");
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return RedirectToPage("/Dashboard");
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var email = Input.Email.Trim().ToLowerInvariant();
        var userId = await _repository.GetUserIdByEmailAsync(email);
        if (userId is not null)
        {
            var rawToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            var tokenHash = JwtTokenService.HashRefreshTokenStatic(rawToken);
            var expiresUtc = DateTime.UtcNow.AddHours(1);
            await _repository.CreatePasswordResetTokenAsync(userId.Value, tokenHash, expiresUtc);

            var resetUrl = Url.Page(
                "/Auth/ResetPassword",
                pageHandler: null,
                values: new { token = rawToken },
                protocol: Request.Scheme)!;

            await _emailSender.SendAsync(
                email,
                "Reset your WorkOps password",
                $"""
                <p>You requested a password reset for your WorkOps account.</p>
                <p><a href="{resetUrl}">Reset your password</a></p>
                <p>This link expires in one hour. If you did not request this, you can ignore this email.</p>
                """);

            if (!_emailSender.IsEnabled && _environment.IsDevelopment())
            {
                TempData.SetInfo($"Email is disabled. Development reset link: {resetUrl}");
            }
            else if (_environment.IsDevelopment())
            {
                TempData.SetInfo($"Development reset link: {resetUrl}");
            }
        }

        EmailSent = true;
        return Page();
    }

    public sealed class ForgotPasswordInput
    {
        [Required]
        [EmailAddress]
        [Display(Name = "Work email")]
        public string Email { get; set; } = string.Empty;
    }
}
