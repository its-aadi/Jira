using System.Security.Claims;
using ClosedXML.Excel;
using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Timesheets;

[Authorize]
public class TeamModel : PageModel
{
    private const string ExcelMime = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private readonly IWorkOpsRepository _repository;
    private readonly TimesheetComplianceService _compliance;

    public TeamModel(IWorkOpsRepository repository, TimesheetComplianceService compliance)
    {
        _repository = repository;
        _compliance = compliance;
    }

    [BindProperty(SupportsGet = true)]
    public DateTime? WeekStart { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? MemberUserId { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? ProjectId { get; set; }

    public TeamWeeklyTimesheetPageData PageData { get; private set; } = new();

    public decimal RequiredDailyHours => _compliance.RequiredDailyHours;

    public bool CanViewAllMembers => User.IsAdmin() || User.CanViewReports();

    public bool CanAddTimesheet => !User.IsAdmin();

    public string PageHeading => CanViewAllMembers ? "Team timesheet" : "My timesheet";

    public string ExportTitlePrefix => CanViewAllMembers ? "Team timesheet" : "My timesheet";

    public async Task<IActionResult> OnGetAsync()
    {
        if (await _repository.ForbidUnlessFeatureAsync(this, AppFeatureCodes.Timesheets) is { } blocked)
        {
            return blocked;
        }

        var userId = GetCurrentUserId();
        if (userId is null)
        {
            return Unauthorized();
        }

        var memberFilter = ResolveMemberUserId(userId.Value);
        var weekStart = GetWeekStartMonday(WeekStart ?? DateTime.UtcNow.Date);
        PageData = await _repository.GetTeamWeeklyTimesheetsAsync(
            userId.Value,
            weekStart,
            memberFilter,
            ProjectId);

        return Page();
    }

    public async Task<IActionResult> OnGetExportAsync([FromQuery] DateTime dateFrom, [FromQuery] DateTime dateTo)
    {
        if (await _repository.ForbidUnlessFeatureAsync(this, AppFeatureCodes.Timesheets) is { } blocked)
        {
            return blocked;
        }

        var userId = GetCurrentUserId();
        if (userId is null)
        {
            return Unauthorized();
        }

        if (dateFrom == default || dateTo == default)
        {
            return BadRequest("A valid date range is required.");
        }

        var normalizedFrom = dateFrom.Date;
        var normalizedTo = dateTo.Date;
        if (normalizedFrom > normalizedTo)
        {
            (normalizedFrom, normalizedTo) = (normalizedTo, normalizedFrom);
        }

        if ((normalizedTo - normalizedFrom).TotalDays > 366)
        {
            return BadRequest("Date range cannot exceed one year.");
        }

        var memberFilter = ResolveMemberUserId(userId.Value);
        var rows = await _repository.GetTimesheetExportRowsAsync(
            userId.Value,
            normalizedFrom,
            normalizedTo,
            memberFilter,
            ProjectId);

        const int colCount = 8;
        using var workbook = new XLWorkbook();
        var worksheet = workbook.Worksheets.Add("Timesheets");

        var titleRange = worksheet.Range(1, 1, 1, colCount);
        titleRange.Merge();
        var titleCell = worksheet.Cell(1, 1);
        titleCell.SetValue($"{ExportTitlePrefix} — {normalizedFrom:yyyy-MM-dd} to {normalizedTo:yyyy-MM-dd}");
        titleCell.Style.Font.SetBold();
        titleCell.Style.Font.SetFontSize(14);
        titleCell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        titleCell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        titleCell.Style.Fill.SetBackgroundColor(XLColor.FromHtml("#F3F4F6"));
        titleCell.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        worksheet.Row(1).Height = 30;

        var headers = new[]
        {
            "Date",
            "Resource",
            "Project",
            "Task",
            "Planned (hrs)",
            "Actual (hrs)",
            "Status",
            "Note"
        };

        for (var column = 0; column < colCount; column++)
        {
            worksheet.Cell(2, column + 1).SetValue(headers[column]);
        }

        var headerRow = worksheet.Range(2, 1, 2, colCount);
        headerRow.Style.Font.SetBold();
        headerRow.Style.Fill.SetBackgroundColor(XLColor.White);
        headerRow.Style.Border.BottomBorder = XLBorderStyleValues.Thick;
        headerRow.Style.Border.SetBottomBorderColor(XLColor.Black);

        var rowIndex = 3;
        foreach (var row in rows)
        {
            var dateCell = worksheet.Cell(rowIndex, 1);
            dateCell.SetValue(row.WorkDate);
            dateCell.Style.DateFormat.Format = "yyyy-mm-dd";

            worksheet.Cell(rowIndex, 2).SetValue(row.ResourceName);
            worksheet.Cell(rowIndex, 3).SetValue(row.ProjectLabel);
            worksheet.Cell(rowIndex, 4).SetValue(row.Task);
            worksheet.Cell(rowIndex, 5).SetValue(row.PlannedHours);
            worksheet.Cell(rowIndex, 6).SetValue(row.ActualHours);
            worksheet.Cell(rowIndex, 7).SetValue(row.Status);
            worksheet.Cell(rowIndex, 8).SetValue(row.Notes);
            rowIndex++;
        }

        var lastDataRow = rowIndex - 1;
        if (lastDataRow >= 2)
        {
            worksheet.Range(2, 1, lastDataRow, colCount).SetAutoFilter();
        }

        worksheet.SheetView.FreezeRows(2);
        worksheet.Columns(1, colCount).AdjustToContents(1, Math.Max(lastDataRow, 2));

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        var filePrefix = CanViewAllMembers ? "team-timesheet" : "my-timesheet";
        var fileName = $"{filePrefix}-{normalizedFrom:yyyyMMdd}-{normalizedTo:yyyyMMdd}.xlsx";
        return File(stream.ToArray(), ExcelMime, fileName);
    }

    public string FormatDuration(decimal hours) => TimesheetDurationFormatter.Format(hours);

    public string FormatWeeklySummary(decimal actualHours, decimal targetHours)
        => $"{FormatDuration(actualHours)} / {FormatDuration(targetHours)}";

    public bool IsWeekend(DateTime date) => _compliance.IsWeekend(date);

    public TimesheetDailyComplianceStatus GetDailyCompliance(TeamWeeklyDayColumn day, decimal hours)
        => _compliance.GetDailyStatus(day.Date, hours, day.IsFuture);

    public decimal GetMemberActualHours(TeamWeeklyMemberRow member)
        => member.WeeklyTotal;

    public decimal GetMemberTargetHours()
        => _compliance.GetWeeklyTargetHours(PageData.WeekStart, PageData.WeekEnd);

    public decimal GetTeamActualHours()
        => PageData.TeamWeeklyTotal;

    public decimal GetTeamTargetHours()
        => GetMemberTargetHours() * PageData.Members.Count;

    public string GetMemberSubmissionStatus(TeamWeeklyMemberRow member)
        => _compliance.ResolveWeeklySubmissionStatus(
            member.DailyHours,
            PageData.WeekStart,
            DateTime.UtcNow.Date);

    public string GetDailyComplianceTitle(TimesheetDailyComplianceStatus status, decimal hours)
        => status switch
        {
            TimesheetDailyComplianceStatus.Weekend => "Weekend — not counted toward required hours",
            TimesheetDailyComplianceStatus.Future => "Upcoming working day",
            TimesheetDailyComplianceStatus.Met => $"Minimum {FormatDuration(RequiredDailyHours)} met",
            TimesheetDailyComplianceStatus.Partial => $"Logged {FormatDuration(hours)} — minimum {FormatDuration(RequiredDailyHours)} not met",
            TimesheetDailyComplianceStatus.Missing => $"No time logged — minimum {FormatDuration(RequiredDailyHours)} required",
            _ => string.Empty
        };

    public string GetDailyComplianceIconClass(TimesheetDailyComplianceStatus status)
        => status switch
        {
            TimesheetDailyComplianceStatus.Met => "team-ts-day-icon is-met",
            TimesheetDailyComplianceStatus.Partial => "team-ts-day-icon is-partial",
            TimesheetDailyComplianceStatus.Missing => "team-ts-day-icon is-missing",
            _ => string.Empty
        };

    public string GetInitials(string fullName)
    {
        var parts = fullName
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Take(2)
            .Select(part => char.ToUpperInvariant(part[0]));

        return string.Concat(parts);
    }

    public string GetStatusBadgeClass(string status)
        => status switch
        {
            TeamTimesheetSubmissionStatuses.Complete => "team-ts-status-approved",
            TeamTimesheetSubmissionStatuses.Partial => "team-ts-status-partial",
            _ => "team-ts-status-missing"
        };

    public string GetSubmissionStatusLabel(string status)
        => status switch
        {
            TeamTimesheetSubmissionStatuses.Complete => "Approved",
            TeamTimesheetSubmissionStatuses.Partial => "Partial",
            TeamTimesheetSubmissionStatuses.Missing => "Missing",
            _ => status
        };

    public bool ShowSubmissionStatus(string status)
        => !string.Equals(status, TeamTimesheetSubmissionStatuses.Missing, StringComparison.OrdinalIgnoreCase);

    public string GetTaskProgressClass(string status, decimal weeklyTotal)
    {
        if (weeklyTotal <= 0)
        {
            return "is-empty";
        }

        if (string.Equals(status, TimesheetStatuses.Done, StringComparison.OrdinalIgnoreCase))
        {
            return "is-complete";
        }

        if (string.Equals(status, TimesheetStatuses.InProgress, StringComparison.OrdinalIgnoreCase)
            || string.Equals(status, TimesheetStatuses.Blocked, StringComparison.OrdinalIgnoreCase))
        {
            return "is-progress";
        }

        return "is-empty";
    }

    public string GetAvatarHueClass(int userId) => $"team-ts-avatar-hue-{Math.Abs(userId) % 6}";

    public string BuildWeekUrl(DateTime weekStart)
    {
        var query = new Dictionary<string, string?>
        {
            ["weekStart"] = weekStart.ToString("yyyy-MM-dd"),
            ["memberUserId"] = CanViewAllMembers ? MemberUserId?.ToString() : null,
            ["projectId"] = ProjectId?.ToString()
        };

        var queryString = string.Join("&", query
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Value))
            .Select(pair => $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value!)}"));

        return string.IsNullOrEmpty(queryString)
            ? "/Timesheets/Team"
            : $"/Timesheets/Team?{queryString}";
    }

    private int? ResolveMemberUserId(int actorUserId)
        => CanViewAllMembers ? MemberUserId : actorUserId;

    private int? GetCurrentUserId()
    {
        var userIdRaw = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return int.TryParse(userIdRaw, out var userId) && userId > 0 ? userId : null;
    }

    private static DateTime GetWeekStartMonday(DateTime date)
    {
        var diff = ((int)date.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
        return date.AddDays(-diff).Date;
    }
}
