using Microsoft.EntityFrameworkCore;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Activity;
using Tasklog.Api.Features.Tasks;

namespace Tasklog.Api.Tests;

/// <summary>
/// A new kind, estimate or deadline drops the task's block. If today already
/// has a plan, that task alone gets a new block at once: the other blocks
/// stay, and tasks without a block stay without one. No plan today: nothing
/// is planned. Same value: nothing changes. Every test starts on a later day
/// at 09:00 with no tasks.
/// </summary>
public sealed class PlanInvalidationTests(BotApp bot) : IClassFixture<BotApp>
{
    private DateTime Today(int hour, int minute = 0) => BotApp.Local(bot.TodayLocal, hour, minute);

    private async Task NewDayAsync()
    {
        var api = await bot.ApiAsync();
        foreach (var t in await api.GetAsync<List<TaskDto>>("/api/tasks?status=all"))
            await api.DeleteAsync($"/api/tasks/{t.Id}");
        bot.MoveToNextDayAt(9, 0);
        bot.Telegram.Clear();
    }

    private async Task<TaskDto> Create(string title, string kind, string priority) =>
        await (await bot.ApiAsync()).PostAsync<TaskDto>("/api/tasks",
            new { title, kind, priority, dueAt = Today(23, 59) });

    /// <summary>The web's PUT: every field sent, the given ones changed.</summary>
    private async Task<TaskDto> Put(TaskDto t, TaskKind? kind = null, int? estimateMinutes = null, DateTime? dueAt = null) =>
        await (await bot.ApiAsync()).PutAsync<TaskDto>($"/api/tasks/{t.Id}", new
        {
            title = t.Title,
            description = t.Description,
            priority = t.Priority.ToString(),
            dueAt = dueAt ?? t.DueAt,
            categoryId = t.CategoryId,
            tags = t.Tags,
            recurrence = t.Recurrence.ToString(),
            kind = (kind ?? t.Kind).ToString(),
            estimateMinutes = estimateMinutes ?? t.EstimateMinutes
        });

    private Task<TaskItem> Load(Guid id) => bot.DbAsync(db => db.Tasks.AsNoTracking().SingleAsync(t => t.Id == id));

    private async Task AssertBlock(TaskDto task, DateTime start, DateTime end)
    {
        var stored = await Load(task.Id);
        Assert.Equal((start, end), (stored.PlannedStart, stored.PlannedEnd));
    }

    private async Task AssertNoBlocks(params TaskDto[] tasks)
    {
        foreach (var t in tasks) Assert.Null((await Load(t.Id)).PlannedStart);
    }

    /// <summary>Two 🎯 tasks and one ⚡ task due today, all three still unplanned.</summary>
    private async Task<(TaskDto A, TaskDto B, TaskDto C)> ThreeTasksAsync()
    {
        await NewDayAsync();
        return (await Create("Hesabat", "Deep", "High"), await Create("Kod review", "Deep", "Medium"), await Create("Banka zəng", "Quick", "Medium"));
    }

    /// <summary>The same three tasks with today's plan made by /plan.</summary>
    private async Task<(TaskDto A, TaskDto B, TaskDto C)> PlannedDayAsync()
    {
        var (a, b, c) = await ThreeTasksAsync();
        await bot.SayAsync("/plan");
        await AssertBlock(a, Today(10), Today(11, 30));
        await AssertBlock(b, Today(11, 45), Today(13, 15));
        await AssertBlock(c, Today(15), Today(15, 30));
        return (a, b, c);
    }

    /// <summary>
    /// A 🎯 task added after the plan was made: it has no block. A full
    /// re-planning would give it one (High beats the plan's Medium 🎯 task) and
    /// take that task's block away, so it shows whether a save placed more than
    /// the changed task.
    /// </summary>
    private async Task<TaskDto> AddedAfterThePlanAsync() =>
        await Create("Təcili fokus", "Deep", "High");

    // ── Kind ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Kind_change_with_a_plan_gives_only_that_task_a_new_block()
    {
        var (a, b, c) = await PlannedDayAsync();
        var late = await AddedAfterThePlanAsync();

        await bot.PressAsync($"k:{b.Id}"); // the bot's button: 🎯 → ⚡ (a 🎯 place is free now)

        Assert.Equal(TaskKind.Quick, (await Load(b.Id)).Kind);
        await AssertBlock(b, Today(15, 35), Today(16, 5)); // a ⚡ block now, after the bank call
        await AssertBlock(a, Today(10), Today(11, 30));
        await AssertBlock(c, Today(15), Today(15, 30));
        await AssertNoBlocks(late); // waits for the next planning
    }

