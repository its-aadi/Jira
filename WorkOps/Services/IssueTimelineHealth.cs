using WorkOps.Models;
using WorkOps.Options;

namespace WorkOps.Services;

public static class IssueTimelineHealth
{
    public const string Good = "track-good";
    public const string Risk = "track-risk";
    public const string Critical = "track-critical";

    public static double? CalculateDelayPercent(IssueSummary issue, DateTime? asOfUtc = null)
    {
        if (issue.StartDate is not DateTime start || issue.EndDate is not DateTime end || end.Date < start.Date)
        {
            return null;
        }

        var plannedDays = Math.Max(1, (end.Date - start.Date).Days + 1);
        var reference = (asOfUtc ?? DateTime.UtcNow).Date;
        var isDone = string.Equals(issue.Status, IssueStatusExtensions.Done, StringComparison.OrdinalIgnoreCase);

        if (!isDone && reference < start.Date)
        {
            return 0;
        }

        if (isDone)
        {
            var completedOn = issue.UpdatedUtc.Date;
            if (completedOn <= end.Date)
            {
                return 0;
            }

            var overdueDays = (completedOn - end.Date).Days;
            return overdueDays / (double)plannedDays * 100.0;
        }

        var elapsedDays = (reference - start.Date).Days + 1;
        if (elapsedDays <= plannedDays)
        {
            return 0;
        }

        return (elapsedDays - plannedDays) / (double)plannedDays * 100.0;
    }

    public static string ToCssClass(IssueSummary issue, TimelineHealthOptions options, DateTime? asOfUtc = null)
    {
        if (!options.Enabled)
        {
            return string.Empty;
        }

        var delay = CalculateDelayPercent(issue, asOfUtc);
        if (delay is null)
        {
            return Good;
        }

        if (delay <= options.GreenMaxDelayPercent)
        {
            return Good;
        }

        if (delay <= options.AmberMaxDelayPercent)
        {
            return Risk;
        }

        return Critical;
    }

    public static string ToLabel(IssueSummary issue, TimelineHealthOptions options, DateTime? asOfUtc = null)
    {
        if (!options.Enabled)
        {
            return string.Empty;
        }

        if (CalculateDelayPercent(issue, asOfUtc) is null)
        {
            return "No timeline set";
        }

        return ToCssClass(issue, options, asOfUtc) switch
        {
            Good => "On schedule",
            Risk => "At risk",
            Critical => "Critical",
            _ => "On schedule"
        };
    }

    public static string FormatDelayPercent(double? delayPercent) =>
        delayPercent is null ? "—" : $"{delayPercent.Value:0.#}%";
}
