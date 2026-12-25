using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Drift.Api.Services;
using Drift.Core.Entities;
using Drift.Infrastructure.Data;
using Drift.Infrastructure.Email;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Drift.Tests;

/// <summary>Stands in for the mail server: keeps each email so a test can wait for it and read the link.</summary>
public sealed class TestInbox : IEmailSender
{
    private readonly Channel<EmailMessage> _messages = Channel.CreateUnbounded<EmailMessage>();
    private int _failuresLeft;

    public void FailNext() => _failuresLeft = 1;

    public Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _failuresLeft, 0) > 0) throw new IOException("The mail server is down.");
        return _messages.Writer.WriteAsync(message, ct).AsTask();
    }

    /// <summary>The next email. Requests are handled in order, so an earlier one that sent nothing shows up as a gap.</summary>
    public async Task<EmailMessage> NextAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        return await _messages.Reader.ReadAsync(timeout.Token);
    }

    public async Task<string> NextTokenAsync() => TokenIn(await NextAsync());

    public static string TokenIn(EmailMessage email) =>
        Regex.Match(email.Text, @"https://drift\.test/reset-password\?token=([\w-]+)").Groups[1].Value;
}

public class PasswordResetTests
{
    private static async Task AskAsync(HttpClient http, string email) =>
        Assert.Equal(HttpStatusCode.Accepted, (await http.PostAsJsonAsync("/api/auth/forgot-password", new { email })).StatusCode);

    private static Task<HttpResponseMessage> ResetAsync(HttpClient http, string token, string password = "brand new horse") =>
        http.PostAsJsonAsync("/api/auth/reset-password", new { token, password });

    private static async Task<HttpStatusCode> LogInAsync(HttpClient http, string password) =>
        (await http.PostAsJsonAsync("/api/auth/log-in", new { email = "sam@example.com", password })).StatusCode;

    [Fact]
    public async Task The_emailed_link_sets_a_new_password_and_signs_out_every_device()
    {
        await using var app = new DriftApiFactory();
        var device = await app.SignedInClientAsync();
        var http = app.CreateClient();

        await AskAsync(http, " SAM@example.com ");
        var email = await app.Inbox.NextAsync();
        Assert.Equal("sam@example.com", email.ToAddress);
        var token = TestInbox.TokenIn(email);
        Assert.Contains($"https://drift.test/reset-password?token={token}", email.Html);

        Assert.Equal(HttpStatusCode.NoContent, (await ResetAsync(http, token)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, await LogInAsync(http, "correct horse"));
        Assert.Equal(HttpStatusCode.OK, await LogInAsync(http, "brand new horse"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await device.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task A_link_works_once_and_using_it_cancels_older_links()
    {
        await using var app = new DriftApiFactory();
        await app.SignedInClientAsync();
        var http = app.CreateClient();
        await AskAsync(http, "sam@example.com");
        var older = await app.Inbox.NextTokenAsync();
        app.Clock.Advance(PasswordResetMailer.Cooldown);
        await AskAsync(http, "sam@example.com");
        var newer = await app.Inbox.NextTokenAsync();

        Assert.Equal(HttpStatusCode.NoContent, (await ResetAsync(http, newer)).StatusCode);

        Assert.Equal(HttpStatusCode.Gone, (await ResetAsync(http, newer, "another horse")).StatusCode);
        Assert.Equal(HttpStatusCode.Gone, (await ResetAsync(http, older, "another horse")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await LogInAsync(http, "brand new horse"));
    }

    [Fact]
    public async Task A_link_expires_after_an_hour()
    {
        await using var app = new DriftApiFactory();
        await app.SignedInClientAsync();
        var http = app.CreateClient();
        await AskAsync(http, "sam@example.com");
        var token = await app.Inbox.NextTokenAsync();

        app.Clock.Advance(TimeSpan.FromHours(1));

        Assert.Equal(HttpStatusCode.Gone, (await ResetAsync(http, token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await LogInAsync(http, "correct horse"));
    }

    [Fact]
    public async Task Made_up_tokens_are_refused()
    {
        await using var app = new DriftApiFactory();
        Assert.Equal(HttpStatusCode.Gone, (await ResetAsync(app.CreateClient(), "not-a-real-token")).StatusCode);
    }

    [Fact]
    public async Task A_password_that_is_too_short_does_not_use_up_the_link()
    {
        await using var app = new DriftApiFactory();
        await app.SignedInClientAsync();
        var http = app.CreateClient();
        await AskAsync(http, "sam@example.com");
        var token = await app.Inbox.NextTokenAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await ResetAsync(http, token, "short")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await ResetAsync(http, token)).StatusCode);
    }

    [Fact]
    public async Task Unknown_emails_and_the_demo_user_get_the_same_answer_but_no_email()
    {
        await using var app = new DriftApiFactory();
        await app.SignedInClientAsync();
        var http = app.CreateClient();

        await AskAsync(http, "nobody@example.com");
        await AskAsync(http, "demo@drift.local");
        await AskAsync(http, "sam@example.com");

        Assert.Equal("sam@example.com", (await app.Inbox.NextAsync()).ToAddress);
    }

    [Fact]
    public async Task Asking_again_within_a_minute_sends_nothing_more()
    {
        await using var app = new DriftApiFactory();
        await app.SignedInClientAsync("sam@example.com");
        await app.SignedInClientAsync("kim@example.com");
        var http = app.CreateClient();

        await AskAsync(http, "sam@example.com");
        await AskAsync(http, "sam@example.com");
        await AskAsync(http, "kim@example.com");

        Assert.Equal("sam@example.com", (await app.Inbox.NextAsync()).ToAddress);
        Assert.Equal("kim@example.com", (await app.Inbox.NextAsync()).ToAddress);
    }

    [Fact]
    public async Task If_the_mail_server_fails_the_person_can_try_again_right_away()
    {
        await using var app = new DriftApiFactory();
        await app.SignedInClientAsync();
        var http = app.CreateClient();
        app.Inbox.FailNext();

        await AskAsync(http, "sam@example.com");
        await AskAsync(http, "sam@example.com");

        Assert.Equal(HttpStatusCode.NoContent, (await ResetAsync(http, await app.Inbox.NextTokenAsync())).StatusCode);
    }

    [Fact]
    public async Task Something_that_is_not_an_email_is_a_400()
    {
        await using var app = new DriftApiFactory();
        var response = await app.CreateClient().PostAsJsonAsync("/api/auth/forgot-password", new { email = "nope" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Only_a_hash_of_the_link_token_is_stored()
    {
        await using var app = new DriftApiFactory();
        await app.SignedInClientAsync();
        await AskAsync(app.CreateClient(), "sam@example.com");
        var token = await app.Inbox.NextTokenAsync();

        using var scope = app.Services.CreateScope();
        var stored = await scope.ServiceProvider.GetRequiredService<DriftDbContext>().PasswordResetTokens.SingleAsync();
        Assert.NotEqual(token, stored.TokenHash);
    }

    [Fact]
    public void A_name_with_html_in_it_is_shown_as_text()
    {
        var user = new User { Email = "a@b.co", DisplayName = "<img src=x>", TimeZone = "UTC" };
        Assert.DoesNotContain("<img", PasswordResetEmail.Create(user, "https://drift.test").Html);
    }
}
