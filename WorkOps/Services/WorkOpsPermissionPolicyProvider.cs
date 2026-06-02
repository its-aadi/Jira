using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using WorkOps.Models;

namespace WorkOps.Services;

/// <summary>Builds authorization policies for <c>Perm.{permissionCode}</c> from JWT <c>perm</c> claims (no static policy registration required).</summary>
public sealed class WorkOpsPermissionPolicyProvider : IAuthorizationPolicyProvider
{
    private readonly DefaultAuthorizationPolicyProvider _fallback;

    public WorkOpsPermissionPolicyProvider(IOptions<AuthorizationOptions> options)
    {
        _fallback = new DefaultAuthorizationPolicyProvider(options);
    }

    public Task<AuthorizationPolicy> GetDefaultPolicyAsync() =>
        _fallback.GetDefaultPolicyAsync();

    public Task<AuthorizationPolicy?> GetFallbackPolicyAsync() =>
        _fallback.GetFallbackPolicyAsync();

    public Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        if (!string.IsNullOrEmpty(policyName) &&
            policyName.StartsWith(WorkOpsAuthPolicies.Prefix, StringComparison.Ordinal)
            && policyName.Length > WorkOpsAuthPolicies.Prefix.Length)
        {
            var code = policyName[WorkOpsAuthPolicies.Prefix.Length..];
            if (code.Length > 0)
            {
                var policy = new AuthorizationPolicyBuilder()
                    .RequireAuthenticatedUser()
                    .RequireAssertion(context =>
                    {
                        if (context.User.IsAdmin())
                        {
                            return string.Equals(code, PermissionCodes.UsersManage, StringComparison.Ordinal)
                                || string.Equals(code, PermissionCodes.ReportsView, StringComparison.Ordinal);
                        }

                        return context.User.HasClaim(PermissionClaimTypes.Permission, code);
                    })
                    .Build();

                return Task.FromResult<AuthorizationPolicy?>(policy);
            }
        }

        return _fallback.GetPolicyAsync(policyName);
    }
}
