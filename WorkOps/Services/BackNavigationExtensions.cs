using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace WorkOps.Services;

public static class BackNavigationExtensions
{
    public static string StorageKeyForProject(int projectId) => $"ProjectBack_{projectId}";

    public static string ResolveForProject(PageModel page, int projectId) =>
        Resolve(
            page.Request,
            page.TempData,
            page.Url.Page("/Projects/Details", new { id = projectId }) ?? "/",
            StorageKeyForProject(projectId));

    public static string Resolve(
        HttpRequest request,
        ITempDataDictionary tempData,
        string fallbackUrl,
        string storageKey)
    {
        var appBase = $"{request.Scheme}://{request.Host}{request.PathBase}";

        var fromReferer = TryGetInAppRefererIfDifferentPage(request, appBase);
        if (fromReferer is not null)
        {
            tempData[storageKey] = fromReferer;
            return fromReferer;
        }

        if (tempData.Peek(storageKey) is string { Length: > 0 } stored && IsInAppUrl(stored, appBase))
        {
            tempData.Keep(storageKey);
            return stored;
        }

        return fallbackUrl;
    }

    private static string? TryGetInAppRefererIfDifferentPage(HttpRequest request, string appBase)
    {
        var h = request.Headers.Referer.ToString();
        if (string.IsNullOrEmpty(h) || !Uri.TryCreate(h, UriKind.Absolute, out var u))
        {
            return null;
        }

        if (u.Scheme is not "http" and not "https" || !h.StartsWith(appBase, StringComparison.OrdinalIgnoreCase) || h.Length <= appBase.Length)
        {
            return null;
        }

        if (h[appBase.Length] is not ('/' or '?'))
        {
            return null;
        }

        var thisPath = (request.PathBase + request.Path).ToString();
        if (string.Equals(u.AbsolutePath, thisPath, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return h;
    }

    private static bool IsInAppUrl(string url, string appBase) =>
        url.Length > 0 && url.StartsWith(appBase, StringComparison.OrdinalIgnoreCase);
}
