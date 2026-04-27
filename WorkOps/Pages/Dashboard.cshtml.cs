using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages;

public class DashboardModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public DashboardModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    [BindProperty(SupportsGet = true)]
    public string? Search { get; set; }

    /// <summary>Workflow status token, or null for all.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Status { get; set; }

    public WorkspaceDashboard Workspace { get; private set; } = null!;

    public IReadOnlyList<string> StatusFilterOptions => IssueStatusExtensions.AllTokens;

    public async Task OnGetAsync()
    {
        var statusFilter = string.IsNullOrWhiteSpace(Status) ? null : Status;
        Workspace = await _repository.GetWorkspaceDashboardAsync(Search, statusFilter);
    }

    public string FormatStatus(string status) => IssueStatusExtensions.ToLabel(status);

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
}
