namespace Authify.Core.Interfaces;

/// <summary>
/// Decides whether people may create an account on their own: the register page and the first sign-in with an
/// external provider (Google, GitHub, Facebook). Accounts created by an admin, through an invitation link or via LDAP
/// are not affected. Default: always open. A self-hosted app can close registration after its first admin exists,
/// like Nextcloud or Open WebUI.
/// </summary>
public interface IRegistrationPolicy
{
    Task<bool> IsSelfRegistrationOpenAsync(CancellationToken ct = default);
}

/// <summary>Default policy: self-registration is always open.</summary>
public sealed class OpenRegistrationPolicy : IRegistrationPolicy
{
    public Task<bool> IsSelfRegistrationOpenAsync(CancellationToken ct = default) => Task.FromResult(true);
}
