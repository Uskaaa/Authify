using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Authify.Application.Data;
using Authify.Core.Interfaces;
using Authify.Core.Models;
using Authify.Core.Models.Enums;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Caching.Memory;

namespace Authify.Application.Services;

public class OtpService<TUser> : IOtpService<TUser>
    where TUser : ApplicationUser
{
    private readonly IMemoryCache _memoryCache;
    private readonly IDictionary<TwoFactorMethod, ITwoFactorHandler<TUser>> _handlers;
    private readonly TimeSpan _otpExpiration = TimeSpan.FromMinutes(5);
    private readonly ITimeLimitedDataProtector _tokenProtector;
    private readonly UserManager<TUser> _userManager;
    private const int MaxOtpAttempts = 5;

    public OtpService(IMemoryCache memoryCache, IEmailSender emailSender, ISmsSender smsSender,
        IDataProtectionProvider dataProtectionProvider, UserManager<TUser> userManager)
    {
        _memoryCache = memoryCache;
        _tokenProtector = dataProtectionProvider.CreateProtector("otp-auth").ToTimeLimitedDataProtector();
        _userManager = userManager;

        // Handler Dictionary initialisieren
        _handlers = new Dictionary<TwoFactorMethod, ITwoFactorHandler<TUser>>
        {
            { TwoFactorMethod.Email, new EmailTwoFactorHandler<TUser>(emailSender) },
            { TwoFactorMethod.Sms, new SmsTwoFactorHandler<TUser>(smsSender) }
        };
    }

    public async Task GenerateAndSendOtpAsync(TUser user, TwoFactorMethod method)
    {
        // Authenticator-app codes are generated client-side from the shared secret already on
        // the user's device — there is nothing for the server to generate or send here.
        if (method == TwoFactorMethod.Totp) return;

        var otp = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
        _memoryCache.Set($"otp_{user.Id}_{method}", otp, _otpExpiration);
        _memoryCache.Remove($"otp_attempts_{user.Id}_{method}");

        if (_handlers.TryGetValue(method, out var handler))
        {
            await handler.SendOtpAsync(user, otp);
        }
        else
        {
            throw new NotSupportedException($"TwoFactor method {method} is not supported.");
        }
    }

    public async Task<bool> ValidateOtpAsync(TUser user, TwoFactorMethod method, string otpCode)
    {
        if (string.IsNullOrWhiteSpace(otpCode))
            return false;

        var attemptsKey = $"otp_attempts_{user.Id}_{method}";
        var attempts = _memoryCache.Get<int>(attemptsKey);
        if (attempts >= MaxOtpAttempts)
            return false;

        if (method == TwoFactorMethod.Totp)
        {
            var normalizedCode = otpCode.Replace(" ", string.Empty).Replace("-", string.Empty);
            var replayKey = $"totp_used_{user.Id}_{normalizedCode}";
            if (_memoryCache.TryGetValue(replayKey, out _))
                return false;

            var validTotp = await _userManager.VerifyTwoFactorTokenAsync(
                user, _userManager.Options.Tokens.AuthenticatorTokenProvider, normalizedCode);
            if (validTotp)
            {
                _memoryCache.Set(replayKey, true, TimeSpan.FromMinutes(2));
                _memoryCache.Remove(attemptsKey);
                return true;
            }

            IncrementFailure(attemptsKey, attempts);
            return false;
        }

        var otpKey = $"otp_{user.Id}_{method}";
        if (_memoryCache.TryGetValue(otpKey, out string? cachedOtp) && !string.IsNullOrEmpty(cachedOtp))
        {
            var expectedBytes = Encoding.UTF8.GetBytes(cachedOtp);
            var actualBytes = Encoding.UTF8.GetBytes(otpCode.Trim());
            if (expectedBytes.Length == actualBytes.Length && CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes))
            {
                _memoryCache.Remove(otpKey);
                _memoryCache.Remove(attemptsKey);
                return true;
            }

            if (IncrementFailure(attemptsKey, attempts) >= MaxOtpAttempts)
                _memoryCache.Remove(otpKey);
        }

        return false;
    }

    private int IncrementFailure(string attemptsKey, int currentAttempts)
    {
        var next = currentAttempts + 1;
        _memoryCache.Set(attemptsKey, next, _otpExpiration);
        return next;
    }

    // Methode zur Tokenverschlüsselung (zeitbegrenzt + Einmal-Nonce)
    public string GenerateToken(string email, bool rememberMe, TwoFactorMethod method)
    {
        var nonce = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        _memoryCache.Set($"otp_nonce_{nonce}", true, _otpExpiration);

        var otpPayload = new OtpPayload
        {
            Email = email,
            RememberMe = rememberMe,
            Method = method,
            Nonce = nonce
        };
        var payload = JsonSerializer.Serialize(otpPayload);
        return _tokenProtector.Protect(payload, _otpExpiration);
    }

    // Methode zur Entschlüsselung eines Tokens
    public (string email, bool rememberMe, TwoFactorMethod method) ValidateToken(string token)
    {
        var payload = UnprotectPayload(token);
        if (string.IsNullOrEmpty(payload.Nonce) || !_memoryCache.TryGetValue($"otp_nonce_{payload.Nonce}", out _))
            throw new CryptographicException("OTP token has expired or already been used.");

        return (payload.Email, payload.RememberMe, payload.Method);
    }

    public void ConsumeToken(string token)
    {
        try
        {
            var payload = UnprotectPayload(token);
            if (!string.IsNullOrEmpty(payload.Nonce))
                _memoryCache.Remove($"otp_nonce_{payload.Nonce}");
        }
        catch (Exception)
        {
            // Ignore malformed/expired token on consume
        }
    }

    private OtpPayload UnprotectPayload(string token)
    {
        var decryptedData = _tokenProtector.Unprotect(token);
        return JsonSerializer.Deserialize<OtpPayload>(decryptedData)
            ?? throw new CryptographicException("Invalid OTP token payload.");
    }
}