using Authify.Application.Data;
using Authify.Core.Common;
using Authify.Core.Extensions;
using Authify.Core.Interfaces;
using Authify.Core.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Authify.Application.Services;

public class UserService<TUser> : IUserService
    where TUser : ApplicationUser, new()
{
    private readonly UserManager<TUser> _userManager;
    private readonly IEmailSender _emailSender;
    private readonly InfrastructureOptions _infrastructureOptions;
    private readonly IEnumerable<IUserRegistrationHook> _registrationHooks;
    private readonly ILogger<UserService<TUser>> _logger;
    private readonly IRegistrationPolicy? _registrationPolicy;
    private readonly IAuthifyDbContext? _context;

    public UserService(UserManager<TUser> userManager, IEmailSender emailSender,
        InfrastructureOptions infrastructureOptions, IEnumerable<IUserRegistrationHook> registrationHooks, ILogger<UserService<TUser>> logger,
        IRegistrationPolicy? registrationPolicy = null,
        IAuthifyDbContext? context = null)
    {
        _registrationPolicy = registrationPolicy;
        _context = context;
        _userManager = userManager;
        _emailSender = emailSender;
        _infrastructureOptions = infrastructureOptions;
        _registrationHooks = registrationHooks;
        _logger = logger; 
    }

    public const string RegistrationClosed = "Registration is closed. Ask an administrator for an invitation.";

    private async Task<bool> IsSelfRegistrationOpenAsync() =>
        _registrationPolicy == null || await _registrationPolicy.IsSelfRegistrationOpenAsync();

    public async Task<OperationResult> RegisterAsync(RegisterRequest request)
    {
        if (!await IsSelfRegistrationOpenAsync())
            return OperationResult.Fail(RegistrationClosed);

        var user = new TUser
        {
            FullName = request.FullName,
            UserName = request.Email,
            Email = request.Email
        };

        var existingUser = await _userManager.FindByEmailAsync(user.Email);
        if (existingUser != null)
        {
            // A previous attempt may have failed at the mail step: let the user retry instead of locking the address.
            if (!await _userManager.IsEmailConfirmedAsync(existingUser) && await _userManager.CheckPasswordAsync(existingUser, request.Password))
                return await SendConfirmationEmailAsync(existingUser);
            return OperationResult.Fail("User already exists.");
        }

        var result = await _userManager.CreateAsync(user, request.Password);

        if (!result.Succeeded)
            return OperationResult.Fail(string.Join(", ", result.Errors.Select(e => e.Description)));
        
        
        foreach (var hook in _registrationHooks)
        {
            try
            {
                await hook.OnUserRegisteredAsync(user.Id, user.Email!);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Hook Error: {ex.Message}");
            }
        }

        return await SendConfirmationEmailAsync(user);
    }

    private async Task<OperationResult> SendConfirmationEmailAsync(TUser user)
    {
        var token = await _userManager.GenerateEmailConfirmationTokenAsync(user);

        var confirmationLink =
            $"{_infrastructureOptions.Domain.TrimEnd("/")}/confirm-email?userId={user.Id}&token={Uri.EscapeDataString(token)}";

        var htmlContent = MycelisEmailTemplate.BuildActionEmail(
            title: "Confirm your email",
            intro: "Welcome to Mycelis. Please confirm your email address to activate your account.",
            actionLabel: "Confirm email",
            actionUrl: confirmationLink);

        try
        {
            await _emailSender.SendEmailAsync(user.Email!, "Confirm your email", htmlContent);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Confirmation email for {Email} could not be sent", user.Email);
            return OperationResult.Fail("Your account was created, but the confirmation email could not be sent. Please try registering again in a few minutes.");
        }

        return OperationResult.Ok();
    }

    public async Task<OperationResult> ConfirmEmailAsync(EmailConfirmationRequest request)
    {
        var user = await _userManager.FindByIdAsync(request.UserId);
        if (user == null)
            return OperationResult.Fail("User not found.");

        var result = await _userManager.ConfirmEmailAsync(user, request.Token);

        return result.Succeeded
            ? OperationResult.Ok()
            : OperationResult.Fail(string.Join(", ", result.Errors.Select(e => e.Description)));
    }

    public async Task<OperationResult> ForgotPasswordAsync(ForgotPasswordRequest request)
    {
        var user = await _userManager.FindByEmailAsync(request.Email);
        if (user == null || !(await _userManager.IsEmailConfirmedAsync(user)))
            return OperationResult.Fail("Invalid request.");

        if (!_emailSender.IsConfigured)
            return OperationResult.Fail("Password reset by e-mail is not available on this server. Ask an administrator to reset your password.");

        var token = await _userManager.GeneratePasswordResetTokenAsync(user);
        var resetLink =
            $"{_infrastructureOptions.Domain.TrimEnd("/")}/reset-password?email={Uri.EscapeDataString(user.Email!)}&token={Uri.EscapeDataString(token)}";

        var htmlContent = MycelisEmailTemplate.BuildActionEmail(
            title: "Reset your password",
            intro: "We received a request to reset your password.",
            actionLabel: "Reset password",
            actionUrl: resetLink,
            outro: "If you did not request a password reset, you can safely ignore this email.");

        try
        {
            await _emailSender.SendEmailAsync(user.Email!, "Reset your password", htmlContent);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Password reset email for {Email} could not be sent", user.Email);
            return OperationResult.Fail("The password reset email could not be sent. Please try again later.");
        }

        return OperationResult.Ok();
    }

    public async Task<OperationResult> ResetPasswordAsync(ResetPasswordRequest request)
    {
        var user = await _userManager.FindByEmailAsync(request.Email);
        if (user == null)
            return OperationResult.Fail("Invalid password reset request.");

        var result = await _userManager.ResetPasswordAsync(user, request.Token, request.NewPassword);
        if (!result.Succeeded)
            return OperationResult.Fail(string.Join(", ", result.Errors.Select(e => e.Description)));

        await InvalidateSessionsOnPasswordChangeAsync(user);
        return OperationResult.Ok();
    }

    public async Task<OperationResult> ChangePasswordAsync(string userId, ChangePasswordRequest request)
    {
        var user = await _userManager.FindByIdAsync(userId);
        if (user == null)
            return OperationResult.Fail("User not found.");

        var result = await _userManager.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        if (!result.Succeeded)
            return OperationResult.Fail(string.Join(", ", result.Errors.Select(e => e.Description)));

        await InvalidateSessionsOnPasswordChangeAsync(user);
        return OperationResult.Ok();
    }

    private async Task InvalidateSessionsOnPasswordChangeAsync(TUser user)
    {
        await _userManager.UpdateSecurityStampAsync(user);
        if (_context == null) return;

        var activeRefreshTokens = await _context.RefreshTokens
            .Where(t => t.UserId == user.Id && !t.IsRevoked)
            .ToListAsync();
        if (activeRefreshTokens.Count > 0)
        {
            foreach (var token in activeRefreshTokens)
                token.IsRevoked = true;
            await _context.SaveChangesAsync();
        }
    }
}
