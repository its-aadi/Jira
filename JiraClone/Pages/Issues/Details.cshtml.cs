using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using JiraClone.Models;
using JiraClone.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JiraClone.Pages.Issues;

public class DetailsModel : PageModel
{
    private readonly IJiraRepository _repository;

    public DetailsModel(IJiraRepository repository)
    {
        _repository = repository;
    }

    public IssueDetails? Issue { get; private set; }

    [BindProperty]
    public CommentInput Comment { get; set; } = new();

    [BindProperty]
    public IssueEditInput Edit { get; set; } = new();

    public IReadOnlyList<string> Statuses => IssueStatusExtensions.AllTokens;

    public IReadOnlyList<string> IssueTypes => IssueTypeExtensions.AllTokens;

    public IReadOnlyList<string> Priorities => IssuePriorityExtensions.AllTokens;

    /// <summary>Display name of the signed-in user (for comment author read-only UI).</summary>
    public string? CommentAuthorDisplay { get; private set; }

    /// <summary>Link target for the top “Back” control: previous in-app page when known, otherwise the project board.</summary>
    public string BackNavigationUrl { get; private set; } = string.Empty;

    private const string BackUrlTempDataPrefix = "IssueDetailsBack_";

    public async Task<IActionResult> OnGetAsync(int id) =>
        await LoadIssueOrNotFoundAsync(id, preserveEditFromBinding: false);

    public async Task<IActionResult> OnPostCommentAsync(int id)
    {
        RemovePrefixedModelState(nameof(Edit));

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

        if (!ModelState.IsValid)
        {
            return await LoadIssueOrNotFoundAsync(id, preserveEditFromBinding: false);
        }

        await _repository.AddCommentAsync(id, Comment);
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostEditAsync(int id)
    {
        RemovePrefixedModelState(nameof(Comment));

        var issueForReporter = await _repository.GetIssueAsync(id);
        if (issueForReporter is null)
        {
            return NotFound();
        }

        Edit.Reporter = issueForReporter.Reporter;

        if (!IssueTypeExtensions.AllTokens.Contains(Edit.IssueType, StringComparer.Ordinal))
        {
            ModelState.AddModelError($"{nameof(Edit)}.{nameof(Edit.IssueType)}", "Invalid issue type.");
        }

        if (!IssuePriorityExtensions.AllTokens.Contains(Edit.Priority, StringComparer.Ordinal))
        {
            ModelState.AddModelError($"{nameof(Edit)}.{nameof(Edit.Priority)}", "Invalid priority.");
        }

        if (!IssueStatusExtensions.AllTokens.Contains(Edit.Status, StringComparer.Ordinal))
        {
            ModelState.AddModelError($"{nameof(Edit)}.{nameof(Edit.Status)}", "Invalid status.");
        }

        if (!ModelState.IsValid)
        {
            return await LoadIssueOrNotFoundAsync(id, preserveEditFromBinding: true);
        }

        await _repository.UpdateIssueAsync(id, Edit);
        return RedirectToPage(new { id });
    }

    public string FormatStatus(string status) => IssueStatusExtensions.ToLabel(status);

    private async Task<IActionResult> LoadIssueOrNotFoundAsync(int id, bool preserveEditFromBinding)
    {
        Issue = await _repository.GetIssueAsync(id);
        if (Issue is null)
        {
            return NotFound();
        }

        var email = User.FindFirstValue(ClaimTypes.Email);
        CommentAuthorDisplay = string.IsNullOrEmpty(email)
            ? null
            : await _repository.GetUserDisplayNameByEmailAsync(email);

        if (!preserveEditFromBinding)
        {
            PopulateEditFromIssue();
        }

        SetBackNavigationTarget(id);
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
            StoryPoints = Issue.StoryPoints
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

    private void SetBackNavigationTarget(int id)
    {
        if (Issue is null)
        {
            return;
        }

        var boardUrl = Url.Page("/Index", new { projectId = Issue.ProjectId }) ?? "/";
        var key = BackUrlTempDataPrefix + id;
        var appBase = $"{Request.Scheme}://{Request.Host}{Request.PathBase}";

        var fromReferer = TryGetInAppRefererIfDifferentPage(appBase);
        if (fromReferer is not null)
        {
            BackNavigationUrl = fromReferer;
            TempData[key] = fromReferer;
            return;
        }

        if (TempData.Peek(key) is string { Length: > 0 } stored && IsInAppUrl(stored, appBase))
        {
            BackNavigationUrl = stored;
            TempData.Keep(key);
            return;
        }

        BackNavigationUrl = boardUrl;
    }

    private string? TryGetInAppRefererIfDifferentPage(string appBase)
    {
        var h = Request.Headers.Referer.ToString();
        if (string.IsNullOrEmpty(h) || !Uri.TryCreate(h, UriKind.Absolute, out var u))
        {
            return null;
        }

        if (u.Scheme is not "http" and not "https" || !h.StartsWith(appBase, StringComparison.OrdinalIgnoreCase) || h.Length <= appBase.Length)
        {
            return null;
        }

        if (h[appBase.Length] is not ( '/' or '?' ))
        {
            return null;
        }

        var thisPath = (Request.PathBase + Request.Path).ToString();
        if (string.Equals(u.AbsolutePath, thisPath, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return h;
    }

    private static bool IsInAppUrl(string url, string appBase) =>
        url.Length > 0 && url.StartsWith(appBase, StringComparison.OrdinalIgnoreCase);
}
