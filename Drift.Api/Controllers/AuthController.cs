using Drift.Api.Auth;
using Drift.Api.Contracts;
using Drift.Api.Services;
using Drift.Core.Accounts;
using Drift.Core.Entities;
using Drift.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Drift.Api.Controllers;

/// <summary>
/// Accounts and sessions. Sign-up and log-in each start a session and return its token;
/// every other endpoint needs that token as "Authorization: Bearer &lt;token&gt;".
/// </summary>
[ApiController]
[Route("api/auth")]
public sealed class AuthController(
    DriftDbContext db,
    IPasswordHasher<User> hasher,
    ICurrentUser currentUser,
    TimeProvider clock) : ControllerBase
{
    /// <summary>Create an account and sign it in. New accounts start with the default goal (7 hours, 23:00 to 06:30).</summary>
    [AllowAnonymous]
    [HttpPost("sign-up")]
    [ProducesResponseType<SessionResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<SessionResponse>> SignUp(SignUpRequest request, CancellationToken ct)
    {
        var errors = AccountRules.ValidateSignUp(request.Email!, request.Password!, request.DisplayName!, request.TimeZone!);
        if (errors.Count > 0) return ValidationProblem(new ValidationProblemDetails(errors));

        var email = AccountRules.NormalizeEmail(request.Email!);
        if (await db.Users.AnyAsync(u => u.Email == email, ct)) return EmailTaken();

        var now = clock.GetUtcNow();
        var zone = TimeZoneInfo.FindSystemTimeZoneById(request.TimeZone!);
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = email,
            DisplayName = request.DisplayName!.Trim(),
            TimeZone = request.TimeZone!,
            CreatedAt = now,
        };
        user.PasswordHash = hasher.HashPassword(user, request.Password!);
        // The defaults on SleepGoal are the app's default goal; it applies from the day you join.
        user.Goals.Add(new SleepGoal { Id = Guid.NewGuid(), UserId = user.Id, EffectiveFrom = UserContext.LocalToday(zone, clock) });
        db.Users.Add(user);

        var (session, token) = NewSession(user.Id, now);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Two sign-ups with the same email raced past the check above; the unique index let only one through.
            if (await db.Users.AsNoTracking().AnyAsync(u => u.Email == email, ct)) return EmailTaken();
            throw;
        }

        return Created("/api/auth/me", ToResponse(session, token, user));
    }

    /// <summary>Sign in with email and password.</summary>
    [AllowAnonymous]
    [HttpPost("log-in")]
    [ProducesResponseType<SessionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<SessionResponse>> LogIn(LogInRequest request, CancellationToken ct)
    {
        var email = AccountRules.NormalizeEmail(request.Email!);
        var user = await db.Users.SingleOrDefaultAsync(u => u.Email == email, ct);

        // Check a password even when there's no such account, so the response time doesn't reveal which emails exist.
        var result = hasher.VerifyHashedPassword(user ?? TimingDummy, user?.PasswordHash ?? TimingDummyHash, request.Password!);
        if (user?.PasswordHash is null || result == PasswordVerificationResult.Failed)
            return Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Email or password is incorrect.");

        if (result == PasswordVerificationResult.SuccessRehashNeeded)
            user.PasswordHash = hasher.HashPassword(user, request.Password!);

        var now = clock.GetUtcNow();
        // Tidy up this user's expired sessions while we're here, so the table doesn't only ever grow.
        db.Sessions.RemoveRange(await db.Sessions.Where(s => s.UserId == user.Id && s.ExpiresAt <= now).ToListAsync(ct));
        var (session, token) = NewSession(user.Id, now);
        await db.SaveChangesAsync(ct);

        return ToResponse(session, token, user);
    }

    /// <summary>The signed-in account. The web app calls this to check that its session is still valid.</summary>
    [HttpGet("me")]
    [ProducesResponseType<AccountResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<AccountResponse>> Me(CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == currentUser.Id, ct);
        return ToAccount(user);
    }

    /// <summary>End this session. Other devices stay signed in.</summary>
    [HttpPost("log-out")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> LogOut(CancellationToken ct)
    {
        var session = await db.Sessions.SingleOrDefaultAsync(s => s.Id == currentUser.SessionId, ct);
        if (session is not null)
        {
            db.Sessions.Remove(session);
            await db.SaveChangesAsync(ct);
        }
        return NoContent();
    }

    private static readonly User TimingDummy = new() { Email = "", DisplayName = "", TimeZone = "UTC" };
    private static readonly string TimingDummyHash = new PasswordHasher<User>().HashPassword(TimingDummy, "not a real password");

    private (Session Session, string Token) NewSession(Guid userId, DateTimeOffset now)
    {
        var token = SessionTokens.NewToken();
        var session = new Session
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TokenHash = SessionTokens.Hash(token),
            CreatedAt = now,
            ExpiresAt = now + SessionTokens.Lifetime,
        };
        db.Sessions.Add(session);
        return (session, token);
    }

    private ObjectResult EmailTaken() =>
        Problem(statusCode: StatusCodes.Status409Conflict, title: "An account with that email already exists.");

    private static AccountResponse ToAccount(User u) => new(u.Id, u.Email, u.DisplayName, u.TimeZone, u.CreatedAt);

    private static SessionResponse ToResponse(Session s, string token, User u) => new(token, s.ExpiresAt, ToAccount(u));
}
