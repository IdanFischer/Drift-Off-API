using System.Net;
using Drift.Core.Entities;
using Drift.Infrastructure.Email;

namespace Drift.Api.Services;

/// <summary>The words in the "forgot password" email.</summary>
public static class PasswordResetEmail
{
    public static EmailMessage Create(User user, string link)
    {
        var text = $"""
            Hi {user.DisplayName},

            Someone asked to reset the password for your Drift account. To choose a new one, open this link:

            {link}

            It works once, for the next hour. If this wasn't you, ignore this email and your password stays the same.
            """;

        // The name is whatever the person typed at sign-up, so encode it. Email apps need inline styles.
        var name = WebUtility.HtmlEncode(user.DisplayName);
        var href = WebUtility.HtmlEncode(link);
        var html = $"""
            <div style="background:#0b0d17;padding:32px 16px;font-family:system-ui,sans-serif;color:#f4f1ea">
              <div style="max-width:440px;margin:0 auto;background:#151826;border:1px solid #252a3d;border-radius:20px;padding:28px">
                <p style="margin:0 0 20px;color:#f2cb66;font-weight:600">Drift</p>
                <p style="margin:0 0 16px">Hi {name},</p>
                <p style="margin:0 0 24px;line-height:1.5">Someone asked to reset the password for your Drift account. To choose a new one, use this button:</p>
                <p style="margin:0 0 24px"><a href="{href}" style="display:inline-block;background:#f2cb66;color:#0b0d17;padding:14px 24px;border-radius:999px;font-weight:600;text-decoration:none">Choose a new password</a></p>
                <p style="margin:0 0 16px;font-size:13px;line-height:1.5;color:#8a8fa3">It works once, for the next hour. If this wasn't you, ignore this email and your password stays the same.</p>
                <p style="margin:0;font-size:12px;line-height:1.5;color:#8a8fa3;word-break:break-all">Button not working? Open this link: <a href="{href}" style="color:#8b90f0">{href}</a></p>
              </div>
            </div>
            """;

        return new EmailMessage(user.DisplayName, user.Email, "Reset your Drift password", text, html);
    }
}
