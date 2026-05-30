using WorkOps.Models;
using WorkOps.Options;
using Microsoft.Extensions.Options;

namespace WorkOps.Services;

public sealed class TimesheetComplianceService
{
    private readonly decimal _requiredDailyHours;
    private readonly HashSet<DayOfWeek> _weekendDays;

    public TimesheetComplianceService(IOptions<TimesheetReminderOptions> options)
    {
        var settings = options.Value;
        _requiredDailyHours = settings.RequiredDailyHours > 0 ? settings.RequiredDailyHours : 8;
        _weekendDays = ParseWeekendDays(settings.WeekendDays);
    }

    public decimal RequiredDailyHours => _requiredDailyHours;

    public bool IsWeekend(DateTime date) => _weekendDays.Contains(date.DayOfWeek);

    public bool IsWorkingDay(DateTime date) => !IsWeekend(date);

    public TimesheetDailyComplianceStatus GetDailyStatus(DateTime date, decimal hours, bool isFuture)
    {
        if (IsWeekend(date))
        {
            return TimesheetDailyComplianceStatus.Weekend;
        }

        if (isFuture)
        {
            return TimesheetDailyComplianceStatus.Future;
        }

        if (hours >= _requiredDailyHours)
        {
            return TimesheetDailyComplianceStatus.Met;
        }

        if (hours > 0)
        {
            return TimesheetDailyComplianceStatus.Partial;
        }

        return TimesheetDailyComplianceStatus.Missing;
    }

    public int CountWorkingDays(DateTime rangeStart, DateTime rangeEnd)
    {
        var count = 0;
        for (var date = rangeStart.Date; date <= rangeEnd.Date; date = date.AddDays(1))
        {
            if (IsWorkingDay(date))
            {
                count++;
            }
        }

        return count;
    }

    public int CountElapsedWorkingDays(DateTime weekStart, DateTime today)
    {
        var count = 0;
        for (var offset = 0; offset < 7; offset++)
        {
            var date = weekStart.AddDays(offset);
            if (date > today)
            {
                break;
            }

            if (IsWorkingDay(date))
            {
                count++;
            }
        }

        return count;
    }

    public decimal SumWorkingDayHours(IReadOnlyList<decimal> dailyHours, DateTime weekStart)
    {
        decimal total = 0;
        for (var offset = 0; offset < dailyHours.Count && offset < 7; offset++)
        {
            if (IsWorkingDay(weekStart.AddDays(offset)))
            {
                total += dailyHours[offset];
            }
        }

        return total;
    }

    public decimal GetWeeklyTargetHours(DateTime weekStart, DateTime weekEnd)
        => CountWorkingDays(weekStart, weekEnd) * _requiredDailyHours;

    public string ResolveWeeklySubmissionStatus(IReadOnlyList<decimal> dailyHours, DateTime weekStart, DateTime today)
    {
        var workingHours = SumWorkingDayHours(dailyHours, weekStart);
        if (workingHours <= 0)
        {
            return TeamTimesheetSubmissionStatuses.Missing;
        }

        var elapsedWorkingDays = CountElapsedWorkingDays(weekStart, today);
        if (elapsedWorkingDays == 0)
        {
            return TeamTimesheetSubmissionStatuses.Partial;
        }

        var metDays = 0;
        for (var offset = 0; offset < 7; offset++)
        {
            var date = weekStart.AddDays(offset);
            if (date > today)
            {
                break;
            }

            if (!IsWorkingDay(date))
            {
                continue;
            }

            if (dailyHours[offset] >= _requiredDailyHours)
            {
                metDays++;
            }
        }

        return metDays >= elapsedWorkingDays
            ? TeamTimesheetSubmissionStatuses.Complete
            : TeamTimesheetSubmissionStatuses.Partial;
    }

    private static HashSet<DayOfWeek> ParseWeekendDays(IReadOnlyList<string>? weekendDays)
    {
        if (weekendDays is null || weekendDays.Count == 0)
        {
            return [DayOfWeek.Saturday, DayOfWeek.Sunday];
        }

        var set = new HashSet<DayOfWeek>();
        foreach (var name in weekendDays)
        {
            if (Enum.TryParse<DayOfWeek>(name, ignoreCase: true, out var day))
            {
                set.Add(day);
            }
        }

        return set.Count > 0 ? set : [DayOfWeek.Saturday, DayOfWeek.Sunday];
    }
}
