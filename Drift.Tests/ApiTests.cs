using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Drift.Api.Contracts;
using Drift.Infrastructure.Data;
using Drift.Infrastructure.Email;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace Drift.Tests;

/// <summary>Starts the real API in memory, with an in-memory database and a fixed clock.</summary>
public sealed class DriftApiFactory : WebApplicationFactory<Program>
{
    // 9 AM in Jerusalem on Thu Nov 26 2026, the morning shown in the Figma frames.
    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 11, 26, 7, 0, 0, TimeSpan.Zero));
    public TestInbox Inbox { get; } = new();
    private readonly string _dbName = Guid.NewGuid().ToString();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Drift", "Host=unused");
        builder.UseSetting("Web:BaseUrl", "https://drift.test");
        builder.UseSetting("Smtp:Host", "unused");
        builder.UseSetting("Smtp:FromAddress", "drift@drift.test");
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<DriftDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<DriftDbContext>>();
            services.AddDbContext<DriftDbContext>(o => o.UseInMemoryDatabase(_dbName));
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
            services.RemoveAll<IEmailSender>();
            services.AddSingleton<IEmailSender>(Inbox);

            using var scope = services.BuildServiceProvider().CreateScope();
            scope.ServiceProvider.GetRequiredService<DriftDbContext>().Database.EnsureCreated(); // applies the seed data
        });
    }

    /// <summary>Signs up a fresh account in Jerusalem time and returns a client that sends its session token.</summary>
    public async Task<HttpClient> SignedInClientAsync(string email = "sam@example.com", string password = "correct horse")
    {
        var http = CreateClient();
        var response = await http.PostAsJsonAsync("/api/auth/sign-up",
            new { email, password, displayName = "Sam", timeZone = "Asia/Jerusalem" });
        response.EnsureSuccessStatusCode();
        var session = await response.Content.ReadFromJsonAsync<SessionResponse>();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session!.Token);
        return http;
    }
}

public class ApiTests
{
    private static object Night(string nightOf, string bed, string wake) => new { nightOf, bedtime = bed, wakeTime = wake };

    [Fact]
    public async Task Logging_a_night_shows_up_on_the_home_summary()
    {
        await using var app = new DriftApiFactory();
        var http = await app.SignedInClientAsync();

        var created = await http.PostAsJsonAsync("/api/sleep-logs", Night("2026-11-25", "22:48", "06:30"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var summary = await http.GetFromJsonAsync<TodaySummaryResponse>("/api/summary/today");
        Assert.NotNull(summary!.LastNight);
        Assert.True(summary.LastNightLogged);
        Assert.Equal(462, summary.LastNight!.DurationMinutes);
        Assert.Equal(-12, summary.LastNight.BedtimeMinutesFromTarget);
        Assert.True(summary.LastNight.HoursGoalMet);
    }

    [Fact]
    public async Task The_same_night_cannot_be_logged_twice()
    {
        await using var app = new DriftApiFactory();
        var http = await app.SignedInClientAsync();

        await http.PostAsJsonAsync("/api/sleep-logs", Night("2026-11-25", "22:48", "06:30"));
        var again = await http.PostAsJsonAsync("/api/sleep-logs", Night("2026-11-25", "23:30", "07:00"));

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task Missing_fields_and_impossible_nights_return_400()
    {
        await using var app = new DriftApiFactory();
        var http = await app.SignedInClientAsync();

        var missing = await http.PostAsJsonAsync("/api/sleep-logs", new { nightOf = "2026-11-25" });
        var tooShort = await http.PostAsJsonAsync("/api/sleep-logs", Night("2026-11-25", "06:10", "06:20"));

        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooShort.StatusCode);
    }

    [Fact]
    public async Task List_returns_the_last_seven_nights_newest_first()
    {
        await using var app = new DriftApiFactory();
        var http = await app.SignedInClientAsync();

        foreach (var night in new[] { "2026-11-18", "2026-11-20", "2026-11-25" })
            (await http.PostAsJsonAsync("/api/sleep-logs", Night(night, "23:00", "06:30"))).EnsureSuccessStatusCode();

        var list = await http.GetFromJsonAsync<List<SleepLogResponse>>("/api/sleep-logs");

        Assert.Equal(["2026-11-25", "2026-11-20"], list!.Select(l => l.NightOf.ToString("yyyy-MM-dd")));
    }

    [Fact]
    public async Task A_night_can_be_read_edited_and_deleted_by_its_date()
    {
        await using var app = new DriftApiFactory();
        var http = await app.SignedInClientAsync();
        (await http.PostAsJsonAsync("/api/sleep-logs", Night("2026-11-20", "23:00", "06:30"))).EnsureSuccessStatusCode();

        var fetched = await http.GetFromJsonAsync<SleepLogResponse>("/api/sleep-logs/2026-11-20");
        Assert.Equal(450, fetched!.DurationMinutes);

        var edited = await http.PutAsJsonAsync("/api/sleep-logs/2026-11-20", new { bedtime = "22:30", wakeTime = "07:00" });
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        Assert.Equal(510, (await edited.Content.ReadFromJsonAsync<SleepLogResponse>())!.DurationMinutes);

        Assert.Equal(HttpStatusCode.NoContent, (await http.DeleteAsync("/api/sleep-logs/2026-11-20")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/sleep-logs/2026-11-20")).StatusCode);
    }

    [Fact]
    public async Task Editing_or_deleting_a_night_that_is_not_logged_returns_404()
    {
        await using var app = new DriftApiFactory();
        var http = await app.SignedInClientAsync();

        var edit = await http.PutAsJsonAsync("/api/sleep-logs/2026-11-19", new { bedtime = "23:00", wakeTime = "07:00" });
        var delete = await http.DeleteAsync("/api/sleep-logs/2026-11-19");

        Assert.Equal(HttpStatusCode.NotFound, edit.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
    }

    [Fact]
    public async Task An_edit_that_breaks_the_rules_is_rejected_and_the_night_is_unchanged()
    {
        await using var app = new DriftApiFactory();
        var http = await app.SignedInClientAsync();
        (await http.PostAsJsonAsync("/api/sleep-logs", Night("2026-11-20", "23:00", "06:30"))).EnsureSuccessStatusCode();

        var edit = await http.PutAsJsonAsync("/api/sleep-logs/2026-11-20", new { bedtime = "06:00", wakeTime = "06:10" });

        Assert.Equal(HttpStatusCode.BadRequest, edit.StatusCode);
        Assert.Equal(450, (await http.GetFromJsonAsync<SleepLogResponse>("/api/sleep-logs/2026-11-20"))!.DurationMinutes);
    }

    [Fact]
    public async Task A_month_of_nights_can_be_listed_for_the_calendar_but_not_a_whole_year()
    {
        await using var app = new DriftApiFactory();
        var http = await app.SignedInClientAsync();

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/sleep-logs?from=2026-11-01&to=2026-11-30")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync("/api/sleep-logs?from=2026-01-01&to=2026-11-30")).StatusCode);
    }
}
