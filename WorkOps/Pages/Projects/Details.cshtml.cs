using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Projects;

public class DetailsModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public DetailsModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    public ProjectBoard? Project { get; private set; }

    [BindProperty(SupportsGet = true)]
    public string? Search { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Assignee { get; set; }

    public IReadOnlyList<BoardColumn> FilteredColumns { get; private set; } = [];

    public IReadOnlyList<string> Assignees { get; private set; } = [];

    public bool HasActiveFilters =>
        !string.IsNullOrWhiteSpace(Search) ||
        !string.IsNullOrWhiteSpace(Assignee);

    public async Task<IActionResult> OnGetAsync(int id)
    {
        Project = await _repository.GetProjectBoardAsync(id);
        if (Project is null)
        {
            return NotFound();
        }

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

        FilteredColumns = IssueStatusExtensions.AllTokens
            .Select(status => new BoardColumn
            {
                Status = status,
                Issues = filteredIssues.Where(issue => issue.Status == status).ToList()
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
        Search = search;
        Assignee = assignee;

        if (!IssueStatusExtensions.AllTokens.Contains(toStatus, StringComparer.Ordinal))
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

    public string FormatStatus(string status) => IssueStatusExtensions.ToLabel(status);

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
