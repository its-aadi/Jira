using WorkOps.Models;
using WorkOps.Options;
using WorkOps.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace WorkOps.Pages.Projects;

public class DetailsModel : PageModel
{
    private readonly IWorkOpsRepository _repository;
    private readonly TimelineHealthOptions _timelineHealth;

    public DetailsModel(IWorkOpsRepository repository, IOptions<TimelineHealthOptions> timelineHealth)
    {
        _repository = repository;
        _timelineHealth = timelineHealth.Value;
    }

    public ProjectBoard? Project { get; private set; }
    public ProjectWorkflowConfig Workflow { get; private set; } = ProjectWorkflowConfig.CreateDefault();

    [BindProperty(SupportsGet = true)]
    public string? Search { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Assignee { get; set; }

    public IReadOnlyList<BoardColumn> FilteredColumns { get; private set; } = [];

    public IReadOnlyList<string> Assignees { get; private set; } = [];

    public bool HasActiveFilters =>
        !string.IsNullOrWhiteSpace(Search) ||
        !string.IsNullOrWhiteSpace(Assignee);

    public TimelineHealthOptions TimelineHealth => _timelineHealth;

    public string GetHealthCssClass(IssueSummary issue) => IssueTimelineHealth.ToCssClass(issue, _timelineHealth);

    public string GetHealthLabel(IssueSummary issue) => IssueTimelineHealth.ToLabel(issue, _timelineHealth);

    public async Task<IActionResult> OnGetAsync(int id)
    {
        Project = await _repository.GetProjectBoardAsync(id);
        if (Project is null)
        {
            return NotFound();
        }

        Workflow = await _repository.GetProjectWorkflowAsync(id);

        Assignees = Project.Columns
            .SelectMany(column => column.Issues)
            .Select(issue => issue.Assignee)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name)
            .ToList();

        var filteredIssues = Project.Columns
            .SelectMany(column => column.Issues)
            .Where(issue =>
                string.IsNullOrWhiteSpace(Search) ||
                issue.Title.Contains(Search, StringComparison.OrdinalIgnoreCase) ||
                issue.Summary.Contains(Search, StringComparison.OrdinalIgnoreCase) ||
                issue.IssueKey.Contains(Search, StringComparison.OrdinalIgnoreCase))
            .Where(issue =>
                string.IsNullOrWhiteSpace(Assignee) ||
                string.Equals(issue.Assignee, Assignee, StringComparison.OrdinalIgnoreCase))
            .ToList();

        FilteredColumns = Project.Columns
            .Select(column => new BoardColumn
            {
                Status = column.Status,
                Issues = filteredIssues.Where(issue => string.Equals(issue.Status, column.Status, StringComparison.OrdinalIgnoreCase)).ToList()
            })
            .ToList();

        return Page();
    }

    public async Task<IActionResult> OnPostMoveIssueAsync(
        int id,
        int issueId,
        string toStatus,
        string? search,
        string? assignee)
    {
        if (!User.CanEditWorkItems())
        {
            return Forbid();
        }

        Search = search;
        Assignee = assignee;

        var board = await _repository.GetProjectBoardAsync(id);
        if (board is null)
        {
            return NotFound();
        }

        var allowedStatuses = board.Columns
            .Select(c => c.Status)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (!allowedStatuses.Contains(toStatus))
        {
            return BadRequest();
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

        return RedirectToPage(new { id, Search, Assignee });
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
}
