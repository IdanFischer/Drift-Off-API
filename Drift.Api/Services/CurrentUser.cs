using System.Security.Claims;
using Drift.Api.Auth;

namespace Drift.Api.Services;

/// <summary>
/// Who is making the request: the user whose session token came with it.
/// Controllers depend on this interface, not on HttpContext, so they don't care how sign-in works.
/// </summary>
public interface ICurrentUser
{
    Guid Id { get; }

    /// <summary>The session this request was signed in with, so log-out can end just this one.</summary>
    Guid SessionId { get; }
}

public sealed class SessionCurrentUser(IHttpContextAccessor http) : ICurrentUser
{
    // Every endpoint that uses this requires a signed-in user, so a missing claim is a bug, not a 401.
    public Guid Id => Guid.Parse(Claim(ClaimTypes.NameIdentifier));
    public Guid SessionId => Guid.Parse(Claim(SessionAuthenticationHandler.SessionIdClaim));

    private string Claim(string type) =>
        http.HttpContext?.User.FindFirstValue(type) ?? throw new InvalidOperationException("No signed-in user on this request.");
}
