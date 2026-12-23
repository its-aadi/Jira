using System.Security.Claims;
using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Timesheets;

[Authorize]
public class IndexModel : PageModel
{
    public const int OtherProjectValue = -1;

    private readonly IWorkOpsRepository _repository;

    public IndexModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    [BindProperty(SupportsGet = true)]
    public DateTime? Date { get; set; }

    [BindProperty]
    public SaveTimesheetInput Input { get; set; } = new();

    public DailyTimesheetView Timesheet { get; private set; } = new() { WorkDate = DateTime.UtcNow.Date };

    public IReadOnlyList<LookupItem> ProjectOptions { get; private set; } = [];

    public IReadOnlyList<string> StatusOptions { get; } = TimesheetStatuses.All;

    public async Task<IActionResult> OnGetAsync()
    {
        if (await _repository.ForbidUnlessFeatureAsync(this, AppFeatureCodes.Timesheets) is { } blocked)
        {
            return blocked;
        }

        if (User.IsAdmin())
        {
            return RedirectToPage("/Timesheets/Team");
        }

        var userId = GetCurrentUserId();
        if (userId is null)
        {
            return Unauthorized();
        }

        var workDate = (Date ?? DateTime.UtcNow).Date;
        if (workDate > DateTime.UtcNow.Date)
        {
            workDate = DateTime.UtcNow.Date;
        }

        await LoadPageAsync(userId.Value, workDate);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (await _repository.ForbidUnlessFeatureAsync(this, AppFeatureCodes.Timesheets) is { } blocked)
        {
            return blocked;
        }

        if (User.IsAdmin())
        {
            return RedirectToPage("/Timesheets/Team");
        }

        var userId = GetCurrentUserId();
        if (userId is null)
        {
            return Unauthorized();
        }

        var workDate = Input.WorkDate.Date;
        if (workDate > DateTime.UtcNow.Date)
        {
            ModelState.AddModelError($"{nameof(Input)}.{nameof(Input.WorkDate)}", "You cannot log time for a future date.");
        }

        Input.Lines ??= [];
        if (Input.Lines.Count == 0)
        {
            Input.Lines.Add(new TimesheetLineInput());
            ModelState.AddModelError($"{nameof(Input)}.{nameof(Input.Lines)}[0].{nameof(TimesheetLineInput.ProjectId)}", "Select a project.");
        }

        var hasAnyNonEmptyRow = Input.Lines.Any(line =>
        {
            var projectName = line.ProjectName?.Trim();
            var isOtherProject = line.ProjectId == OtherProjectValue;
            var hasRegisteredProject = line.ProjectId > 0;
            return !IsEmptyRow(line, isOtherProject, hasRegisteredProject, projectName);
        });

        for (var i = 0; i < Input.Lines.Count; i++)
        {
            var line = Input.Lines[i];
            var projectName = line.ProjectName?.Trim();
            var isOtherProject = line.ProjectId == OtherProjectValue;
            var hasRegisteredProject = line.ProjectId > 0;
            var isEmptyRow = IsEmptyRow(line, isOtherProject, hasRegisteredProject, projectName);

            if (isEmptyRow && hasAnyNonEmptyRow)
            {
                ClearLineModelState(i);
                continue;
            }

            ValidateActiveLine(i, line, isOtherProject, hasRegisteredProject, projectName);
        }

        if (!ModelState.IsValid)
        {
            await LoadPageAsync(userId.Value, workDate, preservePostedLines: true);
            return Page();
        }

        var activeLines = new List<TimesheetLineInput>();
        for (var i = 0; i < Input.Lines.Count; i++)
        {
            var line = Input.Lines[i];
            var projectName = line.ProjectName?.Trim();
            var isOtherProject = line.ProjectId == OtherProjectValue;
            var hasRegisteredProject = line.ProjectId > 0;

            if (IsEmptyRow(line, isOtherProject, hasRegisteredProject, projectName))
            {
                continue;
            }

            if (hasRegisteredProject)
            {
                activeLines.Add(CopyLine(line, projectName: null));
                continue;
            }

            activeLines.Add(CopyLine(line, projectName!));
        }

        try
        {
            await _repository.SaveMyTimesheetAsync(userId.Value, workDate, activeLines);
        }
        catch (InvalidOperationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            TempData.SetError(ex.Message);
            await LoadPageAsync(userId.Value, workDate);
            return Page();
        }

        TempData.SetSuccess(activeLines.Count > 0 ? "Timesheet saved." : "Timesheet cleared for this date.");
        return RedirectToPage(new { date = workDate.ToString("yyyy-MM-dd") });
    }

