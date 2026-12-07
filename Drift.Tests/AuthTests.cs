using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Drift.Api.Contracts;
using Drift.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Drift.Tests;

public class AuthTests
{
    private static object SignUp(string email = "sam@example.com", string password = "correct horse") =>
        new { email, password, displayName = "Sam", timeZone = "Asia/Jerusalem" };

    private static HttpClient WithToken(HttpClient http, string token)
    {
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }

    [Fact]
    public async Task Signing_up_returns_a_session_and_never_the_password()
    {
        await using var app = new DriftApiFactory();
        var response = await app.CreateClient().PostAsJsonAsync("/api/auth/sign-up", SignUp("  Sam@Example.com "));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("correct horse", body);
        Assert.DoesNotContain("passwordHash", body, StringComparison.OrdinalIgnoreCase);

        var session = await response.Content.ReadFromJsonAsync<SessionResponse>();
        Assert.Equal("sam@example.com", session!.Account.Email);
        Assert.Equal(app.Clock.GetUtcNow().AddDays(30), session.ExpiresAt);

        var me = await WithToken(app.CreateClient(), session.Token).GetFromJsonAsync<AccountResponse>("/api/auth/me");
        Assert.Equal("Sam", me!.DisplayName);
    }

    [Fact]
    public async Task New_accounts_get_the_default_goal()
    {
        await using var app = new DriftApiFactory();
        var http = await app.SignedInClientAsync();

        var summary = await http.GetFromJsonAsync<TodaySummaryResponse>("/api/summary/today");

        Assert.Equal("Sam", summary!.DisplayName);
        Assert.Equal(new GoalResponse(7.0m, new TimeOnly(23, 0), new TimeOnly(6, 30), 30), summary.Goal);
    }

    [Fact]
    public async Task An_email_can_only_sign_up_once_whatever_its_case()
    {
        await using var app = new DriftApiFactory();
        var http = app.CreateClient();

        (await http.PostAsJsonAsync("/api/auth/sign-up", SignUp("sam@example.com"))).EnsureSuccessStatusCode();
        var again = await http.PostAsJsonAsync("/api/auth/sign-up", SignUp("SAM@example.com"));

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task Bad_sign_ups_name_each_bad_field()
    {
        await using var app = new DriftApiFactory();
        var response = await app.CreateClient().PostAsJsonAsync("/api/auth/sign-up",
            new { email = "nope", password = "short", displayName = new string('a', 81), timeZone = "Nowhere/Land" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblem>();
        Assert.Equal(["displayName", "email", "password", "timeZone"], problem!.Errors.Keys.Order());
    }

    [Fact]
    public async Task Logging_in_works_with_any_email_case_and_only_the_right_password()
    {
        await using var app = new DriftApiFactory();
        var http = app.CreateClient();
        (await http.PostAsJsonAsync("/api/auth/sign-up", SignUp())).EnsureSuccessStatusCode();

        var ok = await http.PostAsJsonAsync("/api/auth/log-in", new { email = "SAM@example.com", password = "correct horse" });
        var wrong = await http.PostAsJsonAsync("/api/auth/log-in", new { email = "sam@example.com", password = "wrong horse" });
        var unknown = await http.PostAsJsonAsync("/api/auth/log-in", new { email = "nobody@example.com", password = "correct horse" });

        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        // Same message either way, so the form doesn't reveal which emails have accounts.
        Assert.Equal(
            (await wrong.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ProblemDetails>())!.Title,
            (await unknown.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ProblemDetails>())!.Title);
    }

    [Fact]
    public async Task The_demo_user_has_no_password_and_cannot_log_in()
    {
        await using var app = new DriftApiFactory();
        var response = await app.CreateClient().PostAsJsonAsync("/api/auth/log-in", new { email = "demo@drift.local", password = "anything at all" });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("/api/summary/today")]
    [InlineData("/api/sleep-logs")]
    [InlineData("/api/auth/me")]
    public async Task Endpoints_need_a_session(string url)
    {
        await using var app = new DriftApiFactory();

        var none = await app.CreateClient().GetAsync(url);
        var madeUp = await WithToken(app.CreateClient(), "not-a-real-token").GetAsync(url);

        Assert.Equal(HttpStatusCode.Unauthorized, none.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, madeUp.StatusCode);
    }

    [Fact]
    public async Task Health_stays_public()
    {
        await using var app = new DriftApiFactory();
        Assert.Equal(HttpStatusCode.OK, (await app.CreateClient().GetAsync("/health")).StatusCode);
    }

    [Fact]
    public async Task Logging_out_ends_that_session_only()
    {
        await using var app = new DriftApiFactory();
        var phone = await app.SignedInClientAsync();
        var login = await app.CreateClient().PostAsJsonAsync("/api/auth/log-in", new { email = "sam@example.com", password = "correct horse" });
        var laptop = WithToken(app.CreateClient(), (await login.Content.ReadFromJsonAsync<SessionResponse>())!.Token);

        Assert.Equal(HttpStatusCode.NoContent, (await phone.PostAsync("/api/auth/log-out", null)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await phone.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await laptop.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Sessions_expire_after_30_days()
    {
        await using var app = new DriftApiFactory();
        var http = await app.SignedInClientAsync();

        app.Clock.Advance(TimeSpan.FromDays(29));
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/auth/me")).StatusCode);

        app.Clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Only_a_hash_of_the_token_is_stored()
    {
        await using var app = new DriftApiFactory();
        var response = await app.CreateClient().PostAsJsonAsync("/api/auth/sign-up", SignUp());
        var token = (await response.Content.ReadFromJsonAsync<SessionResponse>())!.Token;

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DriftDbContext>();
        var stored = await db.Sessions.SingleAsync();
        var user = await db.Users.SingleAsync(u => u.Email == "sam@example.com");

        Assert.NotEqual(token, stored.TokenHash);
        Assert.DoesNotContain("correct horse", user.PasswordHash);
    }

    [Fact]
    public async Task People_only_see_their_own_nights()
    {
        await using var app = new DriftApiFactory();
        var sam = await app.SignedInClientAsync("sam@example.com");
        var kim = await app.SignedInClientAsync("kim@example.com");

        (await sam.PostAsJsonAsync("/api/sleep-logs", new { nightOf = "2026-11-25", bedtime = "23:00", wakeTime = "06:30" })).EnsureSuccessStatusCode();

        Assert.Empty((await kim.GetFromJsonAsync<List<SleepLogResponse>>("/api/sleep-logs"))!);
        Assert.Equal(HttpStatusCode.NotFound, (await kim.GetAsync("/api/sleep-logs/2026-11-25")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await kim.DeleteAsync("/api/sleep-logs/2026-11-25")).StatusCode);
    }

    private sealed record ValidationProblem(Dictionary<string, string[]> Errors);
}
