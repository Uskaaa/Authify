using Authify.Application.Data;
using Authify.Core.Interfaces;
using Authify.Core.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Authify.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class RefreshTokenController : ControllerBase
{
    private readonly IJwtTokenService _jwtTokenService;
    private readonly IAuthifyDbContext _context;

    public RefreshTokenController(IJwtTokenService jwtTokenService, IAuthifyDbContext context)
    {
        _jwtTokenService = jwtTokenService;
        _context = context;
    }

    [EnableRateLimiting("AuthPolicy")]
    [HttpPost("renew")]
    public async Task<IActionResult> Renew([FromBody] RefreshTokenRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken))
            return Unauthorized(new { error = "Invalid or expired refresh token." });

        var storedToken = await _context.RefreshTokens
            .FirstOrDefaultAsync(t => t.Token == request.RefreshToken);

        if (storedToken == null || storedToken.ExpiresAt <= DateTime.UtcNow)
            return Unauthorized(new { error = "Invalid or expired refresh token." });

        // Reuse detection: if a revoked token is replayed, revoke the user's active refresh tokens.
        if (storedToken.IsRevoked)
        {
            var activeTokens = await _context.RefreshTokens
                .Where(t => t.UserId == storedToken.UserId && !t.IsRevoked)
                .ToListAsync();
            foreach (var token in activeTokens)
                token.IsRevoked = true;
            await _context.SaveChangesAsync();
            return Unauthorized(new { error = "Invalid or expired refresh token." });
        }

        var isDeactivated = await _context.UserDeactivationRequests
            .AnyAsync(d => d.UserId == storedToken.UserId && d.IsDeactivated);
        var isDeleted = await _context.UserDeletionRequests
            .AnyAsync(d => d.UserId == storedToken.UserId && d.IsDeleted);
        if (isDeactivated || isDeleted)
            return Unauthorized(new { error = "Account is not active." });

        string jwtToken;
        try
        {
            jwtToken = await _jwtTokenService.GenerateTokenAsync(storedToken.UserId);
        }
        catch (UnauthorizedAccessException)
        {
            return Unauthorized(new { error = "Invalid or expired refresh token." });
        }

        // Unconditionally rotate the presented refresh token regardless of DeviceName.
        storedToken.IsRevoked = true;

        var remoteIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "Unknown";
        var newRefreshToken =
            _jwtTokenService.GenerateRefreshToken(storedToken.UserId, request.DeviceName, remoteIp,
                storedToken.RememberMe);
        await _context.RefreshTokens.AddAsync(newRefreshToken);
        await _context.SaveChangesAsync();

        return Ok(new
        {
            AccessToken = jwtToken,
            RefreshToken = newRefreshToken.Token
        });
    }
}