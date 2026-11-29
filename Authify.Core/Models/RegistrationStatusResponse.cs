namespace Authify.Core.Models;

/// <summary>Whether the register page and sign-up via external providers are open (see <c>IRegistrationPolicy</c>).</summary>
public class RegistrationStatusResponse
{
    public bool SelfRegistrationOpen { get; set; } = true;
}
