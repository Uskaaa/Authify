using System.Security.Claims;
using Authify.Application.Data;
using Authify.Application.Interfaces;
using Authify.Core.Interfaces;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace Authify.Application.Services;

public class ExternalAuthServiceJwt<TUser> : IExternalAuthService
    where TUser : ApplicationUser, new()
{
    private readonly SignInManager<TUser> _signInManager;
    private readonly UserManager<TUser> _userManager;
    private readonly IJwtTokenService _jwtTokenService;
    private readonly IOtpService<TUser> _otpService;
    private readonly ITwoFactorClaimService _twoFactorClaimService;
    private readonly IAuthifyDbContext _context;
    private readonly IRegistrationPolicy? _registrationPolicy;
    private readonly IUserAccountService? _userAccountService;

    public ExternalAuthServiceJwt(
        SignInManager<TUser> signInManager,
        UserManager<TUser> userManager,
        IJwtTokenService jwtTokenService,
        IOtpService<TUser> otpService,
        ITwoFactorClaimService twoFactorClaimService,
        IAuthifyDbContext context,
        IRegistrationPolicy? registrationPolicy = null,
        IUserAccountService? userAccountService = null)
    {
        _registrationPolicy = registrationPolicy;
        _userAccountService = userAccountService;
        _signInManager = signInManager;
        _userManager = userManager;
        _jwtTokenService = jwtTokenService;
        _otpService = otpService;
        _twoFactorClaimService = twoFactorClaimService;
        _context = context;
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

        // ================================================
        // MODE: CONNECT  →  KEIN USER DARF ERSTELLT WERDEN
        // ================================================
        if (mode == "connect")
        {
            if (!ExternalAuthHelpers.IsExternalEmailVerified(info.Principal))
                return new LocalRedirectResult(ExternalAuthHelpers.AppendQueryParam(safeReturnUrl, "error", "email_not_verified"));

            string? userId = null;
            if (info.AuthenticationProperties?.Items.TryGetValue("LoginProviderUserId", out var id) == true)
            {
                userId = id;
            }

            if (string.IsNullOrEmpty(userId))
                return new LocalRedirectResult(ExternalAuthHelpers.AppendQueryParam(safeReturnUrl, "error", "user_context_lost"));

            var currentUser = await _userManager.FindByIdAsync(userId);
            if (currentUser == null)
                return new LocalRedirectResult(ExternalAuthHelpers.AppendQueryParam(safeReturnUrl, "error", "user_not_found"));

            var externalEmail = info.Principal.FindFirstValue(ClaimTypes.Email);

            if (string.IsNullOrWhiteSpace(externalEmail))
                return new LocalRedirectResult(ExternalAuthHelpers.AppendQueryParam(safeReturnUrl, "error", "external_email_missing"));

            if (!string.Equals(currentUser.Email, externalEmail, StringComparison.OrdinalIgnoreCase))
                return new LocalRedirectResult(ExternalAuthHelpers.AppendQueryParam(safeReturnUrl, "error", "email_mismatch"));

            var addLoginRes = await _userManager.AddLoginAsync(currentUser, info);
            if (!addLoginRes.Succeeded)
            {
                if (addLoginRes.Errors.Any(e => e.Code == "LoginAlreadyAssociated"))
                    return new LocalRedirectResult(ExternalAuthHelpers.AppendQueryParam(safeReturnUrl, "error", "provider_already_linked"));

                return new LocalRedirectResult(ExternalAuthHelpers.AppendQueryParam(safeReturnUrl, "error", "provider_link_failed"));
            }

            var redirectUrl = ExternalAuthHelpers.AppendQueryParam(safeReturnUrl, "provider", info.LoginProvider);
            redirectUrl = ExternalAuthHelpers.AppendQueryParam(redirectUrl, "key", info.ProviderKey);
            redirectUrl = ExternalAuthHelpers.AppendQueryParam(redirectUrl, "display", info.ProviderDisplayName ?? info.LoginProvider);
            return new LocalRedirectResult(redirectUrl);
        }

        // ==========================================================
        // NORMALER LOGIN / REGISTER FLOW (NICHT CONNECT)
        // ==========================================================
        var user = await _userManager.FindByLoginAsync(info.LoginProvider, info.ProviderKey);
        if (user != null)
        {
            if (await ExternalAuthHelpers.IsUserDeactivatedAsync(_userAccountService, user.Id))
                return new LocalRedirectResult("/login?error=account_deactivated");
        }
        else
        {
            var (resolvedUser, linkError) = await CreateOrLinkUserAsync(info);
            if (resolvedUser == null)
                return new LocalRedirectResult(ExternalAuthHelpers.AppendQueryParam("/login", "error", linkError ?? "external_login_failed"));

            user = resolvedUser;
        }

        // ======================
        // 2FA
        // ======================
        var preferredResult = await _twoFactorClaimService.GetPreferredAsync(user.Id);
        if (preferredResult.Success && preferredResult.Data != null)
        {
            var method = preferredResult.Data.Method;

            try
            {
                await _otpService.GenerateAndSendOtpAsync(user, method);
            }
            catch (Exception)
            {
                return new LocalRedirectResult("/login?error=otp_send_failed");
            }
            var otpToken = _otpService.GenerateToken(user.Email!, rememberMe: true, method);

            return new LocalRedirectResult($"/otp?token={Uri.EscapeDataString(otpToken)}");
        }

        // ======================
        // TOKEN GENERIEREN
        // ======================
        var jwt = await _jwtTokenService.GenerateTokenAsync(user.Id);

        var refresh =
            _jwtTokenService.GenerateRefreshToken(
                user.Id,
                deviceName: "WebApp",
                ipAddress: "unknown",
                rememberMe: true);

        await _context.RefreshTokens.AddAsync(refresh);
        await _context.SaveChangesAsync();

        var redirectUrlFull =
            $"{safeReturnUrl}#access={Uri.EscapeDataString(jwt)}&refresh={Uri.EscapeDataString(refresh.Token)}&remember=true";

        return new LocalRedirectResult(redirectUrlFull);
    }

    // =======================================================
    //    User ERSTELLEN oder EXISTIERENDEN VERKNÜPFEN
    //    (ABER NUR für login/register; NICHT für connect!)
    // =======================================================
    private async Task<(TUser? User, string? ErrorCode)> CreateOrLinkUserAsync(ExternalLoginInfo info)
    {
        var email = info.Principal.FindFirstValue(ClaimTypes.Email);
        if (string.IsNullOrWhiteSpace(email))
            return (null, "email_claim_missing");

        if (!ExternalAuthHelpers.IsExternalEmailVerified(info.Principal))
            return (null, "email_not_verified");

        var fullName = ExternalAuthHelpers.ExtractFullName(info.Principal, email);

        var existingUser = await _userManager.FindByEmailAsync(email);
        if (existingUser == null)
        {
            // Closed registration: no new account from an external login.
            if (_registrationPolicy != null && !await _registrationPolicy.IsSelfRegistrationOpenAsync())
                return (null, "registration_closed");

            existingUser = new TUser
            {
                UserName = email,
                FullName = fullName,
                Email = email,
                EmailConfirmed = true
            };

            var createRes = await _userManager.CreateAsync(existingUser);
            if (!createRes.Succeeded)
                return (null, "account_creation_failed");
        }
        else
        {
            if (await ExternalAuthHelpers.IsUserDeactivatedAsync(_userAccountService, existingUser.Id))
                return (null, "account_deactivated");

            if (!await ExternalAuthHelpers.PrepareExistingUserForExternalLinkAsync(_userManager, existingUser, fullName))
                return (null, "account_link_failed");
        }

        var addLoginRes = await _userManager.AddLoginAsync(existingUser, info);
        if (!addLoginRes.Succeeded)
            return (null, "add_login_failed");

        return (existingUser, null);
    }
}
