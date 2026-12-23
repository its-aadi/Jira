using System.ComponentModel.DataAnnotations;
using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Projects;

public class BacklogModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public BacklogModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    public ProjectForEdit? Project { get; private set; }

    public IReadOnlyList<IssueSummary> BacklogIssues { get; private set; } = [];

    public IReadOnlyList<IssueSummary> FilteredBacklogIssues { get; private set; } = [];

    public IReadOnlyList<SprintSummary> Sprints { get; private set; } = [];

    public bool IsScrumProject { get; private set; }

    public string BackNavigationUrl { get; private set; } = "/";

    public bool OpenCreateSprintModal { get; private set; }

    [BindProperty(SupportsGet = true)]
    public string? StatusFilter { get; set; }

    [BindProperty(SupportsGet = true)]
    public string Sort { get; set; } = "updated";

    [BindProperty(SupportsGet = true)]
    public string SortDir { get; set; } = "desc";

    [BindProperty]
    public SprintCreateFormInput SprintInput { get; set; } = new();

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
        IsScrumProject = string.Equals(project.DeliveryModel, DeliveryModelExtensions.Scrum, StringComparison.Ordinal);
        BacklogIssues = await _repository.GetBacklogIssuesAsync(id);
        Sprints = await _repository.GetProjectSprintsAsync(id);
        FilteredBacklogIssues = ApplyBacklogView(BacklogIssues);
        SprintInput.ProjectId = id;
        SprintInput.Name = $"Sprint {Sprints.Count + 1}";
        BackNavigationUrl = BackNavigationExtensions.ResolveForProject(this, id);
        return Page();
    }

    public async Task<IActionResult> OnPostCreateSprintAsync(int id)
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

        Project = project;
        IsScrumProject = string.Equals(project.DeliveryModel, DeliveryModelExtensions.Scrum, StringComparison.Ordinal);
        SprintInput.ProjectId = id;

        if (SprintInput.EndDate < SprintInput.StartDate)
        {
            ModelState.AddModelError($"{nameof(SprintInput)}.{nameof(SprintInput.EndDate)}", "End date must be on or after the start date.");
        }

        if (!ModelState.IsValid)
        {
            BacklogIssues = await _repository.GetBacklogIssuesAsync(id);
            Sprints = await _repository.GetProjectSprintsAsync(id);
            FilteredBacklogIssues = ApplyBacklogView(BacklogIssues);
            BackNavigationUrl = BackNavigationExtensions.ResolveForProject(this, id);
            OpenCreateSprintModal = true;
            return Page();
        }

        var input = new SprintCreateInput
        {
            ProjectId = id,
            Name = SprintInput.Name.Trim(),
            Goal = SprintInput.Goal.Trim(),
            StartDate = SprintInput.StartDate,
            EndDate = SprintInput.EndDate
        };

        await _repository.CreateSprintAsync(input);
        TempData.SetSuccess("Sprint created.");
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostAssignIssueAsync(int id, int issueId, int? sprintId)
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

        var issue = await _repository.GetIssueAsync(issueId);
        if (issue is null || issue.ProjectId != id)
        {
            return NotFound();
        }

        if (sprintId is int sid)
        {
            var sprints = await _repository.GetProjectSprintsAsync(id);
            if (!sprints.Any(s => s.Id == sid))
            {
                return BadRequest();
            }
        }

        await _repository.AssignIssueToSprintAsync(issueId, sprintId);
        TempData.SetSuccess(sprintId is null ? "Issue moved back to the backlog." : "Issue assigned to sprint.");
        return RedirectToPage(new { id });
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

    public IReadOnlyList<string> StatusFilterOptions =>
        BacklogIssues.Select(i => i.Status).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s).ToList();

    private IReadOnlyList<IssueSummary> ApplyBacklogView(IReadOnlyList<IssueSummary> issues)
    {
        IEnumerable<IssueSummary> query = issues;

        if (!string.IsNullOrWhiteSpace(StatusFilter))
        {
            query = query.Where(i => string.Equals(i.Status, StatusFilter, StringComparison.OrdinalIgnoreCase));
        }

        var descending = string.Equals(SortDir, "desc", StringComparison.OrdinalIgnoreCase);
        query = Sort.ToLowerInvariant() switch
        {
            "key" => descending ? query.OrderByDescending(i => i.IssueKey) : query.OrderBy(i => i.IssueKey),
            "title" => descending ? query.OrderByDescending(i => i.Title) : query.OrderBy(i => i.Title),
            "status" => descending ? query.OrderByDescending(i => i.Status) : query.OrderBy(i => i.Status),
            "type" => descending ? query.OrderByDescending(i => i.IssueType) : query.OrderBy(i => i.IssueType),
            "assignee" => descending ? query.OrderByDescending(i => i.Assignee) : query.OrderBy(i => i.Assignee),
            _ => descending ? query.OrderByDescending(i => i.UpdatedUtc) : query.OrderBy(i => i.UpdatedUtc)
        };

        return query.ToList();
    }

    public sealed class SprintCreateFormInput
    {
        public int ProjectId { get; set; }

        [Required, StringLength(80)]
        [Display(Name = "Sprint name")]
        public string Name { get; set; } = string.Empty;

        [StringLength(400)]
        [Display(Name = "Sprint goal")]
        public string Goal { get; set; } = string.Empty;

        [Required]
        [Display(Name = "Start date")]
        [DataType(DataType.Date)]
        public DateTime StartDate { get; set; } = DateTime.UtcNow.Date;

        [Required]
        [Display(Name = "End date")]
        [DataType(DataType.Date)]
        public DateTime EndDate { get; set; } = DateTime.UtcNow.Date.AddDays(13);
    }
}
