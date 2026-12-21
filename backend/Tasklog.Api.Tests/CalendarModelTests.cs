using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Tasklog.Api.Data;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Activity;
using Tasklog.Api.Features.Tasks;

namespace Tasklog.Api.Tests;

/// <summary>The calendar's stored data: the event link is bookkeeping, the connection row is seeded.</summary>
public sealed class CalendarModelTests(TasklogApp app) : IClassFixture<TasklogApp>
{
    [Fact]
    public async Task The_event_id_is_bookkeeping_no_history_and_no_UpdatedAt()
    {
        var client = await app.LoggedInAsync();
        var task = await client.PostAsync<TaskDto>("/api/tasks", new { title = "Təqvimdə görünən iş" });

        app.Clock.Advance(TimeSpan.FromMinutes(5)); // a real edit now would move UpdatedAt
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var entity = await db.Tasks.SingleAsync(t => t.Id == task.Id);
            entity.CalendarEventId = "evt_123";
            await db.SaveChangesAsync();
        }

        using (var scope = app.Services.CreateScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Tasks.AsNoTracking().SingleAsync(t => t.Id == task.Id);
            Assert.Equal("evt_123", stored.CalendarEventId);
            Assert.Equal(task.UpdatedAt, stored.UpdatedAt);
        }

        var history = await client.GetAsync<ActivityPageDto>($"/api/activity?taskId={task.Id}");
        Assert.Equal(ActivityAction.Created, Assert.Single(history.Items).Action);
    }

    [Fact]
    public async Task The_connection_row_exists_and_starts_empty()
    {
        using var scope = app.Services.CreateScope();
        var row = await scope.ServiceProvider.GetRequiredService<AppDbContext>().CalendarConnections.SingleAsync();
        Assert.Equal(CalendarConnection.SingletonId, row.Id);
        Assert.Null(row.ProtectedRefreshToken);
        Assert.Null(row.ConnectedAt);
    }
}
