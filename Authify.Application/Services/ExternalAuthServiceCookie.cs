using System.Security.Claims;
using Authify.Application.Data;
using Authify.Application.Interfaces;
using Authify.Core.Interfaces;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace Authify.Application.Services;

public class ExternalAuthServiceCookie<TUser> : IExternalAuthService
    where TUser : ApplicationUser, new()
{
    private readonly SignInManager<TUser> _signInManager;
    private readonly UserManager<TUser> _userManager;
    private readonly ITwoFactorClaimService _twoFactorClaimService;
    private readonly IOtpService<TUser> _otpService;
    private readonly IRegistrationPolicy? _registrationPolicy;
    private readonly IUserAccountService? _userAccountService;

    public ExternalAuthServiceCookie(
        SignInManager<TUser> signInManager,
        UserManager<TUser> userManager,
        ITwoFactorClaimService twoFactorClaimService,
        IOtpService<TUser> otpService,
        IRegistrationPolicy? registrationPolicy = null,
        IUserAccountService? userAccountService = null)
    {
        _registrationPolicy = registrationPolicy;
        _userAccountService = userAccountService;
        _signInManager = signInManager;
        _userManager = userManager;
        _twoFactorClaimService = twoFactorClaimService;
        _otpService = otpService;
    }

    public AuthenticationProperties GetAuthProperties(string provider, string redirectUrl, string? userId = null)
    {
        var props = _signInManager.ConfigureExternalAuthenticationProperties(provider, redirectUrl);

        if (!string.IsNullOrEmpty(userId))
        {
            props.Items["LoginProviderUserId"] = userId;
        }

        return props;
    }

    public string GetRedirectUrl(string provider, string? returnUrl, string mode)
    {
        var fallback = mode == "connect" ? "/security-settings" : "/";
        var safeReturnUrl = ExternalAuthHelpers.SanitizeReturnUrl(returnUrl, fallback);
        return $"/auth/externallogin-callback?returnUrl={Uri.EscapeDataString(safeReturnUrl)}&mode={Uri.EscapeDataString(mode)}";
    }

    public async Task<IActionResult> HandleExternalCallbackAsync(string? returnUrl, string mode, string? remoteError)
    {
        var defaultReturn = mode == "connect" ? "/security-settings" : "/";
        var safeReturnUrl = ExternalAuthHelpers.SanitizeReturnUrl(returnUrl, defaultReturn);
        var errorBase = mode == "connect" ? safeReturnUrl : "/login";

        if (!string.IsNullOrEmpty(remoteError))
            return new LocalRedirectResult(ExternalAuthHelpers.AppendQueryParam(errorBase, "error", "external_login_failed"));

        var info = await _signInManager.GetExternalLoginInfoAsync();
        if (info == null)
            return new LocalRedirectResult(ExternalAuthHelpers.AppendQueryParam(errorBase, "error", "external_login_info_null"));

        if (!ExternalAuthHelpers.IsExternalEmailVerified(info.Principal))
            return new LocalRedirectResult(ExternalAuthHelpers.AppendQueryParam(errorBase, "error", "email_not_verified"));

        var email = info.Principal.FindFirstValue(ClaimTypes.Email);
        if (string.IsNullOrWhiteSpace(email))
            return new LocalRedirectResult(ExternalAuthHelpers.AppendQueryParam(errorBase, "error", "email_claim_missing"));

        var fullName = ExternalAuthHelpers.ExtractFullName(info.Principal, email);

        // -------------------------------
        // CONNECT MODE  → nur verlinken
        // -------------------------------
        if (mode == "connect")
        {
            var redirectUrl =
                $"{safeReturnUrl}#provider={Uri.EscapeDataString(info.LoginProvider)}&key={Uri.EscapeDataString(info.ProviderKey)}&display={Uri.EscapeDataString(info.ProviderDisplayName ?? info.LoginProvider)}";

            return new LocalRedirectResult(redirectUrl);
        }

        // -------------------------------
        // LOGIN MODE → Wenn Login existiert
        // -------------------------------
        var existingLoginUser = await _userManager.FindByLoginAsync(info.LoginProvider, info.ProviderKey);
        if (existingLoginUser != null)
        {
            if (await ExternalAuthHelpers.IsUserDeactivatedAsync(_userAccountService, existingLoginUser.Id))
                return new LocalRedirectResult("/login?error=account_deactivated");

            var pref = await _twoFactorClaimService.GetPreferredAsync(existingLoginUser.Id);
            if (pref.Success && pref.Data != null)
            {
                var method = pref.Data.Method;
                try
                {
                    await _otpService.GenerateAndSendOtpAsync(existingLoginUser, method);
                }
                catch (Exception)
                {
                    return new LocalRedirectResult("/login?error=otp_send_failed");
                }

                var token = _otpService.GenerateToken(existingLoginUser.Email!, false, method);
                return new LocalRedirectResult($"/twofactor?token={Uri.EscapeDataString(token)}");
            }

            var signInResult = await _signInManager.ExternalLoginSignInAsync(
                info.LoginProvider,
                info.ProviderKey,
                isPersistent: false);

            if (!signInResult.Succeeded)
                return new LocalRedirectResult("/login?error=external_login_failed");

            return new LocalRedirectResult(safeReturnUrl);
        }

        // -------------------------------
        // REGISTRATION MODE → Account anlegen oder sicher verknüpfen
        // -------------------------------
        var existingUser = await _userManager.FindByEmailAsync(email);

        if (existingUser == null)
        {
            // Closed registration: only existing accounts may link an external login (invitation, admin, LDAP create accounts).
            if (_registrationPolicy != null && !await _registrationPolicy.IsSelfRegistrationOpenAsync())
                return new LocalRedirectResult("/login?error=registration_closed");

            existingUser = new TUser
            {
                Email = email,
                UserName = email,
                FullName = fullName,
                EmailConfirmed = true
            };

            var create = await _userManager.CreateAsync(existingUser);
            if (!create.Succeeded)
                return new LocalRedirectResult("/login?error=account_creation_failed");
        }
        else
        {
            if (await ExternalAuthHelpers.IsUserDeactivatedAsync(_userAccountService, existingUser.Id))
                return new LocalRedirectResult("/login?error=account_deactivated");

            if (!await ExternalAuthHelpers.PrepareExistingUserForExternalLinkAsync(_userManager, existingUser, fullName))
                return new LocalRedirectResult("/login?error=account_link_failed");
        }

        var add = await _userManager.AddLoginAsync(existingUser, info);
        if (!add.Succeeded)
            return new LocalRedirectResult("/login?error=add_login_failed");

        var prefNew = await _twoFactorClaimService.GetPreferredAsync(existingUser.Id);
        if (prefNew.Success && prefNew.Data != null)
        {
            var method = prefNew.Data.Method;
            try
            {
                await _otpService.GenerateAndSendOtpAsync(existingUser, method);
            }
            catch (Exception)
            {
                return new LocalRedirectResult("/login?error=otp_send_failed");
            }

            var token = _otpService.GenerateToken(existingUser.Email!, false, method);
            return new LocalRedirectResult($"/twofactor?token={Uri.EscapeDataString(token)}");
        }

        await _signInManager.SignInAsync(existingUser, false);
        return new LocalRedirectResult(safeReturnUrl);
    }
}
