using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Tasklog.Api.Common;
using Tasklog.Api.Data;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Telegram;

namespace Tasklog.Api.Features.Plans;

/// <summary>Courses and routines. Every change goes through <see cref="PlanDays.ChangeAsync"/>, which also puts today right.</summary>
public static class PlanEndpoints
{
    public const int MaxTitle = 100;
    public const int MinInterval = 2;
    public const int MaxInterval = 7;
    public const int MinDuration = 5;
    public const int MaxDuration = 240;
    public const int MaxLength = 365;
    public const int MaxStartInDays = 60;
    public const int MaxUpcomingDays = 14;
    private const int DefaultUpcomingDays = 7;
    private const int AllWeekdays = 127;

    public static RouteGroupBuilder MapPlanEndpoints(this RouteGroupBuilder api)
    {
        var plans = api.MapGroup("/plans").WithTags("Plans");

        plans.MapGet("/", List);
        plans.MapGet("/upcoming", Upcoming);
        plans.MapGet("/{id:guid}", Get);
        plans.MapPost("/", Create);
        plans.MapPut("/{id:guid}", Update);
        plans.MapPost("/{id:guid}/pause", Pause);
        plans.MapPost("/{id:guid}/resume", Resume);
        plans.MapPost("/{id:guid}/finish", Finish);
        plans.MapDelete("/{id:guid}", Delete);

        return api;
    }

    private static async Task<IResult> List(
        Guid? areaId, AppDbContext db, PlanDays days, TelegramSettings telegram, CancellationToken ct)
    {
        var plans = await db.Plans.AsNoTracking().Include(p => p.Days)
            .Where(p => areaId == null || p.AreaId == areaId)
            .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
            .ToListAsync(ct);
        var today = days.Today;
        return Results.Ok(plans.Select(p => p.ToDto(today, telegram.TimeZone)));
    }

    /// <summary>What the active plans will bring from tomorrow on: a forecast, nothing is made. Without an hour: last in its day.</summary>
    private static async Task<IResult> Upcoming(int? days, AppDbContext db, PlanDays planDays, CancellationToken ct)
    {
        var count = days ?? DefaultUpcomingDays;
        var validation = new Validation()
            .Require(count is >= 1 and <= MaxUpcomingDays, "days", $"Gün sayı 1–{MaxUpcomingDays} olmalıdır.");
        if (!validation.IsValid) return validation.ToResult();

        var plans = await db.Plans.AsNoTracking().Include(p => p.Days)
            .Where(p => p.Status == PlanStatus.Active)
            .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
            .ToListAsync(ct);
        var today = planDays.Today;
        return Results.Ok(plans
            .SelectMany(p => p.ToUpcoming(today, count))
            .OrderBy(u => u.Date).ThenBy(u => u.Time is null).ThenBy(u => u.Time, StringComparer.Ordinal));
    }

    private static async Task<IResult> Get(Guid id, AppDbContext db, PlanDays days, TelegramSettings telegram, CancellationToken ct)
    {
        var plan = await db.Plans.AsNoTracking().Include(p => p.Days).FirstOrDefaultAsync(p => p.Id == id, ct);
        return plan is null ? Results.NotFound() : Results.Ok(plan.ToDto(days.Today, telegram.TimeZone, withDays: true));
    }

    private static async Task<IResult> Create(SavePlanRequest req, PlanDays days, TelegramSettings telegram, CancellationToken ct)
    {
        var today = days.Today;
        var validation = Validate(req)
            .Require(req.AreaId is not null, "areaId", "Sahə seçilməyib.")
            .Require(req.Kind is not null, "kind", "Növ seçilməyib.");
        if (req.Kind == PlanKind.Course) RequireLength(validation, req.Length);
        RequireStart(validation, req.StartDate ?? today, today);
        if (!validation.IsValid) return validation.ToResult();

        var created = await days.ChangeAsync(
            async db =>
            {
                if (await db.Areas.FirstOrDefaultAsync(a => a.Id == req.AreaId, ct) is not { } area) return null;
                var plan = new Plan
                {
                    AreaId = area.Id,
                    Area = area,
                    Title = req.Title!.Trim(),
                    Kind = req.Kind!.Value,
                    StartDate = req.StartDate ?? today
                };
                Apply(plan, req);
                db.Plans.Add(plan);
                return plan;
            },
            (_, _) => null,
            plan => Results.Created($"/api/plans/{plan.Id}", plan.ToDto(today, telegram.TimeZone)),
            ct);
        return created ?? validation.Require(false, "areaId", "Sahə tapılmadı.").ToResult();
    }

