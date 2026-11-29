namespace Authify.Core.Interfaces;

public interface IEmailSender
{
    Task SendEmailAsync(string toEmail, string subject, string body);

    /// <summary>
    /// False when the host has no mail server set up. Callers then skip sending and
    /// fall back (e.g. show the invitation link) instead of failing.
    /// </summary>
    bool IsConfigured => true;
}