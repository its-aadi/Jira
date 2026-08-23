using System.ComponentModel.DataAnnotations;
using System.IO;
using System.Security.Claims;
using System.Text.RegularExpressions;
using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Issues;

public class DetailsModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public DetailsModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    public IssueDetails? Issue { get; private set; }
    public ProjectWorkflowConfig Workflow { get; private set; } = ProjectWorkflowConfig.CreateDefault();

    [BindProperty]
    public CommentInput Comment { get; set; } = new();

    [BindProperty]
    public IssueEditInput Edit { get; set; } = new();

    [BindProperty]
    public IFormFile? AttachmentFile { get; set; }

    public IReadOnlyList<string> Statuses { get; private set; } = IssueStatusExtensions.AllTokens;

    public IReadOnlyList<string> IssueTypes => IssueTypeExtensions.AllTokens;

    public IReadOnlyList<string> Priorities => IssuePriorityExtensions.AllTokens;
    public IReadOnlyList<string> DeliveryGuidance =>
        Issue is null
            ? DeliveryModelExtensions.GetGuidance(DeliveryModelExtensions.Kanban)
            : DeliveryModelExtensions.GetGuidance(Issue.ProjectDeliveryModel);

    public IReadOnlyList<AuditEventSummary> Activity { get; private set; } = [];
    public IReadOnlyList<IssueLinkRef> IssueLinks { get; private set; } = [];
    public IReadOnlyList<string> WatcherNames { get; private set; } = [];
    public IReadOnlyList<IssueExternalLink> ExternalLinks { get; private set; } = [];
    public IReadOnlyList<IssueBuildStatus> BuildStatuses { get; private set; } = [];
    public IReadOnlyList<LabelItem> Labels { get; private set; } = [];

    [BindProperty]
    public int? LinkTargetIssueId { get; set; }

    [BindProperty]
    public string LinkType { get; set; } = IssueLinkTypes.RelatesTo;

    public string DeliveryStatusPath =>
        Issue is null
            ? DeliveryModelExtensions.GetStatusPathLabel(DeliveryModelExtensions.Kanban)
            : DeliveryModelExtensions.GetStatusPathLabel(Issue.ProjectDeliveryModel);

    /// <summary>Display name of the signed-in user (for comment author read-only UI).</summary>
    public string? CommentAuthorDisplay { get; private set; }

    /// <summary>Link target for the top “Back” control: previous in-app page when known, otherwise the project board.</summary>
    public string BackNavigationUrl { get; private set; } = string.Empty;

    private const string BackUrlTempDataPrefix = "IssueDetailsBack_";

    public async Task<IActionResult> OnGetAsync(int id) =>
        await LoadIssueOrNotFoundAsync(id, preserveEditFromBinding: false);

    public async Task<IActionResult> OnPostCommentAsync(int id)
    {
        if (!User.CanEditWorkItems())
        {
            return Forbid();
        }

        FilterModelStateForPrefix(nameof(Comment));

        var email = User.FindFirstValue(ClaimTypes.Email);
        if (string.IsNullOrEmpty(email))
        {
            return RedirectToPage(
                "/Auth/Login",
                new { returnUrl = $"{Request.Path}{Request.QueryString}" });
        }

        var authorDisplay = await _repository.GetUserDisplayNameByEmailAsync(email);
        if (string.IsNullOrEmpty(authorDisplay))
        {
            ModelState.AddModelError(string.Empty, "Your account could not be resolved for commenting.");
            return await LoadIssueOrNotFoundAsync(id, preserveEditFromBinding: false);
        }

        Comment.Author = authorDisplay;
        ModelState.Remove($"{nameof(Comment)}.{nameof(Comment.Author)}");
        ModelState.ClearValidationState($"{nameof(Comment)}.{nameof(Comment.Author)}");
        TryValidateModel(Comment, nameof(Comment));

        if (string.IsNullOrWhiteSpace(Comment.MentionedUserIdsCsv))
        {
            Comment.MentionedUserIdsCsv = await ResolveMentionedUserIdsCsvFromTextAsync(Comment.Body);
        }

        if ((Comment.Body?.Contains('@') ?? false) && string.IsNullOrWhiteSpace(Comment.MentionedUserIdsCsv))
        {
            ModelState.AddModelError(
                $"{nameof(Comment)}.{nameof(Comment.Body)}",
                "Select a user from suggestions after typing @ to create a mention.");
        }

        if (!ModelState.IsValid)
        {
            return await LoadIssueOrNotFoundAsync(id, preserveEditFromBinding: false);
        }

        try
        {
            await _repository.AddCommentAsync(id, Comment);
            TempData.SetSuccess("Comment added successfully.");
        }
        catch (InvalidOperationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            TempData.SetError(ex.Message);
            return await LoadIssueOrNotFoundAsync(id, preserveEditFromBinding: false);
        }

        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostEditAsync(int id)
    {
        if (!User.CanEditWorkItems())
        {
            return Forbid();
        }

        RemovePrefixedModelState(nameof(Comment));
        ModelState.Remove(nameof(Comment.Body));
        ModelState.Remove(nameof(Comment.Author));
        ModelState.ClearValidationState(nameof(Comment.Body));
        ModelState.ClearValidationState(nameof(Comment.Author));

        var issueForReporter = await _repository.GetIssueAsync(id);
        if (issueForReporter is null)
        {
            return NotFound();
        }

        Workflow = await _repository.GetProjectWorkflowAsync(issueForReporter.ProjectId);
        Statuses = Workflow.Statuses.Select(s => s.Key).ToList();

        Edit.Reporter = issueForReporter.Reporter;
        // Reporter is read-only/server-assigned on edit; clear binder state for Reporter and re-validate Edit.
        var reporterKey = $"{nameof(Edit)}.{nameof(Edit.Reporter)}";
        ModelState.Remove(reporterKey);
        ModelState.ClearValidationState(reporterKey);
        TryValidateModel(Edit, nameof(Edit));

        if (!IssueTypeExtensions.AllTokens.Contains(Edit.IssueType, StringComparer.Ordinal))
        {
            ModelState.AddModelError($"{nameof(Edit)}.{nameof(Edit.IssueType)}", "Invalid issue type.");
        }

        if (!IssuePriorityExtensions.AllTokens.Contains(Edit.Priority, StringComparer.Ordinal))
        {
            ModelState.AddModelError($"{nameof(Edit)}.{nameof(Edit.Priority)}", "Invalid priority.");
        }

        if (!Statuses.Contains(Edit.Status, StringComparer.OrdinalIgnoreCase))
        {
            ModelState.AddModelError($"{nameof(Edit)}.{nameof(Edit.Status)}", "Invalid status for this project's workflow.");
        }

        if (string.IsNullOrWhiteSpace(Edit.MentionedUserIdsCsv))
        {
            Edit.MentionedUserIdsCsv = await ResolveMentionedUserIdsCsvFromTextAsync(Edit.Description);
        }

        if ((Edit.Description?.Contains('@') ?? false) && string.IsNullOrWhiteSpace(Edit.MentionedUserIdsCsv))
        {
            ModelState.AddModelError(
                $"{nameof(Edit)}.{nameof(Edit.Description)}",
                "Select a user from suggestions after typing @ to create a mention.");
        }

        if (!ModelState.IsValid)
        {
            return await LoadIssueOrNotFoundAsync(id, preserveEditFromBinding: true);
        }

        if (int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var editorId))
        {
            var activeLock = await _repository.GetActiveEditLockAsync(id, "description");
            if (activeLock is not null && activeLock.UserId != editorId)
            {
                ModelState.AddModelError(string.Empty, $"{activeLock.UserDisplayName} is editing the description. Try again shortly.");
                TempData.SetError($"{activeLock.UserDisplayName} is editing the description.");
                return await LoadIssueOrNotFoundAsync(id, preserveEditFromBinding: true);
            }
        }

        try
        {
            var softWarnings = await CollectSoftWarningsAsync(issueForReporter);
            if (softWarnings.Count > 0)
            {
                TempData.SetInfo(string.Join(" ", softWarnings));
            }

            await _repository.UpdateIssueAsync(id, Edit);
            TempData.SetSuccess("Issue updated successfully.");
        }
        catch (InvalidOperationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            TempData.SetError(ex.Message);
            return await LoadIssueOrNotFoundAsync(id, preserveEditFromBinding: true);
        }

        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostUploadAttachmentAsync(int id)
    {
        if (!User.CanEditWorkItems())
        {
            return Forbid();
        }

        if (AttachmentFile is null || AttachmentFile.Length == 0)
        {
            TempData.SetError("Select a file to upload.");
            return RedirectToPage(new { id });
        }

        if (AttachmentFile.Length > MaxAttachmentBytes)
        {
            TempData.SetError("File is too large. Maximum allowed size is 10 MB.");
            return RedirectToPage(new { id });
        }

        var safeFileName = Path.GetFileName(AttachmentFile.FileName ?? string.Empty);
        var ext = Path.GetExtension(safeFileName).ToLowerInvariant();
        if (!AllowedAttachmentExtensions.Contains(ext))
        {
            TempData.SetError("Unsupported file type. Allowed: images, PDF, DOC, DOCX, XLS, XLSX, TXT.");
            return RedirectToPage(new { id });
        }

        byte[] content;
        await using (var ms = new MemoryStream())
        {
            await AttachmentFile.CopyToAsync(ms);
            content = ms.ToArray();
        }

        var contentType = string.IsNullOrWhiteSpace(AttachmentFile.ContentType)
            ? "application/octet-stream"
            : AttachmentFile.ContentType;

        try
        {
            await _repository.AddIssueAttachmentAsync(id, safeFileName, contentType, content);
            TempData.SetSuccess("Attachment uploaded.");
        }
        catch (InvalidOperationException ex)
        {
            TempData.SetError(ex.Message);
        }

        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnGetAttachmentAsync(int id, int attachmentId)
    {
        if (attachmentId <= 0)
        {
            return NotFound();
        }

        var issue = await _repository.GetIssueAsync(id);
        if (issue is null)
        {
            return NotFound();
        }

        var file = await _repository.GetIssueAttachmentAsync(attachmentId);
        if (file is null || file.IssueId != id)
        {
            return NotFound();
        }

        return File(file.Content, file.ContentType, file.FileName);
    }

    public async Task<IActionResult> OnPostAddLinkAsync(int id)
    {
        if (!User.CanEditWorkItems() || LinkTargetIssueId is not int targetId || targetId <= 0)
        {
            return Forbid();
        }

        await _repository.AddIssueLinkAsync(id, targetId, LinkType);
        TempData.SetSuccess("Issue link added.");
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostRemoveLinkAsync(int id, int linkId)
    {
        if (!User.CanEditWorkItems())
        {
            return Forbid();
        }

        await _repository.RemoveIssueLinkAsync(linkId);
        TempData.SetSuccess("Issue link removed.");
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostArchiveAsync(int id)
    {
        if (!User.CanEditWorkItems())
        {
            return Forbid();
        }

        var issue = await _repository.GetIssueAsync(id);
        if (issue is null)
        {
            return NotFound();
        }

        await _repository.ArchiveIssueAsync(id);
        TempData.SetSuccess("Issue archived.");
        return RedirectToPage("/Projects/Details", new { id = issue.ProjectId });
    }

    public string FormatStatus(string status) =>
        Workflow.Statuses.FirstOrDefault(s => string.Equals(s.Key, status, StringComparison.OrdinalIgnoreCase))?.Label
        ?? IssueStatusExtensions.ToLabel(status);

    private async Task<IActionResult> LoadIssueOrNotFoundAsync(int id, bool preserveEditFromBinding)
    {
        Issue = await _repository.GetIssueAsync(id);
        if (Issue is null)
        {
            return NotFound();
        }

        Workflow = await _repository.GetProjectWorkflowAsync(Issue.ProjectId);
        Statuses = Workflow.Statuses.Select(s => s.Key).ToList();
        Activity = await _repository.GetIssueActivityAsync(id);
        IssueLinks = await _repository.GetIssueLinksAsync(id);
        WatcherNames = await _repository.GetIssueWatcherNamesAsync(id);
        ExternalLinks = await _repository.GetIssueExternalLinksAsync(id);
        BuildStatuses = await _repository.GetIssueBuildStatusesAsync(id);
        Labels = await _repository.GetIssueLabelsAsync(id);

        var email = User.FindFirstValue(ClaimTypes.Email);
        CommentAuthorDisplay = string.IsNullOrEmpty(email)
            ? null
            : await _repository.GetUserDisplayNameByEmailAsync(email);

        if (!preserveEditFromBinding)
        {
            PopulateEditFromIssue();
        }

        BackNavigationUrl = Issue is null
            ? "/"
            : BackNavigationExtensions.Resolve(
                Request,
                TempData,
                Url.Page("/Index", new { projectId = Issue.ProjectId }) ?? "/",
                BackUrlTempDataPrefix + id);
        return Page();
    }

    private void PopulateEditFromIssue()
    {
        if (Issue is null)
        {
            return;
        }

        Edit = new IssueEditInput
        {
            Title = Issue.Title,
            Summary = Issue.Summary,
            Description = Issue.Description,
            IssueType = Issue.IssueType,
            Priority = Issue.Priority,
            Status = Issue.Status,
            Assignee = Issue.Assignee,
            Reporter = Issue.Reporter,
            StoryPoints = Issue.StoryPoints,
            StartDate = Issue.StartDate,
            EndDate = Issue.EndDate
        };
    }

    private void RemovePrefixedModelState(string prefix)
    {
        foreach (var key in ModelState.Keys.Where(k => k.StartsWith(prefix + ".", StringComparison.Ordinal)).ToList())
        {
            ModelState.Remove(key);
        }

        ModelState.Remove(prefix);
    }

    private void FilterModelStateForPrefix(string prefix)
    {
        foreach (var key in ModelState.Keys.ToList())
        {
            if (string.Equals(key, prefix, StringComparison.Ordinal) ||
                key.StartsWith(prefix + ".", StringComparison.Ordinal))
            {
                continue;
            }

            ModelState.Remove(key);
        }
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

    private async Task<List<string>> CollectSoftWarningsAsync(IssueDetails currentIssue)
    {
        var warnings = new List<string>();
        var deliveryModel = currentIssue.ProjectDeliveryModel;

        if (!string.Equals(Edit.Status, currentIssue.Status, StringComparison.Ordinal))
        {
            var fromRank = DeliveryModelExtensions.GetStatusRank(currentIssue.Status);
            var toRank = DeliveryModelExtensions.GetStatusRank(Edit.Status);
            if (toRank < fromRank)
            {
                warnings.Add($"Workflow guidance ({deliveryModel}): status moved backward from {IssueStatusExtensions.ToLabel(currentIssue.Status)} to {IssueStatusExtensions.ToLabel(Edit.Status)}.");
            }
        }

        if (string.Equals(deliveryModel, DeliveryModelExtensions.Waterfall, StringComparison.Ordinal) &&
            !string.Equals(Edit.IssueType, IssueTypeExtensions.Epic, StringComparison.Ordinal) &&
            (!Edit.StartDate.HasValue || !Edit.EndDate.HasValue))
        {
            warnings.Add("Waterfall guidance: set both start and end dates for non-epic items.");
        }

        if (string.Equals(deliveryModel, DeliveryModelExtensions.Kanban, StringComparison.Ordinal))
        {
            var inProgressCount = await _repository.GetInProgressIssueCountForAssigneeAsync(currentIssue.ProjectId, Edit.Assignee, currentIssue.Id);
            if (string.Equals(Edit.Status, IssueStatusExtensions.InProgress, StringComparison.Ordinal))
            {
                inProgressCount++;
            }

            if (inProgressCount > DeliveryModelExtensions.KanbanWipWarningThreshold)
            {
                warnings.Add($"Kanban guidance: assignee WIP is {inProgressCount}, above recommended threshold {DeliveryModelExtensions.KanbanWipWarningThreshold}.");
            }
        }

        if ((string.Equals(deliveryModel, DeliveryModelExtensions.Scrum, StringComparison.Ordinal) ||
             string.Equals(deliveryModel, DeliveryModelExtensions.Kanban, StringComparison.Ordinal)) &&
            Edit.StoryPoints.HasValue &&
            Edit.StoryPoints.Value > 8)
        {
            warnings.Add($"{deliveryModel} guidance: consider splitting work items larger than 8 story points.");
        }

        return warnings;
    }

    private const long MaxAttachmentBytes = 10L * 1024 * 1024;
    private static readonly HashSet<string> AllowedAttachmentExtensions =
    [
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".svg",
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".txt"
    ];
}
