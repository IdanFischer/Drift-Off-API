using System.Threading.Channels;
using Drift.Api.Auth;
using Drift.Core.Entities;
using Drift.Infrastructure.Data;
using Drift.Infrastructure.Email;
using Microsoft.EntityFrameworkCore;

namespace Drift.Api.Services;

/// <summary>
/// Handles "forgot password" requests in the background, one at a time. The endpoint only drops the email address
/// in the queue, so it answers just as fast, and just the same, whether or not the address has an account.
/// </summary>
public sealed class PasswordResetMailer(
    IServiceScopeFactory scopes,
    IEmailSender sender,
    TimeProvider clock,
    IConfiguration config,
    ILogger<PasswordResetMailer> logger) : BackgroundService
{
    /// <summary>How long an emailed link works.</summary>
    public static readonly TimeSpan LinkLifetime = TimeSpan.FromHours(1);

    /// <summary>At most one email per account in this time, so the form can't be used to flood someone's inbox.</summary>
    public static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(1);

    // The link's address comes from configuration, never from the request, where an attacker could set their own host.
    private readonly string _webUrl = config["Web:BaseUrl"]?.TrimEnd('/')
        ?? throw new InvalidOperationException("Set Web:BaseUrl to the web app's address (see appsettings.Development.json).");

    // Bounded so a flood of requests can't eat all the memory; past the limit, new ones are dropped.
    private readonly Channel<string> _queue = Channel.CreateBounded<string>(
        new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    /// <summary>Email a reset link to this (normalized) address, if it has an account.</summary>
    public void Enqueue(string email) => _queue.Writer.TryWrite(email);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var email in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await SendLinkAsync(email, stoppingToken);
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                // One failure must not stop the queue. The person can ask again.
                logger.LogError(e, "Could not send a password reset email.");
            }
        }
    }

    private async Task SendLinkAsync(string email, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DriftDbContext>();

        // No password means the seeded demo user, which nobody may sign in to.
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Email == email && u.PasswordHash != null, ct);
        if (user is null) return;

        var now = clock.GetUtcNow();
        var existing = await db.PasswordResetTokens.Where(t => t.UserId == user.Id).ToListAsync(ct);
        if (existing.Any(t => t.CreatedAt > now - Cooldown)) return;

        var token = SessionTokens.NewToken();
        var row = new PasswordResetToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = SessionTokens.Hash(token),
            CreatedAt = now,
            ExpiresAt = now + LinkLifetime,
        };
        db.PasswordResetTokens.RemoveRange(existing.Where(t => t.ExpiresAt <= now));
        db.PasswordResetTokens.Add(row);
        await db.SaveChangesAsync(ct); // before sending, so the link works the moment it arrives

        try
        {
            await sender.SendAsync(PasswordResetEmail.Create(user, $"{_webUrl}/reset-password?token={token}"), ct);
        }
        catch
        {
            // Nothing arrived, so don't make the person wait out the cooldown before trying again.
            db.PasswordResetTokens.Remove(row);
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
    }
}
