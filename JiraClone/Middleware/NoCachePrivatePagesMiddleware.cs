namespace JiraClone.Middleware;

public sealed class NoCachePrivatePagesMiddleware
{
    private readonly RequestDelegate _next;

    public NoCachePrivatePagesMiddleware(RequestDelegate next) => _next = next;

    public Task InvokeAsync(HttpContext context) =>
        NoCacheForApplicableRequests(context) ? RunWithNoCacheAsync(context) : _next(context);

    private static bool NoCacheForApplicableRequests(HttpContext context)
    {
        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
        {
            return false;
        }

        var p = context.Request.Path.Value ?? "";
        if (IsStaticAssetPath(p))
        {
            return false;
        }

        if (context.User.Identity is { IsAuthenticated: true })
        {
            return true;
        }

        return p.Equals("/login", StringComparison.OrdinalIgnoreCase)
            || p.Equals("/signup", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsStaticAssetPath(string p) =>
        p.StartsWith("/css/", StringComparison.OrdinalIgnoreCase) ||
        p.StartsWith("/js/", StringComparison.OrdinalIgnoreCase) ||
        p.StartsWith("/lib/", StringComparison.OrdinalIgnoreCase) ||
        p.StartsWith("/favicon", StringComparison.OrdinalIgnoreCase) ||
        p.StartsWith("/JiraClone.", StringComparison.OrdinalIgnoreCase) ||
        p.StartsWith("/_framework", StringComparison.OrdinalIgnoreCase) ||
        p.StartsWith("/_content", StringComparison.OrdinalIgnoreCase) ||
        p.StartsWith("/fonts/", StringComparison.OrdinalIgnoreCase);

    private async Task RunWithNoCacheAsync(HttpContext context)
    {
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers["Cache-Control"] = "no-store, no-cache, must-revalidate, max-age=0, private";
            if (!headers.ContainsKey("Pragma"))
            {
                headers["Pragma"] = "no-cache";
            }

            return Task.CompletedTask;
        });

        await _next(context);
    }
}