    /// <summary>
    /// Today's open task follows the plan (name, length, time); the days to
    /// come are made by the new rules.
    /// </summary>
    private static Task<IResult> Update(
        Guid id, SavePlanRequest req, PlanDays days, TelegramSettings telegram, CancellationToken ct) =>
        ChangeAsync(id, days, telegram, ct, (db, plan) =>
        {
            if (plan.Status == PlanStatus.Finished) return Problems.Conflict("Bitmiş plan dəyişmir.");

            var today = days.Today;
            var validation = Validate(req);
            if (plan.Kind == PlanKind.Course) RequireLength(validation, req.Length);
            if (req.StartDate is { } start && start != plan.StartDate)
            {
                if (plan.StartDate <= today) validation.Require(false, "startDate", "Başlamış planın başlanğıcı dəyişmir.");
                else RequireStart(validation, start, today);
            }
            if (plan.Kind == PlanKind.Course && PlanRules.Used(plan, req.OnMiss ?? PlanMiss.Skip) is var used)
                validation.Require(!(req.Length < used), "length", $"Kursun artıq {used} dəfəsi istifadə olunub, ondan az ola bilməz.");
            if (!validation.IsValid) return validation.ToResult();

            var (oldTitle, oldMinutes, oldMode, oldTime) = (plan.Title, plan.DurationMinutes, plan.TimeMode, plan.FixedTime);
            plan.Title = req.Title!.Trim();
            plan.StartDate = req.StartDate ?? plan.StartDate;
            Apply(plan, req);

            if (PlanRules.IsComplete(plan))
            {
                PlanDays.RemoveOpenDays(db, plan); // shortened to what is already done
                days.TryFinish(plan);
                return null;
            }

            var open = plan.Days.FirstOrDefault(d => d.Status == PlanDayStatus.Pending && d.Date >= today);
            if (open?.Task is not { } task) return null;

            if (plan.Title != oldTitle) task.Title = plan.Title;
            task.EstimateMinutes = plan.DurationMinutes;

            if (open.Date > today)
            {
                // A task that has moved on: to the next day of the new schedule.
                var from = plan.Days.Any(d => d.Date == today) ? today.AddDays(1) : today;
                open.Date = PlanRules.PlanDaysFrom(plan, from).First();
                days.Schedule(plan, task, open.Date);
            }
            else if (plan.TimeMode != oldMode || plan.FixedTime != oldTime) days.Schedule(plan, task, today);
            else if (plan.DurationMinutes != oldMinutes && task.PlannedStart is { } from) task.PlannedEnd = days.BlockEnd(from, plan.DurationMinutes);

            return null;
        });

    private static Task<IResult> Pause(Guid id, PlanDays days, TelegramSettings telegram, CancellationToken ct) =>
        ChangeAsync(id, days, telegram, ct, (db, plan) =>
        {
            if (plan.Status == PlanStatus.Finished) return Problems.Conflict("Plan artıq bitib.");
            plan.Status = PlanStatus.Paused;
            PlanDays.RemoveOpenDays(db, plan);
            return null;
        });

    private static Task<IResult> Resume(Guid id, PlanDays days, TelegramSettings telegram, CancellationToken ct) =>
        ChangeAsync(id, days, telegram, ct, (_, plan) =>
        {
            if (plan.Status == PlanStatus.Finished) return Problems.Conflict("Plan artıq bitib.");
            if (plan.Status == PlanStatus.Active) return null;
            plan.Status = PlanStatus.Active;
            plan.ProcessedOn = days.Today.AddDays(-1); // the days of the pause are nobody's
            return null;
        });

    private static Task<IResult> Finish(Guid id, PlanDays days, TelegramSettings telegram, TimeProvider clock, CancellationToken ct) =>
        ChangeAsync(id, days, telegram, ct, (db, plan) =>
        {
            if (plan.Status == PlanStatus.Finished) return null;
            plan.Status = PlanStatus.Finished;
            plan.FinishedAt = clock.GetUtcNow().UtcDateTime;
            PlanDays.RemoveOpenDays(db, plan);
            return null;
        });

