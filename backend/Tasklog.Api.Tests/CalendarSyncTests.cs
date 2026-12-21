using Microsoft.EntityFrameworkCore;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Calendar;
using Tasklog.Api.Features.Tasks;

namespace Tasklog.Api.Tests;

/// <summary>Plan blocks as Google Calendar events: create, PATCH, delete, ✅, failures.</summary>
public sealed class CalendarSyncTests(CalendarApp app) : IClassFixture<CalendarApp>
{
    private DateTime Today(int hour, int minute = 0) => BotApp.Local(app.TodayLocal, hour, minute);

    private async Task NewDayAsync()
    {
        var api = await app.ApiAsync();
        foreach (var t in await api.GetAsync<List<TaskDto>>("/api/tasks?status=all"))
            await api.DeleteAsync($"/api/tasks/{t.Id}");
        await app.DisconnectAsync();
        app.Google.Reset();
        app.MoveToNextDayAt(9, 0);
        await app.ConnectAsync();
        app.Google.ClearCalls();
        app.Telegram.Clear();
    }

    private async Task<TaskDto> Create(string title, string kind) =>
        await (await app.ApiAsync()).PostAsync<TaskDto>("/api/tasks", new { title, kind, dueAt = Today(23, 59) });

    private Task<TaskItem> Load(Guid id) => app.DbAsync(db => db.Tasks.AsNoTracking().SingleAsync(t => t.Id == id));

    /// <summary>🎯 Hesabat 10:00–11:30, ⚡ Banka zəng 15:00–15:30, both in the calendar.</summary>
    private async Task<(TaskDto Deep, TaskDto Quick)> PlannedDayAsync()
    {
        await NewDayAsync();
        var deep = await Create("Hesabat", "Deep");
        var quick = await Create("Banka zəng", "Quick");
        await app.SayAsync("/plan");
        app.Google.ClearCalls();
        return (deep, quick);
    }

    [Fact]
    public async Task Planning_creates_one_event_per_block_with_our_marker()
    {
        var (deep, quick) = await PlannedDayAsync();

        var d = app.Google.BlockOf(deep.Id)!;
        Assert.Equal(("🎯 Hesabat", "9", Today(10), Today(11, 30)), (d.Summary, d.ColorId, d.StartUtc, d.EndUtc));
        Assert.Equal("tasklog", d.Private["managed_by"]);
        Assert.Equal("https://tasklog.test/", d.Description);
        var q = app.Google.BlockOf(quick.Id)!;
        Assert.Equal(("⚡ Banka zəng", "5", Today(15), Today(15, 30)), (q.Summary, q.ColorId, q.StartUtc, q.EndUtc));

        Assert.Equal(d.Id, (await Load(deep.Id)).CalendarEventId);
        Assert.Equal(q.Id, (await Load(quick.Id)).CalendarEventId);
    }

    [Fact]
    public async Task Planning_again_changes_nothing_in_the_calendar()
    {
        await PlannedDayAsync();

        await app.SayAsync("/plan");

        Assert.DoesNotContain(app.Google.Calls, c => c is "insert" or "patch" or "delete");
        Assert.Equal(2, app.Google.Blocks.Count);
    }

    [Fact]
    public async Task A_new_estimate_patches_the_same_event()
    {
        var (deep, _) = await PlannedDayAsync();
        var eventId = app.Google.BlockOf(deep.Id)!.Id;

        await (await app.ApiAsync()).PutAsync<TaskDto>($"/api/tasks/{deep.Id}", new
        {
            title = deep.Title, priority = "Medium", dueAt = deep.DueAt, tags = Array.Empty<string>(), recurrence = "None",
            kind = "Deep", estimateMinutes = 60
        });

        var e = app.Google.BlockOf(deep.Id)!;
        Assert.Equal(eventId, e.Id);
        Assert.Equal((Today(10), Today(11)), (e.StartUtc, e.EndUtc));
        Assert.Contains("patch", app.Google.Calls);
    }

    [Fact]
    public async Task A_new_kind_patches_the_title_and_the_colour()
    {
        var (_, quick) = await PlannedDayAsync();

        await app.PressAsync($"k:{quick.Id}"); // ⚡ → 🎯: a 🎯 block now, 11:45–13:15

        var e = app.Google.BlockOf(quick.Id)!;
        Assert.Equal(("🎯 Banka zəng", "9", Today(11, 45)), (e.Summary, e.ColorId, e.StartUtc));
    }

    [Fact]
    public async Task Moving_to_tomorrow_deletes_the_event()
    {
        var (deep, quick) = await PlannedDayAsync();

        await app.PressAsync($"t:{deep.Id}");

        Assert.Null(app.Google.BlockOf(deep.Id));
        Assert.Null((await Load(deep.Id)).CalendarEventId);
        Assert.NotNull(app.Google.BlockOf(quick.Id)); // the other block stays
    }

    [Fact]
    public async Task Deleting_the_task_deletes_the_event()
    {
        var (deep, _) = await PlannedDayAsync();

        await (await app.ApiAsync()).DeleteAsync($"/api/tasks/{deep.Id}");

        Assert.Null(app.Google.BlockOf(deep.Id));
        Assert.Contains("delete", app.Google.Calls);
    }