    [Fact]
    public async Task Kind_change_through_the_web_does_the_same()
    {
        var (a, b, c) = await PlannedDayAsync();

        var after = await Put(b, kind: TaskKind.Quick);

        Assert.Equal(Today(15, 35), after.PlannedStart); // the PUT answer already has the new block
        await AssertBlock(b, Today(15, 35), Today(16, 5));
        await AssertBlock(a, Today(10), Today(11, 30));
        await AssertBlock(c, Today(15), Today(15, 30));
    }

    [Fact]
    public async Task Kind_change_without_a_plan_plans_nothing()
    {
        var (a, b, c) = await ThreeTasksAsync();

        await Put(b, kind: TaskKind.Quick);
        await bot.PressAsync($"k:{c.Id}");

        await AssertNoBlocks(a, b, c);
    }

    [Fact]
    public async Task Same_kind_changes_nothing()
    {
        var (a, b, c) = await PlannedDayAsync();
        var late = await AddedAfterThePlanAsync();
        var before = await Load(b.Id);

        await Put(b, kind: TaskKind.Deep);

        var after = await Load(b.Id);
        Assert.Equal((before.PlannedStart, before.PlannedEnd, before.UpdatedAt), (after.PlannedStart, after.PlannedEnd, after.UpdatedAt));
        await AssertBlock(a, Today(10), Today(11, 30));
        await AssertBlock(c, Today(15), Today(15, 30));
        await AssertNoBlocks(late);
    }

    // ── Estimate ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Estimate_change_with_a_plan_gives_only_that_task_a_new_block()
    {
        var (a, b, c) = await PlannedDayAsync();
        var late = await AddedAfterThePlanAsync();

        await Put(a, estimateMinutes: 60);

        await AssertBlock(a, Today(10), Today(11)); // 60 minutes instead of 90
        await AssertBlock(b, Today(11, 45), Today(13, 15));
        await AssertBlock(c, Today(15), Today(15, 30));
        await AssertNoBlocks(late);
    }

    [Fact]
    public async Task Estimate_change_without_a_plan_plans_nothing()
    {
        var (a, b, c) = await ThreeTasksAsync();

        await Put(a, estimateMinutes: 60);

        Assert.Equal(60, (await Load(a.Id)).EstimateMinutes);
        await AssertNoBlocks(a, b, c);
    }

    [Fact]
    public async Task Same_estimate_changes_nothing()
    {
        var (a, b, c) = await PlannedDayAsync();
        var late = await AddedAfterThePlanAsync();

        await Put(c);                       // estimate not set: stays as it is
        await Put(c, estimateMinutes: 30);  // the ⚡ default: the block's length is the same

        await AssertBlock(c, Today(15), Today(15, 30));
        await AssertBlock(a, Today(10), Today(11, 30));
        await AssertBlock(b, Today(11, 45), Today(13, 15));
        await AssertNoBlocks(late);
        // The first PUT saved nothing; the second only wrote the estimate down.
        var history = await (await bot.ApiAsync()).GetAsync<ActivityPageDto>($"/api/activity?taskId={c.Id}");
        Assert.Equal([ActivityAction.Updated, ActivityAction.Created], history.Items.Select(e => e.Action).ToArray());
        Assert.Equal([new FieldChange("EstimateMinutes", null, "30")], history.Items[0].Changes);
    }

    // ── Deadline ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Deadline_change_with_a_plan_gives_only_that_task_a_new_block()
    {
        var (a, b, c) = await PlannedDayAsync();
        var late = await AddedAfterThePlanAsync();

        await Put(c, dueAt: Today(12)); // 15:00 is too late now

        await AssertBlock(c, Today(9), Today(9, 30));
        await AssertBlock(a, Today(10), Today(11, 30));
        await AssertBlock(b, Today(11, 45), Today(13, 15));
        await AssertNoBlocks(late);
    }

    [Fact]
    public async Task A_task_moved_into_today_gets_a_block_when_today_has_a_plan()
    {
        var (a, b, c) = await PlannedDayAsync();
        var later = await (await bot.ApiAsync()).PostAsync<TaskDto>("/api/tasks",
            new { title = "Sənəd göndər", kind = "Quick", dueAt = BotApp.Local(bot.TodayLocal.AddDays(3), 18) });

        await Put(later, dueAt: Today(18));

        await AssertBlock(later, Today(15, 35), Today(16, 5));
        await AssertBlock(a, Today(10), Today(11, 30));
        await AssertBlock(b, Today(11, 45), Today(13, 15));
        await AssertBlock(c, Today(15), Today(15, 30));
    }

    [Fact]
    public async Task Moving_to_tomorrow_in_the_bot_keeps_the_other_blocks()
    {
        var (a, b, c) = await PlannedDayAsync();

        await bot.PressAsync($"t:{a.Id}"); // SetDueAsync: no longer today's task

        await AssertNoBlocks(a);
        await AssertBlock(b, Today(11, 45), Today(13, 15));
        await AssertBlock(c, Today(15), Today(15, 30));
    }

