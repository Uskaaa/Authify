using System.Security.Claims;
using Authify.Application.Data;
using Authify.Core.Interfaces;
using Microsoft.AspNetCore.Identity;

namespace Authify.Application.Services;

/// <summary>
/// Shared validation, URL sanitization, and account-linking security helpers for external OAuth flows.
/// </summary>
public static class ExternalAuthHelpers
{
    public static bool IsLocalUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return false;

        if (url.IndexOfAny(['\r', '\n', '\0']) >= 0)
            return false;

        if (url[0] != '/')
            return false;

        if (url.Length >= 2 && (url[1] == '/' || url[1] == '\\'))
            return false;

        return true;
    }

    public static string SanitizeReturnUrl(string? returnUrl, string fallback = "/")
        => IsLocalUrl(returnUrl) ? returnUrl! : fallback;

    public static string AppendQueryParam(string localUrl, string key, string value)
    {
        var hashIndex = localUrl.IndexOf('#');
        var baseUrl = hashIndex >= 0 ? localUrl[..hashIndex] : localUrl;
        var separator = baseUrl.Contains('?') ? '&' : '?';
        return $"{baseUrl}{separator}{Uri.EscapeDataString(key)}={Uri.EscapeDataString(value)}";
    }

    public static bool IsExternalEmailVerified(ClaimsPrincipal principal)
    {
        var claim = principal.FindFirstValue("email_verified");
        if (string.IsNullOrWhiteSpace(claim))
            return true;

        return string.Equals(claim, "true", StringComparison.OrdinalIgnoreCase);
    }

    public static string ExtractFullName(ClaimsPrincipal principal, string email)
    {
        var fullName = principal.FindFirstValue(ClaimTypes.Name);
        if (!string.IsNullOrWhiteSpace(fullName))
            return fullName;

        var givenName = principal.FindFirstValue(ClaimTypes.GivenName);
        var surname = principal.FindFirstValue(ClaimTypes.Surname);
        var combined = $"{givenName} {surname}".Trim();
        return string.IsNullOrWhiteSpace(combined) ? email.Split('@')[0] : combined;
    }

    public static async Task<bool> IsUserDeactivatedAsync(IUserAccountService? userAccountService, string userId)
    {
        if (userAccountService == null)
            return false;

        var deactivation = await userAccountService.GetDeactivationStatusAsync(userId);
        return deactivation.Data != null && deactivation.Data.IsDeactivated;
    }

    /// <summary>
    /// Prevents pre-account takeover when linking a verified external OAuth login to an unconfirmed
    /// email-registered account: removes any unverified password, rotates the security stamp,
    /// refreshes the display name from the OAuth profile, and marks the email as confirmed.
    /// </summary>
    public static async Task<bool> PrepareExistingUserForExternalLinkAsync<TUser>(
        UserManager<TUser> userManager,
        TUser existingUser,
        string fullName)
        where TUser : ApplicationUser
    {
        if (await userManager.IsEmailConfirmedAsync(existingUser))
            return true;

        if (await userManager.HasPasswordAsync(existingUser))
        {
            var removePwdRes = await userManager.RemovePasswordAsync(existingUser);
            if (!removePwdRes.Succeeded)
                return false;
        }

        var stampRes = await userManager.UpdateSecurityStampAsync(existingUser);
        if (!stampRes.Succeeded)
            return false;

        existingUser.FullName = fullName;
        existingUser.EmailConfirmed = true;

        var updateRes = await userManager.UpdateAsync(existingUser);
        return updateRes.Succeeded;
    }
}