    /// <summary>The plan and its days go, with today's open task. Completed tasks stay as ordinary ones.</summary>
    private static async Task<IResult> Delete(Guid id, PlanDays days, CancellationToken ct) =>
        await days.ChangeAsync<IResult>(
            db => Load(db, id, ct),
            (db, plan) =>
            {
                PlanDays.RemoveOpenDays(db, plan);
                db.Plans.Remove(plan);
                return null;
            },
            _ => Results.NoContent(),
            ct) ?? Results.NotFound();

    private static async Task<IResult> ChangeAsync(
        Guid id, PlanDays days, TelegramSettings telegram, CancellationToken ct, Func<AppDbContext, Plan, IResult?> change) =>
        await days.ChangeAsync(
            db => Load(db, id, ct),
            change,
            plan => Results.Ok(plan.ToDto(days.Today, telegram.TimeZone, withDays: true)),
            ct) ?? Results.NotFound();

    private static Task<Plan?> Load(AppDbContext db, Guid id, CancellationToken ct) =>
        db.Plans.Include(p => p.Area).Include(p => p.Days).FirstOrDefaultAsync(p => p.Id == id, ct);

    // ================================================================ rules

    /// <summary>What a new plan and an edited one have in common.</summary>
    private static Validation Validate(SavePlanRequest req) =>
        new Validation()
            .Require(!string.IsNullOrWhiteSpace(req.Title), "title", "Ad boş ola bilməz.")
            .Require((req.Title?.Trim().Length ?? 0) <= MaxTitle, "title", $"Ad {MaxTitle} simvoldan uzun ola bilməz.")
            .Require(req.Schedule is not null, "schedule", "Günlər seçilməyib.")
            .Require(req.Schedule != PlanSchedule.Weekdays || req.Weekdays is > 0 and <= AllWeekdays, "weekdays", "Ən azı bir həftə günü seç.")
            .Require(req.Schedule != PlanSchedule.EveryNDays || req.IntervalDays is >= MinInterval and <= MaxInterval,
                "intervalDays", $"Aralıq {MinInterval}–{MaxInterval} gün olmalıdır.")
            .Require(req.TimeMode is not null, "timeMode", "Saat seçilməyib.")
            .Require(req.TimeMode != PlanTimeMode.Fixed || ParseClock(req.FixedTime) is not null, "fixedTime", "Saatı yaz (məs. 09:00).")
            .Require(req.DurationMinutes is >= MinDuration and <= MaxDuration, "durationMinutes", $"Müddət {MinDuration}–{MaxDuration} dəqiqə olmalıdır.");

    private static void RequireLength(Validation validation, int? length) =>
        validation.Require(length is >= 1 and <= MaxLength, "length", $"Kursun uzunluğu 1–{MaxLength} olmalıdır.");

    private static void RequireStart(Validation validation, DateOnly start, DateOnly today) =>
        validation.Require(start >= today && start <= today.AddDays(MaxStartInDays), "startDate",
            $"Başlanğıc bu gündən ən çox {MaxStartInDays} gün sonra ola bilər.");

    private static TimeOnly? ParseClock(string? text) =>
        TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : null;

    /// <summary>The validated rules of the plan.</summary>
    private static void Apply(Plan plan, SavePlanRequest req)
    {
        plan.Schedule = req.Schedule!.Value;
        plan.Weekdays = plan.Schedule == PlanSchedule.Weekdays ? req.Weekdays : null;
        plan.IntervalDays = plan.Schedule == PlanSchedule.EveryNDays ? req.IntervalDays : null;
        plan.TimeMode = req.TimeMode!.Value;
        plan.FixedTime = plan.TimeMode == PlanTimeMode.Fixed ? ParseClock(req.FixedTime) : null;
        plan.DurationMinutes = req.DurationMinutes!.Value;
        plan.Length = plan.Kind == PlanKind.Course ? req.Length : null;
        plan.OnMiss = req.OnMiss ?? PlanMiss.Skip;
    }
}
