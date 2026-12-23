using WorkOps.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Services;

public static class OrgFeatureAccess
{
    public static async Task<bool> HasFeatureAsync(
        this IWorkOpsRepository repository,
        HttpContext httpContext,
        string featureCode)
    {
        var user = httpContext.User;
        if (user.Identity?.IsAuthenticated != true)
        {
            return false;
        }

        // Platform Business Admin is not gated by tenant features.
        if (user.IsPlatformOnly(httpContext.Request))
        {
            return true;
        }

        var orgId = user.GetScopedOrgId(httpContext.Request);
        if (orgId is null)
        {
            return false;
        }

        return await repository.OrganizationHasFeatureAsync(orgId.Value, featureCode);
    }

    public static async Task<IActionResult?> ForbidUnlessFeatureAsync(
        this IWorkOpsRepository repository,
        PageModel page,
        string featureCode)
    {
        if (await repository.HasFeatureAsync(page.HttpContext, featureCode))
        {
            return null;
        }

        var featureName = featureCode;
        var catalog = await repository.GetAppFeaturesAsync();
        var feature = catalog.FirstOrDefault(f =>
            string.Equals(f.Code, featureCode, StringComparison.OrdinalIgnoreCase));
        if (feature is not null && !string.IsNullOrWhiteSpace(feature.Name))
        {
            featureName = feature.Name;
        }

        var recommended = await repository.GetRecommendedPlanForFeatureAsync(featureCode);
        if (recommended is not null)
        {
            page.TempData.SetError(
                $"Your organization's subscription plan does not include {featureName}. Upgrade to {recommended.Name} to unlock it.");
        }
        else
        {
            page.TempData.SetError(
                $"Your organization's subscription plan does not include {featureName}.");
        }

        return page.RedirectToPage("/Dashboard");
    }
}
