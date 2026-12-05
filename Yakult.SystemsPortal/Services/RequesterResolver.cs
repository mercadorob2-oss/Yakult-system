using System.Security.Claims;
using Yakult.SystemsPortal.Models;
using Yakult.SystemsPortal.Repositories;

namespace Yakult.SystemsPortal.Services;

/// <summary>
/// Works out who is submitting a request form. An employee comes from the account's EmployeeId
/// claim. A normal Active Directory account only carries a name, so it is returned as an AD
/// requester that picks company, department and branch on the form (and is pre-selected when the
/// account's email matches exactly one employee).
/// </summary>
public interface IRequesterResolver
{
    Task<AssetRequester?> ResolveAsync(ClaimsPrincipal user);
}

public sealed class RequesterResolver : IRequesterResolver
{
    private readonly IAssetRequestRepository _assets;
    private readonly IHelpItRepository _helpIt;

    public RequesterResolver(IAssetRequestRepository assets, IHelpItRepository helpIt)
    {
        _assets = assets;
        _helpIt = helpIt;
    }

    public async Task<AssetRequester?> ResolveAsync(ClaimsPrincipal user)
    {
        if (user.Identity?.IsAuthenticated != true) return null;
        if (user.HasClaim("IsDepartmentAccount", "true")) return null;

        if (int.TryParse(user.FindFirstValue("EmployeeId"), out var empId) && empId > 0)
            return await _assets.GetEmployeeAsync(empId);

        if (!user.HasClaim("AuthenticationSource", "ActiveDirectory")) return null;

        var account = user.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(account)) return null;

        var email = user.FindFirstValue("AdEmail") ?? user.FindFirstValue(ClaimTypes.Email);
        var name = user.FindFirstValue("AdDisplayName");
        if (string.IsNullOrWhiteSpace(name)) name = user.Identity?.Name;
        if (string.IsNullOrWhiteSpace(name)) return null;

        var requester = new AssetRequester
        {
            Name = name!.Trim(),
            IsAdAccount = true,
            AdAccount = account,
            Email = string.IsNullOrWhiteSpace(email) ? null : email.Trim()
        };

        // Pre-select the organization when the email matches exactly one employee.
        if (requester.Email != null)
        {
            var match = await _helpIt.FindUniqueEmployeeOrganizationByEmailAsync(requester.Email);
            if (match != null)
            {
                requester.CompanyId = match.CompanyId;
                requester.CompanyName = match.CompanyName;
                requester.DepartmentId = match.DepartmentId;
                requester.DepartmentName = match.DepartmentName;
                requester.BranchId = match.BranchId;
                requester.BranchName = match.BranchName;
            }
        }

        return requester;
    }
}
