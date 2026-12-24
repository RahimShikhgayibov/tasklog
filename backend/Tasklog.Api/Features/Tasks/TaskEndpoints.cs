using Microsoft.EntityFrameworkCore;
using Tasklog.Api.Common;
using Tasklog.Api.Data;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Planner;
using Tasklog.Api.Features.Telegram;

namespace Tasklog.Api.Features.Tasks;

public static class TaskEndpoints
{
    public static RouteGroupBuilder MapTaskEndpoints(this RouteGroupBuilder api)
    {
        var tasks = api.MapGroup("/tasks").WithTags("Tasks");

        tasks.MapGet("/", GetTasks);
        tasks.MapGet("/counts", GetCounts);
        tasks.MapGet("/{id:guid}", GetTask);
        tasks.MapPost("/", CreateTask);
        tasks.MapPut("/{id:guid}", UpdateTask);
        tasks.MapDelete("/{id:guid}", DeleteTask);
        tasks.MapPost("/{id:guid}/complete", CompleteTask);
        tasks.MapPost("/{id:guid}/reopen", ReopenTask);

        tasks.MapPost("/{id:guid}/place", PlaceTask);
        tasks.MapPut("/{id:guid}/block", SetBlock);
        tasks.MapPost("/{id:guid}/lock", (Guid id, TaskOperations ops, HttpContext http, CancellationToken ct) =>
            SetLock(id, true, ops, http, ct));
        tasks.MapDelete("/{id:guid}/lock", (Guid id, TaskOperations ops, HttpContext http, CancellationToken ct) =>
            SetLock(id, false, ops, http, ct));

        tasks.MapPost("/{id:guid}/subtasks", AddSubTask);
        tasks.MapPatch("/{id:guid}/subtasks/{subId:guid}", UpdateSubTask);
        tasks.MapDelete("/{id:guid}/subtasks/{subId:guid}", DeleteSubTask);

        return api;
    }

