using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Calendar;
using Tasklog.Api.Features.Tasks;

namespace Tasklog.Api.Tests;

/// <summary>A new meeting during the day: the check every 20 minutes.</summary>
public sealed class CalendarConflictTests(CalendarApp app) : IClassFixture<CalendarApp>
{
    private DateTime Today(int hour, int minute = 0) => BotApp.Local(app.TodayLocal, hour, minute);

    private Task<TaskItem> Load(Guid id) => app.DbAsync(db => db.Tasks.AsNoTracking().SingleAsync(t => t.Id == id));

    private async Task AssertBlock(TaskDto task, DateTime start, DateTime end)
    {
        var stored = await Load(task.Id);
        Assert.Equal((start, end), (stored.PlannedStart, stored.PlannedEnd));
    }

    /// <summary>
    /// A later day: 🎯 Hesabat 10:00–11:30 and ⚡ Banka zəng 15:00–15:30
    /// planned at 09:00 and in the calendar; the clock then at 09:20.
    /// </summary>
    private async Task<(TaskDto Deep, TaskDto Quick)> PlannedDayAsync()
    {
        var api = await app.ApiAsync();
        foreach (var t in await api.GetAsync<List<TaskDto>>("/api/tasks?status=all"))
            await api.DeleteAsync($"/api/tasks/{t.Id}");
        await app.DisconnectAsync();
        app.Google.Reset();
        app.MoveToNextDayAt(9, 0);
        await app.ConnectAsync();
        await app.DbAsync(db => db.BotStates.ExecuteUpdateAsync(s => s.SetProperty(b => b.LinkedChatId, BotApp.ChatId)));

        var deep = await api.PostAsync<TaskDto>("/api/tasks", new { title = "Hesabat", kind = "Deep", dueAt = Today(23, 59) });
        var quick = await api.PostAsync<TaskDto>("/api/tasks", new { title = "Banka zəng", kind = "Quick", dueAt = Today(23, 59) });
        await app.SayAsync("/plan");
        await AssertBlock(deep, Today(10), Today(11, 30));
        await AssertBlock(quick, Today(15), Today(15, 30));

        app.Clock.SetUtcNow(Today(9, 20));
        app.Google.ClearCalls();
        app.Telegram.Clear();
        app.Sql.Clear();
        return (deep, quick);
    }

    [Fact]
    public async Task No_clash_means_no_database_query_at_all()
    {
        var (deep, _) = await PlannedDayAsync();
        app.Google.AddMeeting("Uzaqdakı görüş", Today(18), Today(19));

        var moved = await app.Watcher().CheckAsync(CancellationToken.None);

        Assert.Equal(0, moved);
        Assert.Contains("list", app.Google.Calls); // Google was read…
        Assert.Empty(app.Sql.Commands);            // …the database was not
        Assert.Empty(app.Telegram.Sent);
        await AssertBlock(deep, Today(10), Today(11, 30));
    }

    [Fact]
    public async Task A_clash_moves_only_that_block_and_tells_when_it_is_soon()
    {
        var (deep, quick) = await PlannedDayAsync();
        app.Google.AddMeeting("Təcili görüş", Today(10, 30), Today(11));

        var moved = await app.Watcher().CheckAsync(CancellationToken.None);

        Assert.Equal(1, moved);
        await AssertBlock(deep, Today(11, 5), Today(12, 35)); // after the meeting and its 5-minute margin
        await AssertBlock(quick, Today(15), Today(15, 30));   // untouched
        Assert.Equal((Today(11, 5), Today(12, 35)), (app.Google.BlockOf(deep.Id)!.StartUtc, app.Google.BlockOf(deep.Id)!.EndUtc));

        // 10:00 is within two hours of 09:20: a message, with the times only (no meeting title).
        var text = Assert.Single(app.Telegram.Sent).Text;
        Assert.Equal("📅 Yeni görüş: 10:30–11:00. 🎯 Hesabat 11:05–12:35-a keçdi.", text);
    }

    [Fact]
    public async Task A_later_block_moves_silently()
    {
        var (deep, quick) = await PlannedDayAsync();
        app.Google.AddMeeting("Günorta görüşü", Today(15), Today(15, 30));

        await app.Watcher().CheckAsync(CancellationToken.None);

        await AssertBlock(quick, Today(15, 35), Today(16, 5));
        await AssertBlock(deep, Today(10), Today(11, 30));
        Assert.Empty(app.Telegram.Sent); // 15:00 is more than two hours away
    }

    [Fact]
    public async Task A_block_that_should_have_started_counts_as_soon()
    {
        var (deep, _) = await PlannedDayAsync();
        app.Clock.SetUtcNow(Today(10, 10)); // the block is running
        app.Google.AddMeeting("Ani zəng", Today(10, 30), Today(11));

        await app.Watcher().CheckAsync(CancellationToken.None);

        Assert.Equal(Today(11, 5), (await Load(deep.Id)).PlannedStart);
        Assert.Single(app.Telegram.Sent);
    }

    [Fact]
    public async Task No_room_left_today_is_said_and_the_block_is_gone()
    {
        var (deep, _) = await PlannedDayAsync();
        app.Google.AddMeeting("Bütün günlük seminar", Today(9, 30), Today(21, 30));

        await app.Watcher().CheckAsync(CancellationToken.None);

        Assert.Null((await Load(deep.Id)).PlannedStart);
        Assert.Null(app.Google.BlockOf(deep.Id));
        Assert.Equal("📅 Yeni görüş: 09:30–21:30. 🎯 Hesabat üçün bu gün yer qalmadı.", app.Telegram.Sent[0].Text);
    }

    [Fact]
    public async Task After_a_restart_the_blocks_are_read_from_the_database_once()
    {
        await PlannedDayAsync();
        app.Factory.Services.GetRequiredService<TodayBlocks>().Forget(); // as after a restart
        var watcher = app.Watcher();

        await watcher.CheckAsync(CancellationToken.None);
        Assert.Single(app.Sql.Commands); // the one read

        app.Sql.Clear();
        await watcher.CheckAsync(CancellationToken.None);
        Assert.Empty(app.Sql.Commands);
    }

    [Fact]
    public async Task Outside_08_30_to_21_00_nothing_is_checked()
    {
        await PlannedDayAsync();
        app.Clock.SetUtcNow(Today(21, 15));

        await app.Watcher().CheckAsync(CancellationToken.None);

        Assert.Empty(app.Google.Calls);
        Assert.Empty(app.Sql.Commands);
    }

    [Fact]
    public async Task Not_connected_nothing_is_checked()
    {
        await PlannedDayAsync();
        await app.DisconnectAsync();
        app.Google.ClearCalls();
        app.Sql.Clear();

        await app.Watcher().CheckAsync(CancellationToken.None);

        Assert.Empty(app.Google.Calls);
        Assert.Empty(app.Sql.Commands);
    }

    [Fact]
    public async Task A_day_without_a_plan_reads_nothing_from_google()
    {
        await PlannedDayAsync();
        app.MoveToNextDayAt(10, 0); // a new day: no blocks today
        app.Google.ClearCalls();
        app.Sql.Clear();

        await app.Watcher().CheckAsync(CancellationToken.None);

        Assert.Empty(app.Google.Calls);
        Assert.Empty(app.Sql.Commands);
    }
}
