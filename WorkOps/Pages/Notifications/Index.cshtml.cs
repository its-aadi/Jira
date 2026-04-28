using System.Security.Claims;
using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Notifications;

public class IndexModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public IndexModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    public IReadOnlyList<UserNotification> Notifications { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        var userId = GetCurrentUserId();
        if (!userId.HasValue)
        {
            return RedirectToPage("/Auth/Login", new { returnUrl = "/Notifications/Index" });
        }

        Notifications = await _repository.GetNotificationsAsync(userId.Value, 100);
        return Page();
    }

    public async Task<IActionResult> OnPostMarkAllReadAsync()
    {
        var userId = GetCurrentUserId();
        if (!userId.HasValue)
        {
            return RedirectToPage("/Auth/Login", new { returnUrl = "/Notifications/Index" });
        }

        await _repository.MarkAllNotificationsReadAsync(userId.Value);
        TempData.SetSuccess("All notifications marked as read.");
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostOpenAsync(int notificationId, string? url)
    {
        var userId = GetCurrentUserId();
        if (!userId.HasValue)
        {
            return RedirectToPage("/Auth/Login", new { returnUrl = "/Notifications/Index" });
        }

        await _repository.MarkNotificationReadAsync(userId.Value, notificationId);

        if (!string.IsNullOrWhiteSpace(url) && Url.IsLocalUrl(url))
        {
            return LocalRedirect(url);
        }

        return RedirectToPage();
    }

    private int? GetCurrentUserId()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return int.TryParse(raw, out var id) && id > 0 ? id : null;
    }
}