    private async Task LoadPageAsync(int userId, DateTime workDate, bool preservePostedLines = false)
    {
        Timesheet = await _repository.GetMyTimesheetAsync(userId, workDate);
        ProjectOptions = await _repository.GetAllActiveProjectsForTimesheetAsync();

        Input.WorkDate = workDate;
        if (preservePostedLines)
        {
            Input.Lines ??= [];
            return;
        }

        Input.Lines = Timesheet.Entries.Count > 0
            ? Timesheet.Entries.Select(e => new TimesheetLineInput
            {
                ProjectId = e.IsAdHocProject ? OtherProjectValue : e.ProjectId ?? 0,
                ProjectName = e.IsAdHocProject ? e.ProjectName : null,
                Task = e.Task,
                PlannedHours = e.PlannedHours,
                ActualHours = e.ActualHours,
                Status = e.Status,
                Notes = e.Notes
            }).ToList()
            : [new TimesheetLineInput()];
    }

    private static bool IsEmptyRow(TimesheetLineInput line, bool isOtherProject, bool hasRegisteredProject, string? projectName)
        => !hasRegisteredProject
            && !isOtherProject
            && string.IsNullOrWhiteSpace(projectName)
            && string.IsNullOrWhiteSpace(line.Task)
            && (line.PlannedHours ?? 0) <= 0
            && (line.ActualHours ?? 0) <= 0
            && string.IsNullOrWhiteSpace(line.Status)
            && string.IsNullOrWhiteSpace(line.Notes);

    private void ValidateActiveLine(
        int index,
        TimesheetLineInput line,
        bool isOtherProject,
        bool hasRegisteredProject,
        string? projectName)
    {
        var prefix = $"{nameof(Input)}.{nameof(Input.Lines)}[{index}]";

        if (!hasRegisteredProject && !isOtherProject)
        {
            ModelState.AddModelError($"{prefix}.{nameof(TimesheetLineInput.ProjectId)}", "Select a project.");
        }

        if (isOtherProject && string.IsNullOrWhiteSpace(projectName))
        {
            ModelState.AddModelError($"{prefix}.{nameof(TimesheetLineInput.ProjectName)}", "Enter the project name.");
        }

        if (string.IsNullOrWhiteSpace(line.Task))
        {
            ModelState.AddModelError($"{prefix}.{nameof(TimesheetLineInput.Task)}", "Enter the task.");
        }

        if (line.PlannedHours is null)
        {
            ModelState.AddModelError($"{prefix}.{nameof(TimesheetLineInput.PlannedHours)}", "Enter planned hours.");
        }
        else if (line.PlannedHours < 0 || line.PlannedHours > 24)
        {
            ModelState.AddModelError($"{prefix}.{nameof(TimesheetLineInput.PlannedHours)}", "Planned hours must be between 0 and 24.");
        }

        if (line.ActualHours is null)
        {
            ModelState.AddModelError($"{prefix}.{nameof(TimesheetLineInput.ActualHours)}", "Enter actual hours.");
        }
        else if (line.ActualHours < 0 || line.ActualHours > 24)
        {
            ModelState.AddModelError($"{prefix}.{nameof(TimesheetLineInput.ActualHours)}", "Actual hours must be between 0 and 24.");
        }

        if (string.IsNullOrWhiteSpace(line.Status))
        {
            ModelState.AddModelError($"{prefix}.{nameof(TimesheetLineInput.Status)}", "Select a status.");
        }
        else if (!TimesheetStatuses.All.Contains(line.Status, StringComparer.OrdinalIgnoreCase))
        {
            ModelState.AddModelError($"{prefix}.{nameof(TimesheetLineInput.Status)}", "Select a valid status.");
        }
    }

    private void ClearLineModelState(int index)
    {
        var prefix = $"{nameof(Input)}.{nameof(Input.Lines)}[{index}]";
        foreach (var key in ModelState.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
        {
            ModelState.Remove(key);
        }
    }

    private static TimesheetLineInput CopyLine(TimesheetLineInput line, string? projectName)
        => new()
        {
            ProjectId = projectName is null ? line.ProjectId : 0,
            ProjectName = projectName,
            Task = line.Task?.Trim(),
            PlannedHours = line.PlannedHours,
            ActualHours = line.ActualHours,
            Status = line.Status?.Trim(),
            Notes = line.Notes
        };

    private int? GetCurrentUserId()
    {
        var userIdRaw = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return int.TryParse(userIdRaw, out var userId) && userId > 0 ? userId : null;
    }
}