    /// <summary>
    /// GET /api/tasks?status=open|completed|all&amp;categoryId=&amp;tag=&amp;priority=High
    ///   &amp;search=&amp;dueBefore=&amp;dueAfter=&amp;completedAfter=&amp;limit=
    /// The frontend builds the views (Today, Upcoming…) from these filters,
    /// passing day boundaries already converted to UTC.
    /// </summary>
    private static async Task<IResult> GetTasks(
        AppDbContext db,
        string? status,
        Guid? categoryId,
        string? tag,
        string? priority,
        string? search,
        DateTimeOffset? dueBefore,
        DateTimeOffset? dueAfter,
        DateTimeOffset? completedAfter,
        int? limit,
        CancellationToken ct)
    {
        IQueryable<TaskItem> query = db.Tasks.AsNoTracking().Include(t => t.SubTasks);

        query = (status ?? "open").ToLowerInvariant() switch
        {
            "completed" => query.Where(t => t.IsCompleted),
            "all" => query,
            _ => query.Where(t => !t.IsCompleted)
        };

        if (categoryId is { } cat) query = query.Where(t => t.CategoryId == cat);

        if (!string.IsNullOrWhiteSpace(tag))
        {
            var normalized = tag.Trim().TrimStart('#');
            query = query.Where(t => t.Tags.Contains(normalized));
        }

        if (!string.IsNullOrWhiteSpace(priority))
        {
            if (!Enum.TryParse<Priority>(priority, ignoreCase: true, out var p))
                return new Validation().Require(false, "priority", "Yanlış prioritet.").ToResult();
            query = query.Where(t => t.Priority == p);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            // ILIKE = case-insensitive in PostgreSQL. Escape the user's % and _
            // so they are matched literally.
            var escaped = search.Trim().Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
            var pattern = $"%{escaped}%";
            query = query.Where(t => EF.Functions.ILike(t.Title, pattern, @"\") ||
                                     (t.Description != null && EF.Functions.ILike(t.Description, pattern, @"\")));
        }

        if (dueBefore is { } before)
        {
            var b = before.UtcDateTime;
            query = query.Where(t => t.DueAt != null && t.DueAt <= b);
        }

        if (dueAfter is { } after)
        {
            var a = after.UtcDateTime;
            query = query.Where(t => t.DueAt != null && t.DueAt > a);
        }

        if (completedAfter is { } completedSince)
        {
            var c = completedSince.UtcDateTime;
            query = query.Where(t => t.CompletedAt != null && t.CompletedAt >= c);
        }

        query = status?.ToLowerInvariant() == "completed"
            ? query.OrderByDescending(t => t.CompletedAt)
            : query.OrderBy(t => t.DueAt == null)          // tasks with a deadline first
                .ThenBy(t => t.DueAt)
                .ThenByDescending(t => t.Priority)
                .ThenBy(t => t.CreatedAt);

        var take = Math.Clamp(limit ?? 500, 1, 1000);
        var items = await query.Take(take).ToListAsync(ct);

        return Results.Ok(items.Select(t => t.ToDto()));
    }

    /// <summary>
    /// Sidebar badges. todayStart and todayEnd = the user's local day, in UTC.
    /// With todayStart: also today's done/total per category, counted like the
    /// heading of "Bu gün" (an open task from an earlier day is not in it).
    /// </summary>
    private static async Task<IResult> GetCounts(
        AppDbContext db, TimeProvider clock, DateTimeOffset todayEnd, DateTimeOffset? todayStart, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var end = todayEnd.UtcDateTime;

        var open = await db.Tasks.AsNoTracking()
            .Where(t => !t.IsCompleted)
            .Select(t => new { t.DueAt, t.CategoryId })
            .ToListAsync(ct);

        var byCategory = open
            .Where(t => t.CategoryId != null)
            .GroupBy(t => t.CategoryId!.Value)
            .ToDictionary(g => g.Key, g => g.Count());

        Dictionary<Guid, TodayCountDto>? todayByCategory = null;
        if (todayStart is { } dayStart)
        {
            var start = dayStart.UtcDateTime;
            var done = await db.Tasks
                .Where(t => t.IsCompleted && t.CompletedAt >= start && t.CategoryId != null)
                .GroupBy(t => t.CategoryId!.Value)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(g => g.Key, g => g.Count, ct);
            var openToday = open
                .Where(t => t.CategoryId != null && t.DueAt >= start && t.DueAt <= end)
                .GroupBy(t => t.CategoryId!.Value)
                .ToDictionary(g => g.Key, g => g.Count());

            todayByCategory = done.Keys.Union(openToday.Keys).ToDictionary(
                id => id,
                id => new TodayCountDto(done.GetValueOrDefault(id), done.GetValueOrDefault(id) + openToday.GetValueOrDefault(id)));
        }

        return Results.Ok(new TaskCountsDto(
            Today: open.Count(t => t.DueAt != null && t.DueAt <= end),
            Overdue: open.Count(t => t.DueAt != null && t.DueAt < now),
            Upcoming: open.Count(t => t.DueAt != null && t.DueAt > end),
            AllOpen: open.Count,
            ByCategory: byCategory,
            TodayByCategory: todayByCategory));
    }

    private static async Task<IResult> GetTask(Guid id, AppDbContext db, CancellationToken ct)
    {
        var task = await db.Tasks.AsNoTracking().Include(t => t.SubTasks).FirstOrDefaultAsync(t => t.Id == id, ct);
        return task is null ? Results.NotFound() : Results.Ok(task.ToDto());
    }

    private static async Task<IResult> CreateTask(CreateTaskRequest req, TaskOperations ops, CancellationToken ct)
    {
        var (task, validation) = await ops.CreateAsync(req, ct);
        return task is null
            ? validation.ToResult()
            : Results.Created($"/api/tasks/{task.Id}", task.ToDto());
    }

    private static async Task<IResult> UpdateTask(
        Guid id, UpdateTaskRequest req, AppDbContext db, TaskOperations ops, HttpContext http, CancellationToken ct)
    {
        var task = await db.Tasks.Include(t => t.SubTasks).FirstOrDefaultAsync(t => t.Id == id, ct);
        if (task is null) return Results.NotFound();

        var validation = Validation.Title(req.Title).Estimate(req.EstimateMinutes);
        if (req.CategoryId is { } catId)
            validation.Require(await db.Categories.AnyAsync(c => c.Id == catId, ct), "categoryId", "Kateqoriya tapılmadı.");
        if (!validation.IsValid) return validation.ToResult();
        if (ops.LeavesPlanDay(task, req.DueAt)) return Problems.Conflict(TaskOperations.PlanDayRefusal);

        task.Title = req.Title.Trim();
        // null = not sent (an older client): keep the current value.
        if (req.Kind is { } kind) task.Kind = kind;
        if (req.EstimateMinutes is { } estimate) task.EstimateMinutes = estimate;
        task.Description = string.IsNullOrWhiteSpace(req.Description) ? null : req.Description.Trim();
        task.Priority = req.Priority;
        task.DueAt = req.DueAt?.ToUniversalTime();
        task.CategoryId = req.CategoryId;
        task.Recurrence = req.Recurrence;

        // Only replace the list when it actually changed, so the history does
        // not get an empty "tags changed" line.
        var tags = TaskMapping.NormalizeTags(req.Tags);
        if (!tags.SequenceEqual(task.Tags)) task.Tags = tags;

        // The interceptor writes the diff to the history; a new kind, estimate
        // or deadline also drops the task's block (see TaskOperations.SaveAsync).
        await ops.SaveAsync(task, TimeZoneResolver.Resolve(http), ct);
        return Results.Ok(task.ToDto());
    }

    private static async Task<IResult> DeleteTask(Guid id, TaskOperations ops, HttpContext http, CancellationToken ct) =>
        await ops.DeleteAsync(id, TimeZoneResolver.Resolve(http), ct) is not null ? Results.NoContent() : Results.NotFound();

    private static async Task<IResult> CompleteTask(Guid id, TaskOperations ops, HttpContext http, CancellationToken ct)
    {
        var result = await ops.CompleteAsync(id, TimeZoneResolver.Resolve(http), ct);
        return result is null
            ? Results.NotFound()
            : Results.Ok(new CompleteTaskResponse(result.Task.ToDto(), result.NextOccurrence?.ToDto()));
    }

    private static async Task<IResult> ReopenTask(Guid id, TaskOperations ops, HttpContext http, CancellationToken ct) =>
        await ops.ReopenAsync(id, TimeZoneResolver.Resolve(http), ct) is { } task ? Results.Ok(task.ToDto()) : Results.NotFound();

    /// <summary>"Plana qoy": see <see cref="TaskOperations.PlaceOnRequestAsync"/>.</summary>
    private static async Task<IResult> PlaceTask(Guid id, TaskOperations ops, HttpContext http, CancellationToken ct)
    {
        var result = await ops.PlaceOnRequestAsync(id, TimeZoneResolver.Resolve(http), ct);
        return result?.Outcome switch
        {
            null => Results.NotFound(),
            TaskOperations.PlaceOutcome.Placed => Results.Ok(result.Task.ToDto()),
            TaskOperations.PlaceOutcome.Completed => Problems.Conflict("Bu iş artıq tamamlanıb"),
            TaskOperations.PlaceOutcome.NotToday => Problems.Conflict("Bu iş bu günə aid deyil"),
            TaskOperations.PlaceOutcome.PlanDay => Problems.Conflict(TaskOperations.PlanDayRefusal),
            _ => Problems.Conflict(
                result.Reason == UnplannedReason.NoTimeBeforeDeadline
                    ? "Bu gün son tarixdən əvvəl boş vaxt qalmayıb"
                    : "Bu gün boş vaxt qalmayıb",
                result.Reason.ToString())
        };
    }

    /// <summary>
    /// The block dragged to a place in the day view: see <see cref="TaskOperations.SetBlockAsync"/>.
    /// It may overlap meetings and other blocks: the user sees them and decides.
    /// "Today" is the bot's day (Telegram__TimeZone), as in the Google callback.
    /// </summary>
    private static async Task<IResult> SetBlock(
        Guid id, SetBlockRequest req, TaskOperations ops, TelegramSettings telegram, TimeProvider clock, CancellationToken ct)
    {
        var tz = telegram.TimeZone;
        var today = TimeZoneResolver.LocalDate(clock.GetUtcNow().UtcDateTime, tz);
        var (start, end) = (req.Start.UtcDateTime, req.End.UtcDateTime);
        var minutes = (end - start).TotalMinutes;

        const string field = "block";
        var validation = new Validation();
        if (start >= end)
            validation.Require(false, field, "Başlanğıc sondan əvvəl olmalıdır.");
        else if (minutes is < Validation.MinEstimateMinutes or > Validation.MaxEstimateMinutes)
            validation.Require(false, field, $"Müddət {Validation.MinEstimateMinutes}–{Validation.MaxEstimateMinutes} dəqiqə olmalıdır.");
        else if (!OnStep(start) || !OnStep(end))
            validation.Require(false, field, "Vaxt 5 dəqiqəlik addımla olmalıdır.");
        else if (start < TimeZoneResolver.StartOfDayUtc(today, tz) || end > TimeZoneResolver.StartOfDayUtc(today.AddDays(1), tz))
            validation.Require(false, field, "Blok yalnız bu günə qoyula bilər.");
        if (!validation.IsValid) return validation.ToResult();

        var result = await ops.SetBlockAsync(id, start, end, tz, ct);
        return result?.Outcome switch
        {
            null => Results.NotFound(),
            TaskOperations.PlaceOutcome.Placed => Results.Ok(result.Task.ToDto()),
            TaskOperations.PlaceOutcome.Completed => Problems.Conflict("Bu iş artıq tamamlanıb"),
            TaskOperations.PlaceOutcome.PlanDay => Problems.Conflict(TaskOperations.PlanDayRefusal),
            _ => Problems.Conflict("Bu iş bu günə aid deyil")
        };

        static bool OnStep(DateTime t) => t.Ticks % TimeSpan.FromMinutes(5).Ticks == 0;
    }

    private static async Task<IResult> SetLock(Guid id, bool locked, TaskOperations ops, HttpContext http, CancellationToken ct) =>
        await ops.SetPlanLockAsync(id, locked, TimeZoneResolver.Resolve(http), ct) switch
        {
            null => Results.NotFound(),
            { Task: { } task } => Results.Ok(task.ToDto()),
            _ => Problems.Conflict("Bu işin planda vaxtı yoxdur")
        };

    private static async Task<IResult> AddSubTask(Guid id, CreateSubTaskRequest req, AppDbContext db, CancellationToken ct)
    {
        var validation = Validation.Title(req.Title);
        if (!validation.IsValid) return validation.ToResult();

        var task = await db.Tasks.Include(t => t.SubTasks).FirstOrDefaultAsync(t => t.Id == id, ct);
        if (task is null) return Results.NotFound();

        var order = task.SubTasks.Count == 0 ? 0 : task.SubTasks.Max(s => s.Order) + 1;
        var sub = new SubTask { TaskItemId = task.Id, Title = req.Title.Trim(), Order = order };
        task.SubTasks.Add(sub);

        await db.SaveChangesAsync(ct);
        return Results.Ok(task.ToDto());
    }

    private static async Task<IResult> UpdateSubTask(
        Guid id, Guid subId, UpdateSubTaskRequest req, AppDbContext db, CancellationToken ct)
    {
        var task = await db.Tasks.Include(t => t.SubTasks).FirstOrDefaultAsync(t => t.Id == id, ct);
        var sub = task?.SubTasks.FirstOrDefault(s => s.Id == subId);
        if (task is null || sub is null) return Results.NotFound();

        if (req.Title is not null)
        {
            var validation = Validation.Title(req.Title);
            if (!validation.IsValid) return validation.ToResult();
            sub.Title = req.Title.Trim();
        }

        if (req.IsDone is { } isDone) sub.IsDone = isDone;
        if (req.Order is { } order) sub.Order = order;

        await db.SaveChangesAsync(ct);
        return Results.Ok(task.ToDto());
    }

    private static async Task<IResult> DeleteSubTask(Guid id, Guid subId, AppDbContext db, CancellationToken ct)
    {
        var task = await db.Tasks.Include(t => t.SubTasks).FirstOrDefaultAsync(t => t.Id == id, ct);
        var sub = task?.SubTasks.FirstOrDefault(s => s.Id == subId);
        if (task is null || sub is null) return Results.NotFound();

        task.SubTasks.Remove(sub);   // required relationship → EF deletes the orphan
        await db.SaveChangesAsync(ct);
        return Results.Ok(task.ToDto());
    }
}
