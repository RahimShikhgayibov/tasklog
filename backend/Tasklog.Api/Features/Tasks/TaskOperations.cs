using Microsoft.EntityFrameworkCore;
using Tasklog.Api.Common;
using Tasklog.Api.Data;
using Tasklog.Api.Domain;

namespace Tasklog.Api.Features.Tasks;

/// <summary>
/// The task rules in one place: validation, the next occurrence of a recurring
/// task, and saving through the change tracker (so the history interceptor sees
/// every change). Used by the HTTP endpoints and by the Telegram bot.
///
/// Never use ExecuteUpdate/ExecuteDelete here: they bypass the history.
/// </summary>
public sealed class TaskOperations(AppDbContext db, TimeProvider clock)
{
    public sealed record CreateResult(TaskItem? Task, Validation Validation);

    public sealed record CompleteResult(TaskItem Task, TaskItem? NextOccurrence, bool WasAlreadyCompleted);

    /// <summary>A tracked task with its subtasks, or null.</summary>
    public Task<TaskItem?> FindAsync(Guid id, CancellationToken ct) =>
        db.Tasks.Include(t => t.SubTasks).FirstOrDefaultAsync(t => t.Id == id, ct);

    public async Task<CreateResult> CreateAsync(CreateTaskRequest req, CancellationToken ct)
    {
        var validation = Validation.Title(req.Title).Estimate(req.EstimateMinutes);
        if (req.CategoryId is { } catId)
            validation.Require(await db.Categories.AnyAsync(c => c.Id == catId, ct), "categoryId", "Kateqoriya tapılmadı.");
        if (!validation.IsValid) return new CreateResult(null, validation);

        var task = new TaskItem
        {
            Title = req.Title.Trim(),
            Description = string.IsNullOrWhiteSpace(req.Description) ? null : req.Description.Trim(),
            Priority = req.Priority ?? Priority.Medium,
            DueAt = req.DueAt?.ToUniversalTime(),
            CategoryId = req.CategoryId,
            Tags = TaskMapping.NormalizeTags(req.Tags),
            Recurrence = req.Recurrence ?? Recurrence.None,
            Kind = req.Kind ?? TaskKind.Quick,
            EstimateMinutes = req.EstimateMinutes,
            SubTasks = (req.SubTasks ?? Enumerable.Empty<string>())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select((s, i) => new SubTask { Title = s.Trim(), Order = i })
                .ToList()
        };

        db.Tasks.Add(task);
        await db.SaveChangesAsync(ct);
        return new CreateResult(task, validation);
    }

    /// <summary>
    /// Marks the task done. A recurring task gets its next occurrence as a new
    /// task; <paramref name="tz"/> is the user's zone, so "every day at 09:00"
    /// stays at 09:00 local. Null when the task does not exist.
    /// </summary>
    public async Task<CompleteResult?> CompleteAsync(Guid id, TimeZoneInfo tz, CancellationToken ct)
    {
        var task = await FindAsync(id, ct);
        if (task is null) return null;
        if (task.IsCompleted) return new CompleteResult(task, null, WasAlreadyCompleted: true);

        var now = clock.GetUtcNow().UtcDateTime;
        task.IsCompleted = true;
        task.CompletedAt = now;
        ClearPlan(task);

        TaskItem? next = null;
        if (task.Recurrence != Recurrence.None)
        {
            next = new TaskItem
            {
                Title = task.Title,
                Description = task.Description,
                Priority = task.Priority,
                CategoryId = task.CategoryId,
                Tags = [.. task.Tags],
                Recurrence = task.Recurrence,
                SeriesId = task.SeriesId,
                Kind = task.Kind,
                EstimateMinutes = task.EstimateMinutes,
                DueAt = RecurrenceCalculator.NextDueUtc(task.DueAt, task.Recurrence, now, tz),
                SubTasks = task.SubTasks
                    .OrderBy(s => s.Order)
                    .Select(s => new SubTask { Title = s.Title, Order = s.Order })
                    .ToList()
            };
            db.Tasks.Add(next);
        }

        await db.SaveChangesAsync(ct);
        return new CompleteResult(task, next, WasAlreadyCompleted: false);
    }

    /// <summary>Null when the task does not exist.</summary>
    public async Task<TaskItem?> ReopenAsync(Guid id, CancellationToken ct)
    {
        var task = await FindAsync(id, ct);
        if (task is null) return null;

        if (task.IsCompleted)
        {
            task.IsCompleted = false;
            task.CompletedAt = null;
            await db.SaveChangesAsync(ct);
        }

        return task;
    }

    /// <summary>Moves the deadline (null = no deadline). Null when the task does not exist.</summary>
    public async Task<TaskItem?> SetDueAsync(Guid id, DateTime? dueUtc, CancellationToken ct)
    {
        var task = await FindAsync(id, ct);
        if (task is null) return null;

        task.DueAt = dueUtc?.ToUniversalTime();
        ClearPlan(task); // its block was for the old day; the next planning finds it a new one
        await db.SaveChangesAsync(ct); // the interceptor logs "DueAt" in the history
        return task;
    }

    /// <summary>Changes the kind (⚡/🎯); logged in the history. Null when the task does not exist.</summary>
    public async Task<TaskItem?> SetKindAsync(Guid id, TaskKind kind, CancellationToken ct)
    {
        var task = await FindAsync(id, ct);
        if (task is null) return null;

        task.Kind = kind;
        await db.SaveChangesAsync(ct);
        return task;
    }

    /// <summary>Only this task's plan: the rest of the day is not re-planned.</summary>
    private static void ClearPlan(TaskItem task)
    {
        task.PlannedStart = null;
        task.PlannedEnd = null;
    }

    /// <summary>The task stays in the history. Returns the deleted task, or null when it did not exist.</summary>
    public async Task<TaskItem?> DeleteAsync(Guid id, CancellationToken ct)
    {
        var task = await FindAsync(id, ct);
        if (task is null) return null;

        db.Tasks.Remove(task);
        await db.SaveChangesAsync(ct);
        return task;
    }
}
