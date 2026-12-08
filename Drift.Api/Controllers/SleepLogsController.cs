using Drift.Api.Contracts;
using Drift.Api.Services;
using Drift.Core.Entities;
using Drift.Core.Sleep;
using Drift.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Drift.Api.Controllers;

/// <summary>
/// A user's nights of sleep. Each night is addressed by its date ("night of"), e.g. /api/sleep-logs/2026-11-25,
/// because a user has at most one log per night: the date is a natural, readable key for the calendar.
/// </summary>
[ApiController]
[Route("api/sleep-logs")]
public sealed class SleepLogsController(DriftDbContext db, UserContext users, TimeProvider clock) : ControllerBase
{
    /// <summary>The widest range one list call may ask for, so a bad query can't pull years of rows.</summary>
    private const int MaxRangeDays = 93;

    /// <summary>Nights between two dates (inclusive), newest first. Defaults to the last 7 nights.</summary>
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<SleepLogResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyList<SleepLogResponse>>> List(DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var (user, zone) = await users.LoadAsync(ct);
        var end = to ?? UserContext.LocalToday(zone, clock);
        var start = from ?? end.AddDays(-6);
        if (start > end) return ValidationProblem("'from' must be on or before 'to'.");
        if (end.DayNumber - start.DayNumber >= MaxRangeDays) return ValidationProblem($"Ask for at most {MaxRangeDays} days at a time.");

        var logs = await db.SleepLogs.AsNoTracking()
            .Where(l => l.UserId == user.Id && l.NightOf >= start && l.NightOf <= end)
            .OrderByDescending(l => l.NightOf)
            .ToListAsync(ct);

        return logs.Select(l => ToResponse(l, user, zone)).ToList();
    }

    /// <summary>One night, or 404 if nothing is logged for it.</summary>
    [HttpGet("{nightOf}")]
    [ProducesResponseType<SleepLogResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<SleepLogResponse>> Get(DateOnly nightOf, CancellationToken ct)
    {
        var (user, zone) = await users.LoadAsync(ct);
        var log = await FindAsync(user.Id, nightOf, ct);
        return log is null ? NightNotFound(nightOf) : ToResponse(log, user, zone);
    }

    /// <summary>Log a new night of sleep.</summary>
    [HttpPost]
    [ProducesResponseType<SleepLogResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<SleepLogResponse>> Create(CreateSleepLogRequest request, CancellationToken ct)
    {
        var (user, zone) = await users.LoadAsync(ct);
        var nightOf = request.NightOf!.Value; // [Required] guarantees these are present

        if (!TryResolveTimes(nightOf, request.Bedtime!.Value, request.WakeTime!.Value, zone, out var sleptAt, out var wokeAt))
            return ValidationProblem(ModelState);

        if (await db.SleepLogs.AnyAsync(l => l.UserId == user.Id && l.NightOf == nightOf, ct))
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "That night is already logged.");

        var log = new SleepLog
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            NightOf = nightOf,
            SleptAt = sleptAt,
            WokeAt = wokeAt,
            CreatedAt = clock.GetUtcNow(),
        };
        db.SleepLogs.Add(log);
        await db.SaveChangesAsync(ct);

        return CreatedAtAction(nameof(Get), new { nightOf = log.NightOf.ToString("yyyy-MM-dd") }, ToResponse(log, user, zone));
    }

    /// <summary>Change the bedtime or wake-up time of a night that is already logged.</summary>
    [HttpPut("{nightOf}")]
    [ProducesResponseType<SleepLogResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<SleepLogResponse>> Update(DateOnly nightOf, UpdateSleepLogRequest request, CancellationToken ct)
    {
        var (user, zone) = await users.LoadAsync(ct);
        var log = await db.SleepLogs.SingleOrDefaultAsync(l => l.UserId == user.Id && l.NightOf == nightOf, ct);
        if (log is null) return NightNotFound(nightOf);

        if (!TryResolveTimes(nightOf, request.Bedtime!.Value, request.WakeTime!.Value, zone, out var sleptAt, out var wokeAt))
            return ValidationProblem(ModelState);

        log.SleptAt = sleptAt;
        log.WokeAt = wokeAt;
        await db.SaveChangesAsync(ct);

        return ToResponse(log, user, zone);
    }

    /// <summary>Remove a night.</summary>
    [HttpDelete("{nightOf}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(DateOnly nightOf, CancellationToken ct)
    {
        var (user, _) = await users.LoadAsync(ct);
        var log = await db.SleepLogs.SingleOrDefaultAsync(l => l.UserId == user.Id && l.NightOf == nightOf, ct);
        if (log is null) return NightNotFound(nightOf);

        db.SleepLogs.Remove(log);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private Task<SleepLog?> FindAsync(Guid userId, DateOnly nightOf, CancellationToken ct) =>
        db.SleepLogs.AsNoTracking().SingleOrDefaultAsync(l => l.UserId == userId && l.NightOf == nightOf, ct);

    /// <summary>Turns local clock times into instants and applies the sleep rules, adding any problems to ModelState.</summary>
    private bool TryResolveTimes(DateOnly nightOf, TimeOnly bedtime, TimeOnly wakeTime, TimeZoneInfo zone,
        out DateTimeOffset sleptAt, out DateTimeOffset wokeAt)
    {
        (sleptAt, wokeAt) = SleepNight.ToInstants(nightOf, bedtime, wakeTime, zone);
        var errors = SleepLogRules.Validate(nightOf, sleptAt, wokeAt, clock.GetUtcNow());
        foreach (var e in errors) ModelState.AddModelError("wakeTime", e);
        return errors.Count == 0;
    }

    private ObjectResult NightNotFound(DateOnly nightOf) =>
        Problem(statusCode: StatusCodes.Status404NotFound, title: $"No sleep logged for the night of {nightOf:yyyy-MM-dd}.");

    private static SleepLogResponse ToResponse(SleepLog log, User user, TimeZoneInfo zone) =>
        SleepLogResponse.From(log.Id, NightSummary.For(log, UserContext.GoalFor(user, log.NightOf), zone));
}
