namespace Drift.Infrastructure.Email;

/// <summary>
/// The "Smtp" section of the configuration. Any provider that offers SMTP works, so switching is a settings change.
/// Keep the password in user secrets or an environment variable (Smtp__Password), never in appsettings.
/// </summary>
public sealed record SmtpOptions
{
    public required string Host { get; init; }
    public int Port { get; init; } = 587;
    public string? Username { get; init; }
    public string? Password { get; init; }

    /// <summary>The address emails come from. Most providers only accept one you've verified with them.</summary>
    public required string FromAddress { get; init; }
    public string FromName { get; init; } = "Drift";
}