    [Fact]
    public async Task Deadline_change_without_a_plan_plans_nothing()
    {
        var (a, b, c) = await ThreeTasksAsync();

        await Put(c, dueAt: Today(12));
        await bot.PressAsync($"t:{a.Id}");

        await AssertNoBlocks(a, b, c);
    }

    [Fact]
    public async Task Same_deadline_changes_nothing()
    {
        var (a, b, c) = await PlannedDayAsync();
        var late = await AddedAfterThePlanAsync();
        var before = await Load(c.Id);

        await Put(c, dueAt: c.DueAt);

        var after = await Load(c.Id);
        Assert.Equal((before.PlannedStart, before.PlannedEnd, before.UpdatedAt), (after.PlannedStart, after.PlannedEnd, after.UpdatedAt));
        await AssertBlock(a, Today(10), Today(11, 30));
        await AssertBlock(b, Today(11, 45), Today(13, 15));
        await AssertNoBlocks(late);
    }

    [Fact]
    public async Task A_change_to_another_field_leaves_the_plan_alone()
    {
        var (a, _, _) = await PlannedDayAsync();
        var late = await AddedAfterThePlanAsync();

        var after = await (await bot.ApiAsync()).PutAsync<TaskDto>($"/api/tasks/{a.Id}", new
        {
            title = "Hesabat (yeni ad)", priority = "Low", dueAt = a.DueAt, tags = Array.Empty<string>(), recurrence = "None"
        });

        Assert.Equal("Hesabat (yeni ad)", after.Title);
        await AssertBlock(a, Today(10), Today(11, 30));
        await AssertNoBlocks(late);
    }

    [Fact]
    public async Task A_change_that_hits_the_daily_limit_leaves_the_task_without_a_block()
    {
        var (a, b, c) = await PlannedDayAsync();

        await (await bot.ApiAsync()).PutAsync<TaskDto>($"/api/tasks/{c.Id}", new
        {
            title = c.Title, priority = "High", dueAt = c.DueAt, tags = Array.Empty<string>(), recurrence = "None", kind = "Deep"
        }); // a third 🎯: the two 🎯 blocks keep their places, even though they rank lower

        await AssertNoBlocks(c);
        await AssertBlock(a, Today(10), Today(11, 30));
        await AssertBlock(b, Today(11, 45), Today(13, 15));
    }

    // ── Not today's task any more: no plan query at all ─────────────────────

    /// <summary>
    /// The two plan queries (is there a plan today? / the other blocks) both
    /// look for blocks from the start of today; no other query of these
    /// actions does.
    /// </summary>
    private int PlanQueries() => bot.Sql.Commands.Count(c => c.Contains("\"PlannedStart\" >="));

    [Fact]
    public async Task Moving_to_tomorrow_sends_no_plan_query_and_keeps_the_other_blocks()
    {
        var (a, b, c) = await PlannedDayAsync();

        bot.Sql.Clear();
        await bot.PressAsync($"t:{a.Id}");

        Assert.NotEmpty(bot.Sql.Commands);  // the press did reach the database
        Assert.Equal(0, PlanQueries());
        await AssertNoBlocks(a);
        await AssertBlock(b, Today(11, 45), Today(13, 15));
        await AssertBlock(c, Today(15), Today(15, 30));

        // The probe works: a change that keeps the task in today asks both.
        bot.Sql.Clear();
        await Put(c, dueAt: Today(12));
        Assert.Equal(2, PlanQueries());
    }

    [Fact]
    public async Task Moving_the_rest_to_tomorrow_sends_no_plan_query()
    {
        var (a, b, c) = await PlannedDayAsync();

        bot.Sql.Clear();
        await bot.PressAsync($"r:{bot.TodayLocal:yyyy-MM-dd}");

        Assert.Equal(0, PlanQueries());
        await AssertNoBlocks(a, b, c);
    }

    [Fact]
    public async Task Removing_the_deadline_only_clears_the_block()
    {
        var (a, b, c) = await PlannedDayAsync();

        bot.Sql.Clear();
        await (await bot.ApiAsync()).PutAsync<TaskDto>($"/api/tasks/{c.Id}", new
        {
            title = c.Title, priority = "Medium", dueAt = (DateTime?)null, tags = Array.Empty<string>(), recurrence = "None"
        });

        Assert.Equal(0, PlanQueries());
        await AssertNoBlocks(c);
        await AssertBlock(a, Today(10), Today(11, 30));
        await AssertBlock(b, Today(11, 45), Today(13, 15));
    }
}
