using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages;

public class IndexModel : PageModel
{
    private const string CurrentUser = "Maya Chen";

    private readonly IWorkOpsRepository _repository;

    public IndexModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    [BindProperty(SupportsGet = true)]
    public int ProjectId { get; set; } = 1;

    [BindProperty(SupportsGet = true)]
    public string? Search { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Assignee { get; set; }

    [BindProperty(SupportsGet = true)]
    public bool OnlyMyIssues { get; set; }

    [BindProperty(SupportsGet = true)]
    public bool RecentOnly { get; set; }

    public ProjectBoard? Project { get; private set; }
    public ProjectWorkflowConfig Workflow { get; private set; } = ProjectWorkflowConfig.CreateDefault();

    public IReadOnlyList<BoardColumn> FilteredColumns { get; private set; } = [];

    public IReadOnlyList<string> Assignees { get; private set; } = [];
    public string DeliveryStatusPath =>
        Project is null
            ? DeliveryModelExtensions.GetStatusPathLabel(DeliveryModelExtensions.Kanban)
            : DeliveryModelExtensions.GetStatusPathLabel(Project.DeliveryModel);

    public bool HasActiveFilters =>
        !string.IsNullOrWhiteSpace(Search) ||
        !string.IsNullOrWhiteSpace(Assignee) ||
        OnlyMyIssues ||
        RecentOnly;

    public async Task<IActionResult> OnGetAsync()
    {
        Project = await _repository.GetProjectBoardAsync(ProjectId);
        if (Project is null)
        {
            return NotFound();
        }

        Workflow = await _repository.GetProjectWorkflowAsync(ProjectId);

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
            .Where(issue =>
                !OnlyMyIssues ||
                string.Equals(issue.Assignee, CurrentUser, StringComparison.OrdinalIgnoreCase))
            .Where(issue =>
                !RecentOnly ||
                issue.UpdatedUtc >= DateTime.UtcNow.AddDays(-3))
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

    public async Task<IActionResult> OnPostMoveIssueAsync(int issueId, string toStatus)
    {
        if (!User.CanEditWorkItems())
        {
            return Forbid();
        }

        var board = await _repository.GetProjectBoardAsync(ProjectId);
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
        if (issue is null || issue.ProjectId != ProjectId)
        {
            return NotFound();
        }

        await _repository.UpdateIssueStatusAsync(issueId, toStatus);
        TempData.SetSuccess("Issue status updated.");
        return RedirectToPage(new { ProjectId, Search, Assignee, OnlyMyIssues, RecentOnly });
    }

    public string FormatStatus(string status) =>
        Workflow.Statuses.FirstOrDefault(s => string.Equals(s.Key, status, StringComparison.OrdinalIgnoreCase))?.Label
        ?? IssueStatusExtensions.ToLabel(status);

    public string GetInitials(string fullName)
    {
        var parts = fullName
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Take(2)
            .Select(part => char.ToUpperInvariant(part[0]));

        return string.Concat(parts);
    }

    public string GetPriorityGlyph(IssueSummary issue) => issue.Priority switch
    {
        "Low" => "↓",
        "Medium" => "↗",
        _ => "↑"
    };

    public string GetIssueTypeGlyph(IssueSummary _) => "◈";
}
