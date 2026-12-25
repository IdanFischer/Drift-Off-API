using System.ComponentModel.DataAnnotations;

namespace Drift.Api.Contracts;

/// <summary>Create an account. The time zone is an IANA id (the browser's own, e.g. "Asia/Jerusalem").</summary>
public sealed record SignUpRequest(
    [Required] string? Email,
    [Required] string? Password,
    [Required] string? DisplayName,
    [Required] string? TimeZone);

public sealed record LogInRequest(
    [Required] string? Email,
    [Required] string? Password);

public sealed record ForgotPasswordRequest([Required] string? Email);

/// <summary>Choose a new password with the token from an emailed link.</summary>
public sealed record ResetPasswordRequest(
    [Required] string? Token,
    [Required] string? Password);

public sealed record AccountResponse(Guid Id, string Email, string DisplayName, string TimeZone, DateTimeOffset CreatedAt);

/// <summary>
/// Returned by sign-up and log-in. The client keeps the token secret (the web app puts it in an HttpOnly cookie)
/// and sends it back as "Authorization: Bearer &lt;token&gt;".
/// </summary>
public sealed record SessionResponse(string Token, DateTimeOffset ExpiresAt, AccountResponse Account);
