using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Tasklog.Api.Features.Calendar;
using Tasklog.Api.Features.Tasks;

namespace Tasklog.Api.Tests;

/// <summary>The user revoked the app at Google (or the token expired): invalid_grant.</summary>
public sealed class CalendarRevokedTests(CalendarApp app) : IClassFixture<CalendarApp>
{
    private DateTime Today(int hour, int minute = 0) => BotApp.Local(app.TodayLocal, hour, minute);

    [Fact]
    public async Task Invalid_grant_deletes_the_token_stores_the_error_and_tells_telegram_once()
    {
        app.MoveToNextDayAt(9, 0);
        await app.ConnectAsync();
        await app.DbAsync(db => db.BotStates.ExecuteUpdateAsync(s => s.SetProperty(b => b.LinkedChatId, BotApp.ChatId)));
        await (await app.ApiAsync()).PostAsync<TaskDto>("/api/tasks", new { title = "Hesabat", kind = "Deep", dueAt = Today(23, 59) });
        app.Clock.Advance(TimeSpan.FromHours(1)); // the access token from the connect has run out
        app.Google.RefreshFailure = new GoogleApiException("token refresh", 400, "invalid_grant");
        app.Telegram.Clear();

        await app.SayAsync("/plan");

        // Planning went on without the calendar.
        Assert.Contains("Bu günün planı", app.Telegram.Sent[^1].Text);
        var row = await app.DbAsync(db => db.CalendarConnections.AsNoTracking().SingleAsync());
        Assert.Null(row.ProtectedRefreshToken);
        Assert.Equal(CalendarAccess.RevokedError, row.LastError);
        Assert.NotNull(row.LastErrorNotifiedAt);
        var warning = Assert.Single(app.Telegram.Sent, m => m.Text!.Contains("bağlantısı kəsildi"));
        Assert.Equal("⚠️ Google Calendar bağlantısı kəsildi, yenidən qoş: https://tasklog.test/api/calendar/connect", warning.Text);

        // Again: nothing more (the token is gone, Google is not asked).
        await app.SayAsync("/plan");
        Assert.Single(app.Telegram.Sent, m => m.Text!.Contains("bağlantısı kəsildi"));

        // Even if a token were back without a new consent (say, another instance wrote it): no second message.
        var protector = app.Factory.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector(CalendarAccess.TokenPurpose);
        await app.DbAsync(db => db.CalendarConnections.ExecuteUpdateAsync(s =>
            s.SetProperty(c => c.ProtectedRefreshToken, protector.Protect(FakeGoogleCalendarClient.RefreshToken))));
        app.Factory.Services.GetRequiredService<CalendarAccess>().ForgetLoaded();
        await app.SayAsync("/plan");
        Assert.Single(app.Telegram.Sent, m => m.Text!.Contains("bağlantısı kəsildi"));

        var status = await (await app.ApiAsync()).GetAsync<CalendarStatusDto>("/api/calendar/status");
        Assert.False(status.Connected);
        Assert.Equal(CalendarAccess.RevokedError, status.LastError);
    }

    [Fact]
    public async Task A_new_connect_clears_the_error_and_allows_a_new_warning()
    {
        await app.ConnectAsync();

        var row = await app.DbAsync(db => db.CalendarConnections.AsNoTracking().SingleAsync());
        Assert.Null(row.LastError);
        Assert.Null(row.LastErrorNotifiedAt);
    }
}
