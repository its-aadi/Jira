using WorkOps.Models;
using WorkOps.Options;
using WorkOps.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace WorkOps.Pages.Projects;

public class SprintBoardModel : PageModel
{
    private readonly IWorkOpsRepository _repository;
    private readonly TimelineHealthOptions _timelineHealth;

    public SprintBoardModel(IWorkOpsRepository repository, IOptions<TimelineHealthOptions> timelineHealth)
    {
        _repository = repository;
        _timelineHealth = timelineHealth.Value;
    }

    public ProjectForEdit? Project { get; private set; }

    public SprintSummary? ActiveSprint { get; private set; }

    public ProjectWorkflowConfig Workflow { get; private set; } = ProjectWorkflowConfig.CreateDefault();

    public IReadOnlyList<BoardColumn> Columns { get; private set; } = [];

    public string BackNavigationUrl { get; private set; } = "/";

    public TimelineHealthOptions TimelineHealth => _timelineHealth;

    public string GetHealthCssClass(IssueSummary issue) => IssueTimelineHealth.ToCssClass(issue, _timelineHealth);

    public string GetHealthLabel(IssueSummary issue) => IssueTimelineHealth.ToLabel(issue, _timelineHealth);

    public async Task<IActionResult> OnGetAsync(int id)
    {
        if (await _repository.ForbidUnlessFeatureAsync(this, AppFeatureCodes.SprintBoard) is { } blocked)
        {
            return blocked;
        }

        var project = await _repository.GetProjectForEditAsync(id);
        if (project is null)
        {
            return NotFound();
        }

        Project = project;
        BackNavigationUrl = BackNavigationExtensions.ResolveForProject(this, id);
        Workflow = await _repository.GetProjectWorkflowAsync(id);

        var sprints = await _repository.GetProjectSprintsAsync(id);
        ActiveSprint = sprints.FirstOrDefault(s =>
            string.Equals(s.Status, SprintStatusExtensions.Active, StringComparison.Ordinal));

        if (ActiveSprint is null)
        {
            Columns = [];
            return Page();
        }

        var issues = await _repository.GetSprintIssuesAsync(ActiveSprint.Id);
        var statuses = Workflow.Statuses.Select(s => s.Key).ToList();

        Columns = statuses
            .Select(status => new BoardColumn
            {
                Status = status,
                Issues = issues
                    .Where(i => string.Equals(i.Status, status, StringComparison.OrdinalIgnoreCase))
                    .ToList()
            })
            .ToList();

        return Page();
    }

    public async Task<IActionResult> OnPostMoveIssueAsync(int id, int issueId, string toStatus)
    {
        if (await _repository.ForbidUnlessFeatureAsync(this, AppFeatureCodes.SprintBoard) is { } blocked)
        {
            return blocked;
        }

        if (!User.CanEditWorkItems())
        {
            return Forbid();
        }

        var project = await _repository.GetProjectForEditAsync(id);
        if (project is null)
        {
            return NotFound();
        }

        var sprints = await _repository.GetProjectSprintsAsync(id);
        var activeSprint = sprints.FirstOrDefault(s =>
            string.Equals(s.Status, SprintStatusExtensions.Active, StringComparison.Ordinal));
        if (activeSprint is null)
        {
            return BadRequest();
        }

        var workflow = await _repository.GetProjectWorkflowAsync(id);
        var allowedStatuses = workflow.Statuses.Select(s => s.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!allowedStatuses.Contains(toStatus))
        {
            return BadRequest();
        }

        var sprintIssues = await _repository.GetSprintIssuesAsync(activeSprint.Id);
        if (!sprintIssues.Any(i => i.Id == issueId))
        {
            return NotFound();
        }

        var issue = await _repository.GetIssueAsync(issueId);
        if (issue is null || issue.ProjectId != id)
        {
            return NotFound();
        }

        if (!string.Equals(issue.Status, toStatus, StringComparison.Ordinal))
        {
            await _repository.UpdateIssueStatusAsync(issueId, toStatus);
            TempData.SetSuccess("Issue status updated.");
        }

        return RedirectToPage(new { id });
    }

    public string FormatStatus(string status) =>
        Workflow.Statuses.FirstOrDefault(s => string.Equals(s.Key, status, StringComparison.OrdinalIgnoreCase))?.Label
        ?? IssueStatusExtensions.ToLabel(status);

    public string GetInitials(string fullName)
    {
        var parts = fullName.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Concat(parts.Take(2).Select(part => char.ToUpperInvariant(part[0])));
    }

    public string GetPriorityGlyph(IssueSummary issue) => issue.Priority switch
    {
        "Low" => "↓",
        "Medium" => "↗",
        _ => "↑"
    };

    public string GetIssueTypeGlyph(IssueSummary _) => "◈";
}
