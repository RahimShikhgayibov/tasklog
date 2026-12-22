using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Tasklog.Api.Data;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Activity;
using Tasklog.Api.Features.Tasks;

namespace Tasklog.Api.Tests;

/// <summary>Kind, estimate and the planner's fields through the API and in the history.</summary>
public sealed class TaskKindTests(TasklogApp app) : IClassFixture<TasklogApp>
{
    private static Task<ActivityPageDto> History(HttpClient client, Guid taskId) =>
        client.GetAsync<ActivityPageDto>($"/api/activity?taskId={taskId}");

    /// <summary>A PUT body the way a client from before this change sends it: no kind, no estimate.</summary>
    private static object OldClientPut(TaskDto t, string priority) => new
    {
        title = t.Title,
        description = t.Description,
        priority,
        dueAt = t.DueAt,
        categoryId = t.CategoryId,
        tags = t.Tags,
        recurrence = t.Recurrence
    };

    [Fact]
    public async Task Kind_and_estimate_are_created_and_changed()
    {
        var client = await app.LoggedInAsync();

        var plain = await client.PostAsync<TaskDto>("/api/tasks", new { title = "Adi iş" });
        Assert.Equal(TaskKind.Quick, plain.Kind);
        Assert.Null(plain.EstimateMinutes);
        Assert.Null(plain.PlannedStart);

        var deep = await client.PostAsync<TaskDto>("/api/tasks", new { title = "Arxitektura", kind = "Deep", estimateMinutes = 120 });
        Assert.Equal(TaskKind.Deep, deep.Kind);
        Assert.Equal(120, deep.EstimateMinutes);

        var changed = await client.PutAsync<TaskDto>($"/api/tasks/{deep.Id}", new
        {
            title = deep.Title, priority = "Medium", tags = Array.Empty<string>(), recurrence = "None",
            kind = "Quick", estimateMinutes = 45
        });
        Assert.Equal(TaskKind.Quick, changed.Kind);
        Assert.Equal(45, changed.EstimateMinutes);
    }

    [Fact]
    public async Task A_put_without_kind_and_estimate_keeps_them()
    {
        var client = await app.LoggedInAsync();
        var task = await client.PostAsync<TaskDto>("/api/tasks", new { title = "Köhnə klient", kind = "Deep", estimateMinutes = 60 });

        var after = await client.PutAsync<TaskDto>($"/api/tasks/{task.Id}", OldClientPut(task, "High"));

        Assert.Equal(Priority.High, after.Priority);
        Assert.Equal(TaskKind.Deep, after.Kind);
        Assert.Equal(60, after.EstimateMinutes);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(481)]
    public async Task An_estimate_outside_5_to_480_is_refused(int minutes)
    {
        var client = await app.LoggedInAsync();

        var create = await client.PostAsJsonAsync("/api/tasks", new { title = "Səhv müddət", estimateMinutes = minutes }, TasklogApp.Json);
        Assert.Equal(HttpStatusCode.BadRequest, create.StatusCode);

        var task = await client.PostAsync<TaskDto>("/api/tasks", new { title = "Düz müddət" });
        var update = await client.PutAsJsonAsync($"/api/tasks/{task.Id}", new
        {
            title = task.Title, priority = "Medium", tags = Array.Empty<string>(), recurrence = "None", estimateMinutes = minutes
        }, TasklogApp.Json);
        Assert.Equal(HttpStatusCode.BadRequest, update.StatusCode);
    }

    [Fact]
    public async Task Kind_and_estimate_changes_are_in_the_history_but_planned_times_are_not()
    {
        var client = await app.LoggedInAsync();
        var task = await client.PostAsync<TaskDto>("/api/tasks", new { title = "Tarixçə yoxlaması" });

        await client.PutAsync<TaskDto>($"/api/tasks/{task.Id}", new
        {
            title = task.Title, priority = "Medium", tags = Array.Empty<string>(), recurrence = "None",
            kind = "Deep", estimateMinutes = 90
        });

        // The planner writes its block straight to the entity, as DayPlanService does.
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var entity = await db.Tasks.FindAsync(task.Id);
            entity!.PlannedStart = app.TodayUtc.AddHours(10);
            entity.PlannedEnd = app.TodayUtc.AddHours(11);
            await db.SaveChangesAsync();
        }

        var history = await History(client, task.Id);
        Assert.Equal([ActivityAction.Updated, ActivityAction.Created], history.Items.Select(e => e.Action).ToArray());
        var update = history.Items[0];
        Assert.Contains(new FieldChange("Kind", "Quick", "Deep"), update.Changes);
        Assert.Contains(new FieldChange("EstimateMinutes", null, "90"), update.Changes);
        Assert.DoesNotContain(update.Changes, c => c.Field.StartsWith("Planned"));

        var reloaded = await client.GetAsync<TaskDto>($"/api/tasks/{task.Id}");
        Assert.Equal(app.TodayUtc.AddHours(10), reloaded.PlannedStart);
    }

    [Fact]
    public async Task Completing_keeps_the_plan_and_the_next_occurrence_keeps_kind_and_estimate_without_a_block()
    {
        var client = await app.LoggedInAsync();
        var task = await client.PostAsync<TaskDto>("/api/tasks", new
        {
            title = "Hər gün fokus", recurrence = "Daily", kind = "Deep", estimateMinutes = 60,
            dueAt = app.TodayUtc.AddHours(15)
        });
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var entity = await db.Tasks.FindAsync(task.Id);
            entity!.PlannedStart = app.TodayUtc.AddHours(10);
            entity.PlannedEnd = app.TodayUtc.AddHours(11);
            await db.SaveChangesAsync();
        }

        var result = await client.PostAsync<CompleteTaskResponse>($"/api/tasks/{task.Id}/complete");

        Assert.Equal((app.TodayUtc.AddHours(10), app.TodayUtc.AddHours(11)), (result.Task.PlannedStart, result.Task.PlannedEnd));
        Assert.Equal((null, null), (result.NextOccurrence!.PlannedStart, result.NextOccurrence.PlannedEnd));
        Assert.Equal(TaskKind.Deep, result.NextOccurrence!.Kind);
        Assert.Equal(60, result.NextOccurrence.EstimateMinutes);
    }
}
