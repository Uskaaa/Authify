using System.Collections.Concurrent;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Authify.Core.Interfaces;
using Authify.Core.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;

namespace Authify.Api.Controllers;

[ApiController]
[Route("oidc")]
[IgnoreAntiforgeryToken]
public class OidcProviderController : ControllerBase
{
    private readonly IConfiguration _config;
    private readonly IJwtTokenService _jwtService;
    private readonly IMemoryCache _cache;
    private readonly ITeamService _teamService;
    private readonly IPersonalAccessTokenService _patService;
    private readonly IEnumerable<IOidcClientAccessValidator> _clientAccessValidators;

    // mycelis_change - reserved client_id for the Mycelis CLI's browser-login handoff (see AuthorizeApi/Token below).
    // Unlike mycelis-client-{userId}/{teamId}, the CLI can't know this value in advance since it doesn't know
    // who's signing in yet, so it's a fixed, always-allowed client_id rather than one derived per-user.
    private const string CliClientId = "mycelis-cli";

    private static readonly RSA _rsa = RSA.Create(2048);
    private static readonly RsaSecurityKey _rsaKey = new RsaSecurityKey(_rsa) { KeyId = "privateai-key-1" };
    private static readonly ConcurrentDictionary<string, OidcSessionData> _authCodes = new();

    public OidcProviderController(
        IConfiguration config,
        IJwtTokenService jwtService,
        IMemoryCache cache,
        ITeamService teamService,
        IPersonalAccessTokenService patService,
        IEnumerable<IOidcClientAccessValidator> clientAccessValidators)
    {
        _config = config;
        _jwtService = jwtService;
        _cache = cache;
        _teamService = teamService;
        _patService = patService;
        _clientAccessValidators = clientAccessValidators;
    }

    [HttpGet(".well-known/openid-configuration")]
    public IActionResult GetConfiguration()
    {
        var browserDomain = _config["App:Domain"] ?? "http://localhost:5220";
        var dockerDomain = _config["ManagedUiHosting:InternalWebAppUrl"] ?? "http://host.docker.internal:5220";

        return Ok(new
        {
            issuer = _config["Jwt:Issuer"] ?? browserDomain,
            authorization_endpoint = $"{browserDomain.TrimEnd("/")}/oidc/authorize",
            token_endpoint = $"{dockerDomain}/oidc/token",
            userinfo_endpoint = $"{dockerDomain}/oidc/userinfo",
            jwks_uri = $"{dockerDomain}/oidc/jwks", 
            
            response_types_supported = new[] { "code" },
            id_token_signing_alg_values_supported = new[] { "RS256" }, 
            subject_types_supported = new[] { "public" }
        });
    }

    [HttpGet("jwks")]
    public IActionResult Jwks()
    {
        var publicParameters = _rsa.ExportParameters(false);
        var publicKey = new RsaSecurityKey(publicParameters) { KeyId = _rsaKey.KeyId };

        var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(publicKey);
        jwk.Use = "sig";
        jwk.Alg = "RS256";
        
        jwk.KeyOps.Clear();
        jwk.KeyOps.Add("verify");

        return Ok(new { keys = new[] { jwk } });
    }

