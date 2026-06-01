using System.Globalization;
using System.IO;
using System.Security.Claims;
using System.Text.RegularExpressions;
using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Data.SqlClient;

namespace WorkOps.Pages.Issues;

[Authorize(Policy = WorkOpsAuthPolicies.WorkItemsEdit)]
public class CreateModel : PageModel
{
    private const string GenericSaveErrorMessage =
        "Could not save the work item. Please check your entries and try again.";

    private readonly IWorkOpsRepository _repository;
    private readonly ILogger<CreateModel> _logger;

    public CreateModel(IWorkOpsRepository repository, ILogger<CreateModel> logger)
    {
        _repository = repository;
        _logger = logger;
    }

    [BindProperty]
    public IssueCreateInput Input { get; set; } = new();

    [BindProperty]
    public List<IFormFile> AttachmentFiles { get; set; } = [];

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public List<SelectListItem> ProjectOptions { get; private set; } = [];

    /// <summary>Logged-in user display for Reporter (read-only on the form).</summary>
    public string? ReporterDisplay { get; private set; }

    public IReadOnlyList<string> IssueTypes => IssueTypeExtensions.AllTokens;
    public IReadOnlyList<string> Priorities => IssuePriorityExtensions.AllTokens;
    public ProjectWorkflowConfig Workflow { get; private set; } = ProjectWorkflowConfig.CreateDefault();
    public IReadOnlyList<string> Statuses { get; private set; } = IssueStatusExtensions.AllTokens;
    public string SelectedDeliveryModel { get; private set; } = DeliveryModelExtensions.Kanban;
    public IReadOnlyList<string> DeliveryGuidance => DeliveryModelExtensions.GetGuidance(SelectedDeliveryModel);
    public string DeliveryStatusPath => DeliveryModelExtensions.GetStatusPathLabel(SelectedDeliveryModel);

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

