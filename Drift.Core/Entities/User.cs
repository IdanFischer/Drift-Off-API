namespace Drift.Core.Entities;

public class User
{
    public Guid Id { get; set; }
    public required string Email { get; set; }
    public required string DisplayName { get; set; }

    /// <summary>IANA time zone id, e.g. "Asia/Jerusalem". Bedtimes only make sense in local time.</summary>
    public required string TimeZone { get; set; }

    /// <summary>Salted PBKDF2 hash from ASP.NET Core's PasswordHasher. Null for the seeded demo user, who can't sign in.</summary>
    public string? PasswordHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public List<SleepGoal> Goals { get; set; } = [];
    public List<SleepLog> SleepLogs { get; set; } = [];
    public List<Session> Sessions { get; set; } = [];
    public List<PasswordResetToken> PasswordResetTokens { get; set; } = [];
}
