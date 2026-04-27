using Microsoft.AspNetCore.Http;

namespace JiraClone.Services;

public static class AuthCookies
{
    public const string Access = "JiraAuth";
    public const string Refresh = "JiraRefresh";
    public const string Session = "JiraSession";

    public const string Remember = "JiraRemember";

    public static bool IsRememberMeFromRequest(HttpRequest request) =>
        request.Cookies.TryGetValue(Remember, out var v) && v == "1";
}
