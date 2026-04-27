using System.Globalization;
using System.Security.Claims;
using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace WorkOps.Pages.Issues;

public class CreateModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public CreateModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    [BindProperty]
    public IssueCreateInput Input { get; set; } = new();

    public List<SelectListItem> ProjectOptions { get; private set; } = [];

    /// <summary>Logged-in user display for Reporter (read-only on the form).</summary>
    public string? ReporterDisplay { get; private set; }

    public IReadOnlyList<string> IssueTypes => IssueTypeExtensions.AllTokens;
    public IReadOnlyList<string> Priorities => IssuePriorityExtensions.AllTokens;
    public IReadOnlyList<string> Statuses => IssueStatusExtensions.AllTokens;

    public List<SelectListItem> ParentLinkOptions { get; private set; } = [];

    public bool ShowParentLinkField =>
        !string.Equals(Input.IssueType, IssueTypeExtensions.Epic, StringComparison.Ordinal);

    public string ParentLinkFieldLabel
    {
        get
        {
            if (string.Equals(Input.IssueType, IssueTypeExtensions.Story, StringComparison.Ordinal))
            {
                return "Link to epic";
            }

            if (string.Equals(Input.IssueType, IssueTypeExtensions.Task, StringComparison.Ordinal) ||
                string.Equals(Input.IssueType, IssueTypeExtensions.Bug, StringComparison.Ordinal))
            {
                return "Link to user story";
            }

            return "Parent work item";
        }
    }

    public async Task OnGetAsync(int? projectid)
    {
        await LoadProjectsAsync();
        if (projectid is > 0)
        {
            if (ProjectOptions.Exists(o => o.Value == projectid.Value.ToString(CultureInfo.InvariantCulture)))
            {
                Input.ProjectId = projectid.Value;
            }
        }

        if (string.Equals(Input.IssueType, IssueTypeExtensions.Epic, StringComparison.Ordinal))
        {
            Input.ParentIssueId = null;
        }

        await LoadParentLinkOptionsAsync();
        await SetReporterDisplayAsync();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        await LoadProjectsAsync();
        if (string.Equals(Input.IssueType, IssueTypeExtensions.Epic, StringComparison.Ordinal))
        {
            Input.ParentIssueId = null;
        }

        var linkErr = await _repository.GetParentLinkValidationErrorAsync(
            Input.ProjectId,
            Input.ParentIssueId,
            Input.IssueType);
        if (linkErr is not null)
        {
            ModelState.AddModelError("Input.ParentIssueId", linkErr);
        }

        var reporter = await GetCurrentUserDisplayNameAsync();
        if (string.IsNullOrEmpty(reporter))
        {
            ModelState.AddModelError(string.Empty, "Could not resolve your profile for Reporter. Try signing in again.");
        }
        else
        {
            Input.Reporter = reporter;
        }

        await LoadParentLinkOptionsAsync();
        await SetReporterDisplayAsync();

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var issueId = await _repository.CreateIssueAsync(Input);
        return RedirectToPage("/Issues/Details", new { id = issueId });
    }

    public string FormatStatus(string status) => IssueStatusExtensions.ToLabel(status);

    private async Task SetReporterDisplayAsync()
    {
        ReporterDisplay = await GetCurrentUserDisplayNameAsync();
    }

    private async Task<string?> GetCurrentUserDisplayNameAsync()
    {
        var email = User.FindFirstValue(ClaimTypes.Email);
        if (string.IsNullOrEmpty(email))
        {
            return null;
        }

        return await _repository.GetUserDisplayNameByEmailAsync(email);
    }

    private async Task LoadProjectsAsync()
    {
        var projects = await _repository.GetProjectLookupAsync();
        ProjectOptions = projects
            .Select(project => new SelectListItem(project.Label, project.Id.ToString(CultureInfo.InvariantCulture)))
            .ToList();

        if (Input.ProjectId == 0 && ProjectOptions.Count > 0)
        {
            Input.ProjectId = int.Parse(ProjectOptions[0].Value!, CultureInfo.InvariantCulture);
        }
    }

    private async Task LoadParentLinkOptionsAsync()
    {
        if (Input.ProjectId <= 0)
        {
            ParentLinkOptions = [new("— Select one —", "")];
            return;
        }

        if (string.Equals(Input.IssueType, IssueTypeExtensions.Epic, StringComparison.Ordinal))
        {
            ParentLinkOptions = [new("— Not applicable (epic) —", "")];
            return;
        }

        IReadOnlyList<LookupItem> source = string.Equals(Input.IssueType, IssueTypeExtensions.Story, StringComparison.Ordinal)
            ? await _repository.GetIssuesForParentLinkAsync(Input.ProjectId, IssueTypeExtensions.Epic)
            : await _repository.GetIssuesForParentLinkAsync(Input.ProjectId, IssueTypeExtensions.Story);

        var items = new List<SelectListItem>
        {
            new("— Select one —", "")
            {
                Selected = !Input.ParentIssueId.HasValue
            }
        };
        foreach (var o in source)
        {
            var id = o.Id.ToString(CultureInfo.InvariantCulture);
            items.Add(new SelectListItem(o.Label, id) { Selected = Input.ParentIssueId == o.Id });
        }

        ParentLinkOptions = items;
    }
}