    [HttpGet("authorize")]
    public IActionResult Authorize([FromQuery] string? redirect_uri, [FromQuery] string? state, [FromQuery] string? client_id, [FromQuery] string? nonce)
    {
        Response.Headers["X-Frame-Options"] = "DENY";
        Response.Headers["Content-Security-Policy"] =
            "default-src 'self'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; frame-ancestors 'none'; base-uri 'self'";

        var html = @"
        <!DOCTYPE html>
        <html lang='en'>
        <head>
            <meta charset='utf-8'>
            <meta name='viewport' content='width=device-width, initial-scale=1'>
            <title>Authenticating...</title>
            <script>
                function resolveTheme() {
                    var saved = localStorage.getItem('color-theme');
                    if (saved) return saved;
                    return window.matchMedia('(prefers-color-scheme: light)').matches ? 'light' : 'dark';
                }

                window.applyTheme = function () {
                    document.documentElement.dataset.theme = resolveTheme();
                };

                window.toggleTheme = function () {
                    var current = document.documentElement.dataset.theme;
                    var next = current === 'light' ? 'dark' : 'light';
                    document.documentElement.dataset.theme = next;
                    localStorage.setItem('color-theme', next);
                };

                window.applyTheme();
                document.addEventListener('enhancedload', window.applyTheme);
            </script>
            <style>
                :root {
                    --bg: #101214;
                    --bg-surface: #171a1f;
                    --text-primary: #f5f7fb;
                    --text-secondary: #c2c9d4;
                    --text-muted: #9aa3b2;
                    --border: rgba(255, 255, 255, 0.16);
                }
                [data-theme='light'] {
                    --bg: #F5F5F2;
                    --bg-surface: #FFFFFF;
                    --text-primary: #0A0A0A;
                    --text-secondary: #666666;
                    --text-muted: #AAAAAA;
                    --border: rgba(0, 0, 0, 0.08);
                }
                body {
                    display: flex;
                    justify-content: center;
                    align-items: center;
                    min-height: 100vh;
                    margin: 0;
                    padding: 24px;
                    background: var(--bg);
                    color: var(--text-primary);
                    font-family: 'DM Sans', ui-sans-serif, system-ui, sans-serif;
                }
                .container {
                    text-align: center;
                    background: var(--bg-surface);
                    border: 1px solid var(--border);
                    border-radius: 8px;
                    padding: 2rem 2.5rem;
                    min-width: min(100%, 360px);
                    box-shadow: 0 8px 40px rgba(0, 0, 0, 0.2);
                }
                .brand {
                    margin: 0 0 10px;
                    font-size: 12px;
                    letter-spacing: 0.08em;
                    text-transform: uppercase;
                    color: var(--text-muted);
                }
                h3 {
                    margin: 0;
                    font-family: 'Syne', 'DM Sans', sans-serif;
                    font-size: 24px;
                    font-weight: 600;
                    color: var(--text-primary);
                }
                p {
                    margin: 8px 0 0;
                    font-size: 14px;
                    color: var(--text-secondary);
                }
                .loader {
                    border: 3px solid var(--border);
                    border-top-color: var(--text-primary);
                    border-radius: 50%;
                    width: 32px;
                    height: 32px;
                    animation: spin 1s linear infinite;
                    margin: 0 auto 16px;
                }
                @keyframes spin { 0% { transform: rotate(0deg); } 100% { transform: rotate(360deg); } }
            </style>
        </head>
        <body>
            <div class='container'>
                <p class='brand'>Mycelis</p>
                <div class='loader'></div>
                <h3>Authenticating...</h3>
                <p>Securing your session.</p>
            </div>

            <script>
                function redirectToLogin() {
                    const currentUrl = encodeURIComponent(window.location.href);
                    window.location.replace('/login?returnUrl=' + currentUrl);
                }

                function showError(message) {
                    var container = document.querySelector('.container');
                    if (!container) return;
                    container.innerHTML = '';
                    var brand = document.createElement('p');
                    brand.className = 'brand';
                    brand.textContent = 'Mycelis';
                    var h3 = document.createElement('h3');
                    h3.textContent = 'Sign-in failed';
                    var p = document.createElement('p');
                    p.textContent = message;
                    container.appendChild(brand);
                    container.appendChild(h3);
                    container.appendChild(p);
                }

                let token = localStorage.getItem('auth_access_token');

                if (!token) {
                    redirectToLogin();
                } else {
                    token = token.replace(/^""|""$/g, '');
                    const params = new URLSearchParams(window.location.search);
                    const apiParams = new URLSearchParams({
                        redirect_uri: params.get('redirect_uri') || '',
                        state: params.get('state') || '',
                        client_id: params.get('client_id') || '',
                        nonce: params.get('nonce') || '',
                        code_challenge: params.get('code_challenge') || '',
                        code_challenge_method: params.get('code_challenge_method') || ''
                    });
                    const apiUrl = '/oidc/authorize-api?' + apiParams.toString();

                    fetch(apiUrl, {
                        method: 'GET',
                        headers: { 'Authorization': 'Bearer ' + token }
                    })
                    .then(response => {
                        if (response.status === 401) {
                            redirectToLogin();
                            return null;
                        }
                        if (!response.ok) {
                            return response.text().then(text => {
                                throw new Error(text || ('Request failed (' + response.status + ')'));
                            });
                        }
                        return response.json();
                    })
                    .then(data => {
                        if (!data) return;
                        window.location.replace(data.redirectUrl);
                    })
                    .catch(error => {
                        showError(error && error.message ? error.message : 'Sign-in failed.');
                    });
                }
            </script>
        </body>
        </html>";

        return Content(html, "text/html");
    }

    [Authorize(AuthenticationSchemes = "Bearer")]
    [HttpGet("authorize-api")]
    public async Task<IActionResult> AuthorizeApi(
        [FromQuery] string? redirect_uri,
        [FromQuery] string? state,
        [FromQuery] string? nonce,
        [FromQuery] string? client_id,
        [FromQuery] string? code_challenge = null,
        [FromQuery] string? code_challenge_method = null)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");

