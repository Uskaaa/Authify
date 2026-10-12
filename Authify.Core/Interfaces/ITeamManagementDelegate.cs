namespace Authify.Core.Interfaces;

/// <summary>
/// Optional host hook: lets a non-admin team member manage the team's roster (list members, add members,
/// create/list/revoke invitations) on behalf of the team admin. Removing members, renaming or deleting the
/// team always stays with the admin. Without a registered implementation only the admin may do these things.
/// </summary>
public interface ITeamManagementDelegate
{
    /// <summary>The team admin's user id the caller may act as for roster management, or null when the
    /// caller holds no such delegated right.</summary>
    Task<string?> GetActingAdminIdAsync(string callerUserId, CancellationToken cancellationToken = default);
}
