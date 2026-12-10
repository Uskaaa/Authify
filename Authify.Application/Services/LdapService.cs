using System.Net;
using System.Net.Sockets;
using Authify.Application.Data;
using Authify.Core.Common;
using Authify.Core.Interfaces;
using Authify.Core.Models.Ldap;
using Authify.Core.Models.Teams;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Novell.Directory.Ldap;

namespace Authify.Application.Services;

public class LdapService<TUser> : ILdapService
    where TUser : ApplicationUser, new()
{
    private readonly ILdapDbContext _db;
    private readonly ITeamDbContext _teamDb;
    private readonly UserManager<TUser> _userManager;
    private readonly IDataProtector _protector;
    private readonly bool _allowPrivateNetwork;

    private const string ProtectorPurpose = "Authify.Ldap.BindPassword";

    private static readonly HashSet<string> BlockedPublicDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "gmail.com", "googlemail.com", "outlook.com", "hotmail.com", "live.com", "msn.com",
        "yahoo.com", "yahoo.de", "icloud.com", "me.com", "mac.com",
        "proton.me", "protonmail.com", "pm.me",
        "gmx.de", "gmx.net", "gmx.at", "gmx.ch", "web.de", "t-online.de", "aol.com"
    };

    public LdapService(ILdapDbContext db, ITeamDbContext teamDb,
        UserManager<TUser> userManager, IDataProtectionProvider dataProtectionProvider,
        IConfiguration? config = null)
    {
        _db = db;
        _teamDb = teamDb;
        _userManager = userManager;
        _protector = dataProtectionProvider.CreateProtector(ProtectorPurpose);
        _allowPrivateNetwork = string.Equals(config?["Ldap:AllowPrivateNetwork"], "true", StringComparison.OrdinalIgnoreCase);
    }

    // ── Konfiguration abrufen ────────────────────────────────────────────────

    public async Task<LdapConfiguration?> GetConfigurationForDomainAsync(string domain)
    {
        var normalizedDomain = domain.ToLowerInvariant().Trim();
        return await _db.LdapConfigurations
            .FirstOrDefaultAsync(c => c.Domain == normalizedDomain && c.IsEnabled);
    }

    public async Task<OperationResult<List<LdapConfigurationDto>>> GetConfigurationsForTeamAsync(string teamId)
    {
        var configs = await _db.LdapConfigurations
            .Where(c => c.TeamId == teamId)
            .OrderBy(c => c.CreatedAt)
            .ToListAsync();

        return OperationResult<List<LdapConfigurationDto>>.Ok(configs.Select(MapToDto).ToList());
    }

    // ── CRUD ─────────────────────────────────────────────────────────────────

    public async Task<OperationResult<LdapConfigurationDto>> CreateConfigurationAsync(
        string teamId, CreateLdapConfigurationRequest request)
    {
        var normalizedDomain = request.Domain.ToLowerInvariant().Trim();
        if (string.IsNullOrWhiteSpace(normalizedDomain) || !normalizedDomain.Contains('.') || BlockedPublicDomains.Contains(normalizedDomain))
            return OperationResult<LdapConfigurationDto>.Fail("Diese Domain kann nicht für LDAP-SSO registriert werden.");

        var domainExists = await _db.LdapConfigurations
            .AnyAsync(c => c.Domain == normalizedDomain);
        if (domainExists)
            return OperationResult<LdapConfigurationDto>.Fail(
                $"Für die Domain '{normalizedDomain}' existiert bereits eine LDAP-Konfiguration.");

        var config = new LdapConfiguration
        {
            TeamId = teamId,
            Domain = normalizedDomain,
            Host = request.Host,
            Port = request.Port,
            UseSsl = request.UseSsl,
            BindDn = request.BindDn,
            BindPasswordEncrypted = _protector.Protect(request.BindPassword),
            BaseDn = request.BaseDn,
            SearchFilter = string.IsNullOrWhiteSpace(request.SearchFilter)
                ? "(&(objectClass=user)(mail={0}))"
                : request.SearchFilter,
            EmailAttribute = string.IsNullOrWhiteSpace(request.EmailAttribute)
                ? "mail"
                : request.EmailAttribute,
            DisplayNameAttribute = string.IsNullOrWhiteSpace(request.DisplayNameAttribute)
                ? "displayName"
                : request.DisplayNameAttribute,
            IsEnabled = request.IsEnabled
        };

        _db.LdapConfigurations.Add(config);
        await _db.SaveChangesAsync();

        return OperationResult<LdapConfigurationDto>.Ok(MapToDto(config));
    }

    public async Task<OperationResult<LdapConfigurationDto>> UpdateConfigurationAsync(
        string configId, string teamId, UpdateLdapConfigurationRequest request)
    {
        var config = await _db.LdapConfigurations
            .FirstOrDefaultAsync(c => c.Id == configId && c.TeamId == teamId);
        if (config == null)
            return OperationResult<LdapConfigurationDto>.Fail("LDAP-Konfiguration nicht gefunden.");

        var normalizedDomain = request.Domain.ToLowerInvariant().Trim();
        if (string.IsNullOrWhiteSpace(normalizedDomain) || !normalizedDomain.Contains('.') || BlockedPublicDomains.Contains(normalizedDomain))
            return OperationResult<LdapConfigurationDto>.Fail("Diese Domain kann nicht für LDAP-SSO registriert werden.");

        // Global domain uniqueness across all teams
        if (!string.Equals(config.Domain, normalizedDomain, StringComparison.OrdinalIgnoreCase))
        {
            var domainExists = await _db.LdapConfigurations
                .AnyAsync(c => c.Domain == normalizedDomain && c.Id != configId);
            if (domainExists)
                return OperationResult<LdapConfigurationDto>.Fail(
                    $"Für die Domain '{normalizedDomain}' existiert bereits eine LDAP-Konfiguration.");
        }

        config.Domain = normalizedDomain;
        config.Host = request.Host;
        config.Port = request.Port;
        config.UseSsl = request.UseSsl;
        config.BindDn = request.BindDn;
        config.BaseDn = request.BaseDn;
        config.SearchFilter = string.IsNullOrWhiteSpace(request.SearchFilter)
            ? "(&(objectClass=user)(mail={0}))"
            : request.SearchFilter;
        config.EmailAttribute = string.IsNullOrWhiteSpace(request.EmailAttribute)
            ? "mail"
            : request.EmailAttribute;
        config.DisplayNameAttribute = string.IsNullOrWhiteSpace(request.DisplayNameAttribute)
            ? "displayName"
            : request.DisplayNameAttribute;
        config.IsEnabled = request.IsEnabled;
        config.UpdatedAt = DateTime.UtcNow;

        // Passwort nur aktualisieren wenn befüllt
        if (!string.IsNullOrWhiteSpace(request.BindPassword))
            config.BindPasswordEncrypted = _protector.Protect(request.BindPassword);

        await _db.SaveChangesAsync();
        return OperationResult<LdapConfigurationDto>.Ok(MapToDto(config));
    }

    public async Task<OperationResult> DeleteConfigurationAsync(string configId, string teamId)
    {
        var config = await _db.LdapConfigurations
            .FirstOrDefaultAsync(c => c.Id == configId && c.TeamId == teamId);
        if (config == null)
            return OperationResult.Fail("LDAP-Konfiguration nicht gefunden.");

        _db.LdapConfigurations.Remove(config);
        await _db.SaveChangesAsync();
        return OperationResult.Ok();
    }

    // ── LDAP Test-Verbindung ─────────────────────────────────────────────────

    private async Task<string?> ValidateLdapTargetAsync(string host, int port)
    {
        if (port is <= 0 or > 65535)
            return "Ungültiger LDAP-Port.";
        if (string.IsNullOrWhiteSpace(host))
            return "Kein LDAP-Host angegeben.";

        if (_allowPrivateNetwork)
            return null;

        var trimmed = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (trimmed is "localhost" || trimmed.EndsWith(".local", StringComparison.Ordinal) || trimmed.EndsWith(".internal", StringComparison.Ordinal))
            return "Interne oder private LDAP-Hosts sind nicht erlaubt.";

        IPAddress[] addresses;
        try
        {
            if (IPAddress.TryParse(trimmed, out var literal))
                addresses = [literal];
            else
                addresses = await Dns.GetHostAddressesAsync(trimmed);
        }
        catch
        {
            return "LDAP-Host konnte nicht aufgelöst werden.";
        }

        if (addresses.Length == 0 || addresses.Any(IsPrivateOrReservedIp))
            return "Interne oder private LDAP-IP-Adressen sind nicht erlaubt.";

        return null;
    }

    private static bool IsPrivateOrReservedIp(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || IPAddress.Any.Equals(ip) || IPAddress.IPv6Any.Equals(ip) || IPAddress.IPv6None.Equals(ip))
            return true;

        var bytes = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            return bytes[0] == 10
                || bytes[0] == 127
                || bytes[0] == 0
                || (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
                || (bytes[0] == 192 && bytes[1] == 168)
                || (bytes[0] == 169 && bytes[1] == 254)
                || (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127);
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return ip.IsIPv6LinkLocal || ip.IsIPv6Multicast || ip.IsIPv6SiteLocal || (bytes[0] & 0xfe) == 0xfc;
        }
        return true;
    }

    public async Task<LdapTestConnectionResult> TestConnectionAsync(string teamId, LdapTestConnectionRequest request)
    {
        var hostValidationError = await ValidateLdapTargetAsync(request.Host, request.Port);
        if (hostValidationError != null)
            return LdapTestConnectionResult.Fail(hostValidationError);

        string bindPassword;

        if (!string.IsNullOrWhiteSpace(request.BindPassword))
        {
            bindPassword = request.BindPassword;
        }
        else if (!string.IsNullOrEmpty(request.ExistingConfigId))
        {
            var existing = await _db.LdapConfigurations
                .FirstOrDefaultAsync(c => c.Id == request.ExistingConfigId && c.TeamId == teamId);
            if (existing == null)
                return LdapTestConnectionResult.Fail("Konfiguration nicht gefunden.");

            // Never send stored credentials to a modified host/port/bindDn or downgraded TLS config.
            if (!string.Equals(existing.Host, request.Host, StringComparison.OrdinalIgnoreCase)
                || existing.Port != request.Port
                || !string.Equals(existing.BindDn, request.BindDn, StringComparison.Ordinal)
                || (existing.UseSsl && !request.UseSsl))
            {
                return LdapTestConnectionResult.Fail("Bei Änderung von Host, Port, Bind-DN oder TLS muss das Bind-Passwort neu angegeben werden.");
            }

            try { bindPassword = _protector.Unprotect(existing.BindPasswordEncrypted); }
            catch { return LdapTestConnectionResult.Fail("Gespeichertes Passwort konnte nicht entschlüsselt werden."); }
        }
        else
        {
            return LdapTestConnectionResult.Fail("Kein BindPassword angegeben.");
        }

        return await Task.Run(() =>
        {
            try
            {
                using var conn = new LdapConnection { SecureSocketLayer = request.UseSsl };
                conn.Connect(request.Host, request.Port);
                conn.Bind(request.BindDn, bindPassword);

                // Einfache Suche um zu prüfen ob BaseDn erreichbar
                var results = conn.Search(
                    request.BaseDn,
                    LdapConnection.ScopeSub,
                    "(objectClass=*)",
                    new[] { "dn" },
                    typesOnly: false);

                int count = 0;
                while (results.HasMore() && count < 5)
                {
                    try { results.Next(); count++; }
                    catch (LdapReferralException) { break; }
                }

                return LdapTestConnectionResult.Ok(count);
            }
            catch (LdapException ex)
            {
                return LdapTestConnectionResult.Fail($"LDAP-Verbindungstest fehlgeschlagen ({ex.ResultCode}).");
            }
            catch
            {
                return LdapTestConnectionResult.Fail("LDAP-Verbindungstest fehlgeschlagen.");
            }
        });
    }

    // ── LDAP Authentifizierung (Search-Bind-Pattern) ─────────────────────────

    public async Task<(bool Success, string? DisplayName, string? ErrorMessage)> AuthenticateAsync(
        string email, string password, LdapConfiguration config)
    {
        if (string.IsNullOrEmpty(password))
            return (false, null, "Ungültige Anmeldedaten.");

        var hostValidationError = await ValidateLdapTargetAsync(config.Host, config.Port);
        if (hostValidationError != null)
            return (false, null, "LDAP-Server nicht erreichbar.");

        string bindPassword;
        try { bindPassword = _protector.Unprotect(config.BindPasswordEncrypted); }
        catch { return (false, null, "LDAP-Konfiguration konnte nicht geladen werden."); }

        return await Task.Run<(bool Success, string? DisplayName, string? ErrorMessage)>(() =>
        {
            try
            {
                using var conn = new LdapConnection { SecureSocketLayer = config.UseSsl };
                conn.Connect(config.Host, config.Port);

                // Schritt 1: Service-Account bind um User-DN zu suchen
                conn.Bind(config.BindDn, bindPassword);

                var searchFilter = string.Format(config.SearchFilter, LdapEscape(email));
                var results = conn.Search(
                    config.BaseDn,
                    LdapConnection.ScopeSub,
                    searchFilter,
                    new[] { "dn", config.DisplayNameAttribute },
                    typesOnly: false);

                if (!results.HasMore())
                    return (false, null, "Benutzer im LDAP-Verzeichnis nicht gefunden.");

                LdapEntry userEntry;
                try { userEntry = results.Next(); }
                catch (LdapReferralException) { return (false, null, "LDAP-Referral konnte nicht aufgelöst werden."); }

                var userDn = userEntry.Dn;
                string? displayName = null;
                try { displayName = userEntry.GetAttribute(config.DisplayNameAttribute)?.StringValue; }
                catch { /* Attribut optional */ }

                // Schritt 2: Re-Bind mit den echten Benutzer-Credentials
                conn.Bind(userDn, password);

                return (true, displayName, null);
            }
            catch (LdapException ex) when (ex.ResultCode == LdapException.InvalidCredentials)
            {
                return (false, null, "Ungültige Anmeldedaten.");
            }
            catch
            {
                return (false, null, "LDAP-Authentifizierung fehlgeschlagen.");
            }
        });
    }

    // ── Hilfsmethoden ────────────────────────────────────────────────────────

    private static LdapConfigurationDto MapToDto(LdapConfiguration config) => new()
    {
        Id = config.Id,
        TeamId = config.TeamId,
        Domain = config.Domain,
        Host = config.Host,
        Port = config.Port,
        UseSsl = config.UseSsl,
        BindDn = config.BindDn,
        HasBindPassword = !string.IsNullOrEmpty(config.BindPasswordEncrypted),
        BaseDn = config.BaseDn,
        SearchFilter = config.SearchFilter,
        EmailAttribute = config.EmailAttribute,
        DisplayNameAttribute = config.DisplayNameAttribute,
        IsEnabled = config.IsEnabled,
        CreatedAt = config.CreatedAt,
        UpdatedAt = config.UpdatedAt
    };

    /// <summary>
    /// Escaped Sonderzeichen im LDAP-Suchfilter gemäß RFC 4515.
    /// </summary>
    private static string LdapEscape(string input) =>
        input
            .Replace("\\", "\\5c")
            .Replace("*", "\\2a")
            .Replace("(", "\\28")
            .Replace(")", "\\29")
            .Replace("\0", "\\00");

    // ── JIT Provisioning ─────────────────────────────────────────────────────

    public async Task<OperationResult<string>> EnsureUserProvisionedAsync(
        string email, string? displayName, LdapConfiguration config)
    {
        // User bereits vorhanden?
        var existing = await _userManager.FindByEmailAsync(email);
        if (existing != null)
        {
            // Never silently take over an existing non-LDAP user or LDAP user bound to another domain/team.
            if (!existing.IsLdapUser || !string.Equals(existing.LdapDomain, config.Domain, StringComparison.OrdinalIgnoreCase))
            {
                return OperationResult<string>.Fail(
                    "Ein bestehendes Konto mit dieser E-Mail-Adresse kann nicht automatisch über LDAP übernommen werden.");
            }

            await EnsureTeamMemberAsync(existing.Id, config.TeamId);
            return OperationResult<string>.Ok(existing.Id);
        }

        // Neuen User anlegen (JIT)
        var newUser = new TUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,  // LDAP-User brauchen keine E-Mail-Bestätigung
            FullName = displayName ?? email.Split('@')[0],
            IsLdapUser = true,
            LdapDomain = config.Domain
        };

        // Kein Passwort-Hash — LDAP-User authentifizieren sich immer per LDAP
        var createResult = await _userManager.CreateAsync(newUser);
        if (!createResult.Succeeded)
        {
            var errors = string.Join(", ", createResult.Errors.Select(e => e.Description));
            return OperationResult<string>.Fail($"LDAP-User konnte nicht angelegt werden: {errors}");
        }

        await EnsureTeamMemberAsync(newUser.Id, config.TeamId);
        return OperationResult<string>.Ok(newUser.Id);
    }

    private async Task EnsureTeamMemberAsync(string userId, string teamId)
    {
        var alreadyMember = await _teamDb.TeamMembers
            .AnyAsync(m => m.UserId == userId && m.TeamId == teamId);
        if (alreadyMember) return;

        _teamDb.TeamMembers.Add(new TeamMember
        {
            TeamId = teamId,
            UserId = userId,
            Role = TeamMemberRole.Member
        });
        await _teamDb.SaveChangesAsync();
    }
}