    [Fact]
    public async Task A_completed_task_keeps_its_event_with_a_tick()
    {
        var (deep, _) = await PlannedDayAsync();

        await app.PressAsync($"d:{deep.Id}");

        var e = app.Google.BlockOf(deep.Id)!;
        Assert.Equal(("✅ 🎯 Hesabat", Today(10), Today(11, 30)), (e.Summary, e.StartUtc, e.EndUtc));
        Assert.Null((await Load(deep.Id)).CalendarEventId);
        Assert.DoesNotContain("delete", app.Google.Calls);

        // Later syncs leave the ticked event alone.
        app.Google.ClearCalls();
        await app.SayAsync("/plan");
        Assert.DoesNotContain(app.Google.Calls, c => c is "patch" or "delete");
    }

    [Fact]
    public async Task A_task_without_a_block_never_calls_google()
    {
        await PlannedDayAsync();
        var later = await (await app.ApiAsync()).PostAsync<TaskDto>("/api/tasks", new { title = "Plansız iş" });

        await app.PressAsync($"d:{later.Id}");
        await (await app.ApiAsync()).DeleteAsync($"/api/tasks/{later.Id}");

        Assert.Empty(app.Google.Calls);
    }

    [Fact]
    public async Task A_google_failure_keeps_the_plan_and_the_next_sync_repairs_the_calendar()
    {
        await NewDayAsync();
        var deep = await Create("Hesabat", "Deep");
        app.Google.WriteFailure = new GoogleApiException("events.insert", 503, "UNAVAILABLE");

        await app.SayAsync("/plan");

        var stored = await Load(deep.Id);
        Assert.Equal(Today(10), stored.PlannedStart); // the database change stays
        Assert.Null(stored.CalendarEventId);
        Assert.Contains("Bu günün planı", app.Telegram.Sent[^1].Text); // the bot answered as usual
        var row = await app.DbAsync(db => db.CalendarConnections.AsNoTracking().SingleAsync());
        Assert.Equal("Google events.insert failed (503): UNAVAILABLE", row.LastError);

        app.Google.WriteFailure = null;
        await app.SayAsync("/plan");

        Assert.Equal(Today(10), app.Google.BlockOf(deep.Id)!.StartUtc);
        Assert.Null((await app.DbAsync(db => db.CalendarConnections.AsNoTracking().SingleAsync())).LastError);
    }

    public static TheoryData<string> DeletedWays => ["404", "cancelled"];

    [Theory]
    [MemberData(nameof(DeletedWays))]
    public async Task An_event_deleted_in_google_means_the_block_is_not_wanted(string how)
    {
        var (deep, quick) = await PlannedDayAsync();
        var eventId = app.Google.BlockOf(deep.Id)!.Id;
        if (how == "404") app.Google.Remove(eventId);
        else app.Google.Cancel(eventId);

        await app.SayAsync("/plan");

        var stored = await Load(deep.Id);
        Assert.Equal((null, null, null), (stored.PlannedStart, stored.PlannedEnd, stored.CalendarEventId));
        Assert.DoesNotContain("insert", app.Google.Calls);  // not made again
        Assert.Equal(Today(15), (await Load(quick.Id)).PlannedStart); // the other block stays
        var text = app.Telegram.Sent[^1].Text!;
        Assert.DoesNotContain("🎯 Hesabat", text);
        Assert.Contains("+1 iş vaxtsız qaldı: bloku təqvimdə silinib", text);

        // No history entry, no UpdatedAt change: a plan change like the others.
        Assert.Empty(await app.DbAsync(db => db.ActivityEntries.Where(a => a.TaskId == deep.Id && a.Action == ActivityAction.Updated).ToListAsync()));
    }

    [Fact]
    public async Task Deleted_by_a_sync_from_another_change_too()
    {
        var (deep, quick) = await PlannedDayAsync();
        app.Google.Cancel(app.Google.BlockOf(deep.Id)!.Id);

        await app.PressAsync($"t:{quick.Id}"); // any change that syncs

        Assert.Null((await Load(deep.Id)).PlannedStart);
        Assert.DoesNotContain("insert", app.Google.Calls);
    }

    [Fact]
    public async Task An_event_moved_by_hand_to_another_day_is_brought_back()
    {
        var (deep, _) = await PlannedDayAsync();
        var eventId = app.Google.BlockOf(deep.Id)!.Id;
        app.Google.MoveTo(eventId, Today(10).AddDays(1), Today(11, 30).AddDays(1));

        await app.SayAsync("/plan");

        var e = app.Google.BlockOf(deep.Id)!;
        Assert.Equal((eventId, Today(10)), (e.Id, e.StartUtc));
        Assert.Equal(Today(10), (await Load(deep.Id)).PlannedStart);
    }

    [Fact]
    public async Task A_block_that_never_got_an_event_gets_one()
    {
        await NewDayAsync();
        var deep = await Create("Hesabat", "Deep");
        app.Google.WriteFailure = new GoogleApiException("events.insert", 503, "UNAVAILABLE");
        await app.SayAsync("/plan");
        Assert.Null((await Load(deep.Id)).CalendarEventId);
        app.Google.WriteFailure = null;

        await app.SayAsync("/plan");

        Assert.Equal(Today(10), app.Google.BlockOf(deep.Id)!.StartUtc);
        Assert.DoesNotContain("get", app.Google.Calls); // nothing to look up: no event id
    }

    [Fact]
    public async Task After_a_deleted_block_the_next_planning_may_place_the_task_again()
    {
        var (deep, _) = await PlannedDayAsync();
        app.Google.Remove(app.Google.BlockOf(deep.Id)!.Id);
        await app.SayAsync("/plan"); // the block goes

        await app.SayAsync("/plan"); // a new plan

        Assert.Equal(Today(10), (await Load(deep.Id)).PlannedStart);
        Assert.NotNull(app.Google.BlockOf(deep.Id));
    }
}
