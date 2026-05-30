namespace WorkOps.Options;

public sealed class TimesheetReminderOptions
{
    public const string SectionName = "Timesheet";

    /// <summary>Local hour (24h) after which today's timesheet reminder may appear. Default 17 = 5 PM.</summary>
    public int ReminderHourLocal { get; set; } = 17;

    /// <summary>How often the client re-checks for reminders (minutes).</summary>
    public int ReminderIntervalMinutes { get; set; } = 60;

    /// <summary>How long "Skip for now" suppresses the same reminder (minutes).</summary>
    public int SnoozeMinutes { get; set; } = 60;

    /// <summary>Minimum actual hours required per working day (e.g. 8).</summary>
    public decimal RequiredDailyHours { get; set; } = 8;

    /// <summary>Days excluded from required-hour calculations (e.g. Saturday, Sunday).</summary>
    public List<string> WeekendDays { get; set; } = ["Saturday", "Sunday"];
}
