namespace Drift.Infrastructure.Email;

public sealed record EmailMessage(string ToName, string ToAddress, string Subject, string Text, string Html);

/// <summary>Sends one email. The real one speaks SMTP; tests swap in one that keeps the message.</summary>
public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken ct);
}