    public async Task OnGetAsync(int? projectid, string? returnUrl)
    {
        ReturnUrl = ResolveReturnUrl(returnUrl);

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
        await LoadDeliveryModelAsync();
        await LoadWorkflowAsync();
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
            Input.IssueType,
            Input.StartDate,
            Input.EndDate);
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
            // Reporter is server-assigned; clear binder-generated required error and re-validate this field.
            ModelState.Remove($"{nameof(Input)}.{nameof(Input.Reporter)}");
            TryValidateModel(Input, nameof(Input));
        }

        await LoadParentLinkOptionsAsync();
        await SetReporterDisplayAsync();
        await LoadDeliveryModelAsync();
        await LoadWorkflowAsync();

        if (!Statuses.Contains(Input.Status, StringComparer.OrdinalIgnoreCase))
        {
            ModelState.AddModelError($"{nameof(Input)}.{nameof(Input.Status)}", "Invalid status for this project's workflow.");
        }

        if (string.IsNullOrWhiteSpace(Input.MentionedUserIdsCsv))
        {
            Input.MentionedUserIdsCsv = await ResolveMentionedUserIdsCsvFromTextAsync(Input.Description);
        }

        if ((Input.Description?.Contains('@') ?? false) && string.IsNullOrWhiteSpace(Input.MentionedUserIdsCsv))
        {
            ModelState.AddModelError(
                $"{nameof(Input)}.{nameof(Input.Description)}",
                "Select a user from suggestions after typing @ to create a mention.");
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        int issueId;
        try
        {
            var softWarnings = await CollectSoftWarningsAsync();
            if (softWarnings.Count > 0)
            {
                TempData.SetInfo(string.Join(" ", softWarnings));
            }

            issueId = await _repository.CreateIssueAsync(Input);

            if (AttachmentFiles.Count > 0)
            {
                foreach (var file in AttachmentFiles)
                {
                    if (file is null || file.Length == 0)
                    {
                        continue;
                    }

                    var safeFileName = Path.GetFileName(file.FileName ?? string.Empty);
                    var ext = Path.GetExtension(safeFileName).ToLowerInvariant();
                    if (!AllowedAttachmentExtensions.Contains(ext))
                    {
                        continue;
                    }

                    if (file.Length > MaxAttachmentBytes)
                    {
                        continue;
                    }

                    await using var ms = new MemoryStream();
                    await file.CopyToAsync(ms);
                    var contentType = string.IsNullOrWhiteSpace(file.ContentType)
                        ? "application/octet-stream"
                        : file.ContentType;
                    await _repository.AddIssueAttachmentAsync(issueId, safeFileName, contentType, ms.ToArray());
                }
            }

            TempData.SetSuccess("Work item created successfully.");

            if (!string.IsNullOrWhiteSpace(ReturnUrl) && Url.IsLocalUrl(ReturnUrl))
            {
                return LocalRedirect(ReturnUrl);
            }

            return RedirectToPage("/Issues/Details", new { id = issueId });
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "Create issue rejected for project {ProjectId}", Input.ProjectId);
            ModelState.AddModelError(string.Empty, ex.Message);
            TempData.SetError(ex.Message);
            return Page();
        }
        catch (SqlException ex)
        {
            _logger.LogError(ex, "Database error while creating issue for project {ProjectId}", Input.ProjectId);
            AddGenericSaveError();
            return Page();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error while creating issue for project {ProjectId}", Input.ProjectId);
            AddGenericSaveError();
            return Page();
        }
    }

    public string FormatStatus(string status) =>
        Workflow.Statuses.FirstOrDefault(s => string.Equals(s.Key, status, StringComparison.OrdinalIgnoreCase))?.Label
        ?? IssueStatusExtensions.ToLabel(status);

    private void AddGenericSaveError()
    {
        ModelState.AddModelError(string.Empty, GenericSaveErrorMessage);
        TempData.SetError(GenericSaveErrorMessage);
    }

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

    private string? ResolveReturnUrl(string? returnUrl)
    {
        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
        {
            return returnUrl;
        }

        var referer = Request.Headers.Referer.ToString();
        if (Uri.TryCreate(referer, UriKind.Absolute, out var refererUri))
        {
            var candidate = refererUri.PathAndQuery;
            if (Url.IsLocalUrl(candidate) &&
                !string.Equals(refererUri.AbsolutePath, "/Issues/Create", StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }

        return null;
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

    private async Task LoadDeliveryModelAsync()
    {
        if (Input.ProjectId <= 0)
        {
            SelectedDeliveryModel = DeliveryModelExtensions.Kanban;
            return;
        }

        SelectedDeliveryModel = await _repository.GetProjectDeliveryModelAsync(Input.ProjectId)
            ?? DeliveryModelExtensions.Kanban;
    }

    private async Task LoadWorkflowAsync()
    {
        if (Input.ProjectId <= 0)
        {
            Workflow = ProjectWorkflowConfig.CreateDefault();
            Statuses = Workflow.Statuses.Select(s => s.Key).ToList();
            if (string.IsNullOrWhiteSpace(Input.Status))
            {
                Input.Status = Statuses.FirstOrDefault() ?? IssueStatusExtensions.Backlog;
            }
            return;
        }

        try
        {
            Workflow = await _repository.GetProjectWorkflowAsync(Input.ProjectId);
        }
        catch (InvalidOperationException)
        {
            Workflow = ProjectWorkflowConfig.CreateDefault();
        }

        Statuses = Workflow.Statuses.Select(s => s.Key).ToList();

        if (string.IsNullOrWhiteSpace(Input.Status) || !Statuses.Contains(Input.Status, StringComparer.OrdinalIgnoreCase))
        {
            Input.Status = Statuses.FirstOrDefault() ?? IssueStatusExtensions.Backlog;
        }
    }

    private async Task<List<string>> CollectSoftWarningsAsync()
    {
        var warnings = new List<string>();
        var rank = DeliveryModelExtensions.GetStatusRank(Input.Status);
        if (rank > DeliveryModelExtensions.GetStatusRank(IssueStatusExtensions.InProgress))
        {
            warnings.Add($"Workflow guidance ({SelectedDeliveryModel}): new items usually start in {IssueStatusExtensions.ToLabel(IssueStatusExtensions.Backlog)} or {IssueStatusExtensions.ToLabel(IssueStatusExtensions.InProgress)}.");
        }

        if (string.Equals(SelectedDeliveryModel, DeliveryModelExtensions.Waterfall, StringComparison.Ordinal) &&
            !string.Equals(Input.IssueType, IssueTypeExtensions.Epic, StringComparison.Ordinal) &&
            (!Input.StartDate.HasValue || !Input.EndDate.HasValue))
        {
            warnings.Add("Waterfall guidance: set both start and end dates for non-epic items.");
        }

        if (string.Equals(SelectedDeliveryModel, DeliveryModelExtensions.Kanban, StringComparison.Ordinal))
        {
            var inProgressCount = await _repository.GetInProgressIssueCountForAssigneeAsync(Input.ProjectId, Input.Assignee);
            if (string.Equals(Input.Status, IssueStatusExtensions.InProgress, StringComparison.Ordinal))
            {
                inProgressCount++;
            }

            if (inProgressCount > DeliveryModelExtensions.KanbanWipWarningThreshold)
            {
                warnings.Add($"Kanban guidance: assignee WIP is {inProgressCount}, above recommended threshold {DeliveryModelExtensions.KanbanWipWarningThreshold}.");
            }
        }

        if ((string.Equals(SelectedDeliveryModel, DeliveryModelExtensions.Scrum, StringComparison.Ordinal) ||
             string.Equals(SelectedDeliveryModel, DeliveryModelExtensions.Kanban, StringComparison.Ordinal)) &&
            Input.StoryPoints.HasValue &&
            Input.StoryPoints.Value > 8)
        {
            warnings.Add($"{SelectedDeliveryModel} guidance: consider splitting work items larger than 8 story points.");
        }

        return warnings;
    }

    private async Task<string?> ResolveMentionedUserIdsCsvFromTextAsync(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || !text.Contains('@', StringComparison.Ordinal))
        {
            return null;
        }

        var matches = Regex.Matches(text, @"@([A-Za-z][A-Za-z0-9._-]*(?:\s+[A-Za-z][A-Za-z0-9._-]*)*)");
        if (matches.Count == 0)
        {
            return null;
        }

        var names = matches
            .Select(m => m.Groups[1].Value.Trim())
            .Where(name => name.Length >= 2)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToList();

        if (names.Count == 0)
        {
            return null;
        }

        var ids = new HashSet<int>();
        foreach (var name in names)
        {
            var candidates = await _repository.SearchUsersForMentionsAsync(name, 20);
            var matched = candidates.FirstOrDefault(x => string.Equals(x.Label, name, StringComparison.OrdinalIgnoreCase));
            if (matched is not null)
            {
                ids.Add(matched.Id);
            }
        }

        return ids.Count == 0
            ? null
            : string.Join(",", ids.OrderBy(id => id));
    }

    private const long MaxAttachmentBytes = 10L * 1024 * 1024;
    private static readonly HashSet<string> AllowedAttachmentExtensions =
    [
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".svg",
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".txt"
    ];
}
