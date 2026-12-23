using System.Security.Claims;
using Microsoft.Extensions.Options;
using WorkOps.Models;
using WorkOps.Options;
using WorkOps.Services;

namespace WorkOps.Middleware;

/// <summary>
/// Evaluates timesheet reminder state on each app page request and stores it for the layout script.
/// Reminders are shown as skippable popups (client-side), not blocking redirects.
/// </summary>
public sealed class TimesheetReminderMiddleware
{
    public const string ItemKey = "TimesheetReminder";

    private readonly RequestDelegate _next;

    public TimesheetReminderMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(
        HttpContext context,
        IWorkOpsRepository repository,
        IOptions<TimesheetReminderOptions> options)
    {
        if (ShouldEvaluate(context))
        {
            if (!await repository.HasFeatureAsync(context, AppFeatureCodes.Timesheets))
            {
                await _next(context);
                return;
            }

            var userIdRaw = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (int.TryParse(userIdRaw, out var userId) && userId > 0)
            {
                var reminder = await repository.GetTimesheetReminderAsync(userId, options.Value.ReminderHourLocal);
                context.Items[ItemKey] = reminder;
            }
        }

        await _next(context);
    }

    private static bool ShouldEvaluate(HttpContext context)
    {
        if (context.User.Identity?.IsAuthenticated != true)
        {
            return false;
        }

        if (context.User.IsExemptFromTimesheetReminder())
        {
            return false;
        }

        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
        {
            return false;
        }

        var path = context.Request.Path.Value ?? string.Empty;
        if (IsExemptPath(path))
        {
            return false;
        }

        return true;
    }

    private static bool IsExemptPath(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        if (path.StartsWith("/Timesheets", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/css/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/js/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/lib/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/images/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/fonts/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/favicon", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/WorkOps.", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/_framework", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/_content", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return path.Equals("/login", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/logout", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/Auth/", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/Error", StringComparison.OrdinalIgnoreCase);
    }
}
