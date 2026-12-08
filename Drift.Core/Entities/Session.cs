namespace Drift.Core.Entities;

/// <summary>
/// A signed-in browser. The client holds a random token; only its SHA-256 hash is stored,
/// so someone who reads the database still can't sign in as anyone. Logging out deletes the row.
/// </summary>
public class Session
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }

    /// <summary>SHA-256 of the token the client sends, as lowercase hex.</summary>
    public required string TokenHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}
