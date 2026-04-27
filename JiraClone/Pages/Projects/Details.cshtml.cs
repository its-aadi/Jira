using JiraClone.Models;
using JiraClone.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JiraClone.Pages.Projects;

public class DetailsModel : PageModel
{
    private readonly IJiraRepository _repository;

    public DetailsModel(IJiraRepository repository)
    {
        _repository = repository;
    }

    public ProjectBoard? Project { get; private set; }

    /// <summary>When set, the board only shows issues assigned to this user (query: ?assignee=userId).</summary>
    [BindProperty(SupportsGet = true)]
    public int? Assignee { get; set; }

    public string? AssigneeFilterLabel =>
        Project is null || Assignee is null
            ? null
            : Project.Contributors.FirstOrDefault(c => c.UserId == Assignee.Value)?.DisplayName;

    public async Task<IActionResult> OnGetAsync(int id)
    {
        Project = await _repository.GetProjectBoardAsync(id, Assignee);
        return Project is null ? NotFound() : Page();
    }

    public async Task<IActionResult> OnPostMoveIssueAsync(int id, int issueId, string toStatus)
    {
        if (!IssueStatusExtensions.AllTokens.Contains(toStatus, StringComparer.Ordinal))
        {
            return BadRequest();
        }

        var issue = await _repository.GetIssueAsync(issueId);
        if (issue is null || issue.ProjectId != id)
        {
            return NotFound();
        }

        if (string.Equals(issue.Status, toStatus, StringComparison.Ordinal))
        {
            return Assignee is { } assignee
                ? RedirectToPage(new { id, assignee })
                : RedirectToPage(new { id });
        }

        await _repository.UpdateIssueStatusAsync(issueId, toStatus);
        return Assignee is { } a
            ? RedirectToPage(new { id, assignee = a })
            : RedirectToPage(new { id });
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
