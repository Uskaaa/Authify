using Authify.Application.Data;
using Authify.Core.Common;
using Authify.Core.Extensions;
using Authify.Core.Interfaces;
using Authify.Core.Models;
using Authify.Core.Models.Enums;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Authify.Application.Services;

public class UserProfileService<TUser> : IUserProfileService
    where TUser : ApplicationUser
{
    private readonly UserManager<TUser> _userManager;
    private readonly IAuthifyDbContext _context;
    private readonly IEmailSender _emailSender;
    private readonly ISmsSender _smsSender;
    private readonly InfrastructureOptions _infrastructureOptions;

    public UserProfileService(UserManager<TUser> userManager, IAuthifyDbContext context, IEmailSender emailSender, ISmsSender smsSender, InfrastructureOptions infrastructureOptions)
    {
        _userManager = userManager;
        _context = context;
        _emailSender = emailSender;
        _smsSender = smsSender;
        _infrastructureOptions = infrastructureOptions;
    }

    public async Task<OperationResult> UpdatePersonalInformationAsync(string userId,
        PersonalInformationUpdateRequest request)
    {
        var user = await _userManager.FindByIdAsync(userId);
        if (user == null)
            return OperationResult.Fail("User not found.");

        var profile = await _context.UserProfiles.FirstOrDefaultAsync(p => p.UserId == userId);
        if (profile == null)
        {
            profile = new UserProfile { UserId = userId };
            await _context.UserProfiles.AddAsync(profile);
        }

        // The account's FullName is what's read back (GetProfile) and shown everywhere else (team lists,
        // e-mails); the profile copy alone never became visible.
        user.FullName = request.FullName;
        profile.FullName = request.FullName;
        profile.JobTitle = request.JobTitle;
        profile.Company = request.Company;
        profile.Bio = request.Bio;

        // Phone number change: reset confirmation, and disable SMS 2FA if it was active —
        // otherwise OTPs would keep going to the new, unconfirmed number on every login.
        if (request.PhoneNumber != user.PhoneNumber)
        {
            user.PhoneNumber = request.PhoneNumber;
            user.PhoneNumberConfirmed = false;

            var smsTwoFactor = await _context.UserTwoFactors
                .FirstOrDefaultAsync(x => x.UserId == userId && x.Method == TwoFactorMethod.Sms);
            if (smsTwoFactor != null)
                smsTwoFactor.IsEnabled = false;
        }

        profile.PhoneNumber = user.PhoneNumber;

        // E-Mail ändern
        if (!string.IsNullOrEmpty(request.Email) && request.Email != user.Email)
        {
            if (!_emailSender.IsConfigured)
                return OperationResult.Fail("Changing the e-mail address needs a mail server, which this server does not have. Ask an administrator to change it.");

            var token = await _userManager.GenerateEmailConfirmationTokenAsync(user);
            user.Email = request.Email;
            user.EmailConfirmed = false;
            
            var confirmationLink =
                $"{_infrastructureOptions.Domain.TrimEnd("/")}/confirm-email?userId={user.Id}&token={Uri.EscapeDataString(token)}";
            var htmlContent = MycelisEmailTemplate.BuildActionEmail(
                title: "Confirm your email",
                intro: "Please confirm your new email address to complete the change.",
                actionLabel: "Confirm email",
                actionUrl: confirmationLink);

            try
            {
                await _emailSender.SendEmailAsync(user.Email!, "Confirm your email", htmlContent);
            }
            catch (Exception)
            {
                return OperationResult.Fail("The confirmation email could not be sent. Your e-mail address was not changed.");
            }
        }

        await _userManager.UpdateAsync(user);
        await _context.SaveChangesAsync();

        return OperationResult.Ok();
    }

    public async Task<OperationResult> UpdateProfileImageAsync(string userId, ProfileImageUpdateRequest request)
    {
        var profile = await _context.UserProfiles.FirstOrDefaultAsync(p => p.UserId == userId);
        if (profile == null)
        {
            profile = new UserProfile { UserId = userId };
            await _context.UserProfiles.AddAsync(profile);
        }

        profile.ProfileImage = request.Image; // null = löschen

        await _context.SaveChangesAsync();
        return OperationResult.Ok();
    }

    public async Task<OperationResult<UserProfileDto>> GetProfileAsync(string userId)
    {
        var user = await _userManager.FindByIdAsync(userId);
        if (user == null)
            return OperationResult<UserProfileDto>.Fail("User not found.");

        var profile = await _context.UserProfiles.FirstOrDefaultAsync(p => p.UserId == userId);

        var dto = new UserProfileDto
        {
            Email = user.Email,
            PhoneNumber = user.PhoneNumber,
            PhoneNumberConfirmed = user.PhoneNumberConfirmed,
            FullName = user.FullName,
            JobTitle = profile?.JobTitle,
            Company = profile?.Company,
            Bio = profile?.Bio,
            ProfileImage = profile?.ProfileImage
        };

        return OperationResult<UserProfileDto>.Ok(dto);
    }

    public async Task<OperationResult> SendPhoneVerificationCodeAsync(string userId)
    {
        var user = await _userManager.FindByIdAsync(userId);
        if (user == null)
            return OperationResult.Fail("User not found.");

        if (string.IsNullOrEmpty(user.PhoneNumber))
            return OperationResult.Fail("No phone number set.");

        var token = await _userManager.GenerateChangePhoneNumberTokenAsync(user, user.PhoneNumber);
        await _smsSender.SendSmsAsync(user.PhoneNumber, token);

        return OperationResult.Ok();
    }

    public async Task<OperationResult> VerifyPhoneNumberAsync(string userId, string code)
    {
        var user = await _userManager.FindByIdAsync(userId);
        if (user == null)
            return OperationResult.Fail("User not found.");

        if (string.IsNullOrEmpty(user.PhoneNumber))
            return OperationResult.Fail("No phone number set.");

        var result = await _userManager.ChangePhoneNumberAsync(user, user.PhoneNumber, code);
        if (!result.Succeeded)
        {
            var errors = string.Join(", ", result.Errors.Select(e => e.Description));
            return OperationResult.Fail(errors);
        }

        return OperationResult.Ok();
    }
}
