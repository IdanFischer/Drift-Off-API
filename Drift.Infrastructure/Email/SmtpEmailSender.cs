using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace Drift.Infrastructure.Email;

public sealed class SmtpEmailSender(SmtpOptions options) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress(options.FromName, options.FromAddress));
        mime.To.Add(new MailboxAddress(message.ToName, message.ToAddress));
        mime.Subject = message.Subject;
        mime.Body = new BodyBuilder { TextBody = message.Text, HtmlBody = message.Html }.ToMessageBody();

        using var smtp = new SmtpClient { Timeout = 15_000 };
        await smtp.ConnectAsync(options.Host, options.Port, Security(), ct);
        if (!string.IsNullOrEmpty(options.Username))
            await smtp.AuthenticateAsync(options.Username, options.Password ?? "", ct);
        await smtp.SendAsync(new SendRequest(mime), ct);
        await smtp.DisconnectAsync(quit: true, ct);
    }

    /// <summary>With a login, insist on encryption. Only a server without one (Mailpit on localhost) may use plain text.</summary>
    private SecureSocketOptions Security() =>
        options.Port == 465 ? SecureSocketOptions.SslOnConnect
        : string.IsNullOrEmpty(options.Username) ? SecureSocketOptions.StartTlsWhenAvailable
        : SecureSocketOptions.StartTls;
}
