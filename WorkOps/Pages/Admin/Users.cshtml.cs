using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Admin;

[Authorize(Policy = WorkOpsAuthPolicies.UsersManage)]
public class UsersModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public UsersModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    [BindProperty(SupportsGet = true)]
    public int PageNumber { get; set; } = 1;

    public int PageSize { get; } = 10;
    public int TotalCount { get; private set; }
    public int TotalPages => Math.Max(1, (int)Math.Ceiling(TotalCount / (double)PageSize));
    public IReadOnlyList<UserListItem> Users { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        ViewData["LeftNav"] = "adminUsers";
        if (PageNumber < 1)
        {
            return RedirectToPage(new { pageNumber = 1 });
        }

        var paged = await _repository.GetUsersPageAsync(PageNumber, PageSize);
        TotalCount = paged.TotalCount;
        Users = paged.Items;

        if (PageNumber > TotalPages)
        {
            return RedirectToPage(new { pageNumber = TotalPages });
        }

        return Page();
    }
}