        if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(redirect_uri) || string.IsNullOrEmpty(client_id))
            return BadRequest("Fehlende Parameter.");

        if (!Uri.TryCreate(redirect_uri, UriKind.Absolute, out var redirectUri)
            || (redirectUri.Scheme != Uri.UriSchemeHttps && redirectUri.Scheme != Uri.UriSchemeHttp))
            return BadRequest("Ungültige redirect_uri.");

        if (!string.IsNullOrEmpty(code_challenge)
            && !string.Equals(code_challenge_method, "S256", StringComparison.OrdinalIgnoreCase))
            return BadRequest("Nur PKCE code_challenge_method=S256 wird unterstützt.");

        if (!await IsClientAccessAllowedAsync(userId, client_id, redirectUri))
        {
            return StatusCode(403, "Zugriff verweigert! Du bist nicht der Besitzer oder Mitglied des Teams dieser Instanz.");
        }

        // Opportunistic purge of expired codes
        var now = DateTime.UtcNow;
        foreach (var kv in _authCodes)
        {
            if (kv.Value.ExpiresAt <= now)
                _authCodes.TryRemove(kv.Key, out _);
        }

        var code = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        _authCodes[code] = new OidcSessionData
        {
            UserId = userId,
            Nonce = nonce,
            ClientId = client_id,
            RedirectUri = redirect_uri,
            CodeChallenge = string.IsNullOrWhiteSpace(code_challenge) ? null : code_challenge,
            CodeChallengeMethod = string.IsNullOrWhiteSpace(code_challenge_method) ? null : code_challenge_method,
            ExpiresAt = now.AddMinutes(5)
        };

        var queryParams = new Dictionary<string, string?> { ["code"] = code };
        if (!string.IsNullOrEmpty(state))
            queryParams["state"] = state;

        var targetUrl = QueryHelpers.AddQueryString(redirect_uri, queryParams);
        return Ok(new { redirectUrl = targetUrl });
    }

    private async Task<bool> IsClientAccessAllowedAsync(string userId, string clientId, Uri redirectUri)
    {
        if (clientId == CliClientId)
            return redirectUri.IsLoopback && redirectUri.Scheme == Uri.UriSchemeHttp;

        foreach (var validator in _clientAccessValidators)
        {
            var decision = await validator.IsAllowedAsync(userId, clientId, redirectUri);
            if (decision.HasValue) return decision.Value;
        }

        // Fail closed for arbitrary redirect_uris unless explicitly allowlisted in configuration
        var allowedOrigins = _config.GetSection("Oidc:AllowedRedirectOrigins").Get<string[]>();
        if (allowedOrigins == null || allowedOrigins.Length == 0)
            return false;

        var origin = $"{redirectUri.Scheme}://{redirectUri.Authority}".ToLowerInvariant();
        if (!allowedOrigins.Any(o => string.Equals(o.TrimEnd('/'), origin, StringComparison.OrdinalIgnoreCase)))
            return false;

        if (clientId == $"mycelis-client-{userId}") return true;

        var teamResult = await _teamService.GetTeamByMemberAsync(userId);
        return teamResult.Success && clientId == $"mycelis-client-{teamResult.Data!.Id}";
    }

    [HttpPost("token")]
    public async Task<IActionResult> Token(
        [FromForm] string code,
        [FromForm] string? client_id = null,
        [FromForm] string? redirect_uri = null,
        [FromForm] string? code_verifier = null)
    {
        if (string.IsNullOrWhiteSpace(code) || !_authCodes.TryRemove(code, out var sessionData))
            return BadRequest(new { error = "invalid_grant" });

        if (sessionData.ExpiresAt <= DateTime.UtcNow)
            return BadRequest(new { error = "invalid_grant" });

        if (!string.IsNullOrEmpty(client_id) && !string.Equals(client_id, sessionData.ClientId, StringComparison.Ordinal))
            return BadRequest(new { error = "invalid_grant" });

        if (!string.IsNullOrEmpty(redirect_uri) && !string.Equals(redirect_uri, sessionData.RedirectUri, StringComparison.Ordinal))
            return BadRequest(new { error = "invalid_grant" });

        if (!string.IsNullOrEmpty(sessionData.CodeChallenge))
        {
            if (string.IsNullOrEmpty(code_verifier))
                return BadRequest(new { error = "invalid_grant" });

            var hash = SHA256.HashData(Encoding.ASCII.GetBytes(code_verifier));
            var computedChallenge = WebEncoders.Base64UrlEncode(hash);
            if (!CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(computedChallenge),
                    Encoding.ASCII.GetBytes(sessionData.CodeChallenge)))
            {
                return BadRequest(new { error = "invalid_grant" });
            }
        }

        var userId = sessionData.UserId;
        var nonce = sessionData.Nonce;
        var clientId = sessionData.ClientId ?? "mycelis-client";

        // 1. Access Token
        string accessToken;
        try
        {
            accessToken = await _jwtService.GenerateTokenAsync(userId);
        }
        catch (UnauthorizedAccessException)
        {
            return BadRequest(new { error = "invalid_grant" });
        }
        
        // 2. ID Token (RS256 Token für OpenWebUI)
        var domain = _config["App:Domain"] ?? "http://localhost:5220";
        var claims = new List<Claim>
        {
            new Claim(JwtRegisteredClaimNames.Sub, userId),
            new Claim("azp", clientId)
        };
        
        if (!string.IsNullOrEmpty(nonce))
        {
            claims.Add(new Claim("nonce", nonce));
        }

        var tokenDescriptor = new SecurityTokenDescriptor
        {
            Issuer = _config["Jwt:Issuer"] ?? domain,
            Audience = clientId, 
            Subject = new ClaimsIdentity(claims),
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(_rsaKey, SecurityAlgorithms.RsaSha256) 
        };
        
        var tokenHandler = new JwtSecurityTokenHandler();
        var idToken = tokenHandler.CreateToken(tokenDescriptor);

        // mycelis_change start - the CLI can't call the model gateway with this short-lived access_token
        // (AuthifyPatResolver only resolves real PATs by hash), so mint one alongside it here, using the
        // same TenantId-resolution rule as ApiKeysController.Create.
        string? cliPat = null;
        if (clientId == CliClientId)
        {
            var cliTeamResult = await _teamService.GetTeamByMemberAsync(userId);
            var tenantId = (cliTeamResult.Success && cliTeamResult.Data != null) ? cliTeamResult.Data.Id : userId;

            // mycelis_change - every browser-login round trip lands here (initial /connect,
            // token expiry, a stale local credential, re-running /connect after /logout, ...),
            // and each one used to mint a brand-new never-revoked "Mycelis CLI" PAT. Nothing
            // ever cleaned those up, so a user who just re-authenticates now and then accumulates
            // one live token per login forever. Delete any earlier CLI PATs for this user outright
            // (not just revoke) so the API Keys list doesn't fill up with dead entries either -
            // there's nothing left to reference a superseded CLI token for once the new one exists.
            var existingCliPats = await _patService.GetMineAsync(userId);
            if (existingCliPats.Success)
            {
                foreach (var existing in existingCliPats.Data!.Where(p => p.Name == "Mycelis CLI"))
                {
                    await _patService.DeleteAsync(userId, existing.Id);
                }
            }

            var patResult = await _patService.CreateAsync(userId, new CreatePersonalAccessTokenRequest
            {
                Name = "Mycelis CLI",
                TenantId = tenantId,
                EndUserId = userId,
                Scopes = ["cli"]
            });

            if (patResult.Success)
                cliPat = patResult.Data!.Token;
        }
        // mycelis_change end

        return Ok(new
        {
            access_token = accessToken,
            token_type = "Bearer",
            expires_in = 1800,
            id_token = tokenHandler.WriteToken(idToken),
            pat = cliPat // mycelis_change
        });
    }

    [Authorize(AuthenticationSchemes = "Bearer")]
    [HttpGet("userinfo")]
    public IActionResult UserInfo()
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        var email = User.FindFirstValue(ClaimTypes.Email) ?? User.FindFirstValue("email");
        var name = User.FindFirstValue(ClaimTypes.Name) ?? User.FindFirstValue("name") ?? email;
        var emailVerified = string.Equals(User.FindFirstValue("email_verified"), "true", StringComparison.OrdinalIgnoreCase);

        if (string.IsNullOrEmpty(userId)) return Unauthorized();

        return Ok(new
        {
            sub = userId,
            name = name ?? "Mycelis User",
            email = email ?? $"{userId}@mycelis.local",
            email_verified = emailVerified
        });
    }

    // Hilfsklasse for Cache
    private class OidcSessionData
    {
        public required string UserId { get; set; }
        public string? Nonce { get; set; }
        public string? ClientId { get; set; }
        public string? RedirectUri { get; set; }
        public string? CodeChallenge { get; set; }
        public string? CodeChallengeMethod { get; set; }
        public DateTime ExpiresAt { get; set; }
    }
}
