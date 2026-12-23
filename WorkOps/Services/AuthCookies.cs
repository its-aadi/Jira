using Microsoft.AspNetCore.Http;

namespace WorkOps.Services;

public static class AuthCookies
{
    public const string Access = "WorkOpsAuth";
    public const string Refresh = "WorkOpsRefresh";
    public const string Session = "WorkOpsSession";

    public const string Remember = "WorkOpsRemember";

    /// <summary>Business Admin org-context switch (impersonation scope).</summary>
    public const string OrgContext = "WorkOps.OrgContext";

    public static bool IsRememberMeFromRequest(HttpRequest request) =>
        request.Cookies.TryGetValue(Remember, out var v) && v == "1";
}
