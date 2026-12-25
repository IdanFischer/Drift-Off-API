namespace Drift.Core.Entities;

/// <summary>
/// A "forgot password" link that was emailed out. Like a session, only the SHA-256 hash of the token is stored,
/// so someone who reads the database can't reset anyone's password. Using a link deletes the row.
/// </summary>
public class PasswordResetToken
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }

    /// <summary>SHA-256 of the token in the link, as lowercase hex.</summary>
    public required string TokenHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}
