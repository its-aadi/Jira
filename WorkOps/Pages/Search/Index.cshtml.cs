using System.Security.Claims;
using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;

namespace WorkOps.Pages.Search;

public class IndexModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public IndexModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    [BindProperty(SupportsGet = true)]
    public string? Query { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? ProjectId { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Status { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? IssueType { get; set; }

    [BindProperty(SupportsGet = true)]
    public int PageNumber { get; set; } = 1;

    [BindProperty(SupportsGet = true)]
    public string Sort { get; set; } = "updated";

    [BindProperty(SupportsGet = true)]
    public string SortDir { get; set; } = "desc";

    public int PageSize { get; } = 10;

    public int TotalCount { get; private set; }

    public int TotalPages => Math.Max(1, (int)Math.Ceiling(TotalCount / (double)PageSize));

    public IReadOnlyList<GlobalSearchResult> Results { get; private set; } = [];

    public IReadOnlyList<ProjectSummary> Projects { get; private set; } = [];

    public IReadOnlyList<string> StatusOptions { get; private set; } = IssueStatusExtensions.AllTokens;

    public IReadOnlyList<string> TypeOptions => IssueTypeExtensions.AllTokens;

    public bool ShouldRunSearch =>
        Request.Query.ContainsKey("PageNumber")
        || !string.IsNullOrWhiteSpace(Query)
        || EffectiveProjectId is not null
        || !string.IsNullOrWhiteSpace(Status)
        || !string.IsNullOrWhiteSpace(IssueType);

    public int? EffectiveProjectId => ProjectId is > 0 ? ProjectId : null;

    public async Task<IActionResult> OnGetAsync()
    {
        ViewData["LeftNav"] = "search";
        Projects = await _repository.GetProjectsListAsync();

        if (!ShouldRunSearch)
        {
            return Page();
        }

        if (!TryGetActorUserId(out var userId))
        {
            return RedirectToPage("/Auth/Login", new { returnUrl = $"{Request.Path}{Request.QueryString}" });
        }

        if (PageNumber < 1)
        {
            return RedirectToPage(BuildRouteValues(1));
        }

        var paged = await _repository.SearchIssuesPageAsync(
            userId, Query, EffectiveProjectId, Status, IssueType, PageNumber, PageSize, Sort, SortDir);
        TotalCount = paged.TotalCount;
        Results = paged.Items;

        if (PageNumber > TotalPages)
        {
            return RedirectToPage(BuildRouteValues(TotalPages));
        }

        return Page();
    }

    public string FormatStatus(string status) => IssueStatusExtensions.ToLabel(status);

    public string SortDirectionFor(string column) =>
        string.Equals(Sort, column, StringComparison.OrdinalIgnoreCase)
        && string.Equals(SortDir, "asc", StringComparison.OrdinalIgnoreCase)
            ? "desc"
            : "asc";

    public bool IsSorted(string column, string direction) =>
        string.Equals(Sort, column, StringComparison.OrdinalIgnoreCase)
        && string.Equals(SortDir, direction, StringComparison.OrdinalIgnoreCase);

    public RouteValueDictionary BuildRouteValues(int? pageNumber = null, string? sort = null, string? sortDir = null) =>
        new()
        {
            ["Query"] = Query,
            ["ProjectId"] = EffectiveProjectId,
            ["Status"] = Status,
            ["IssueType"] = IssueType,
            ["PageNumber"] = pageNumber ?? PageNumber,
            ["Sort"] = sort ?? Sort,
            ["SortDir"] = sortDir ?? SortDir
        };

    private bool TryGetActorUserId(out int userId)
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return int.TryParse(raw, out userId) && userId > 0;
    }
}
