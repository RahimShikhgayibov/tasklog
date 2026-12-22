using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Tasklog.Api.Data;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Areas;
using Tasklog.Api.Features.Categories;
using Tasklog.Api.Features.Export;
using Tasklog.Api.Features.Tasks;

namespace Tasklog.Api.Tests;

/// <summary>The one-time step that makes the first areas. Every test starts from its own set of categories.</summary>
public sealed class AreasDataStepTests(TasklogApp app) : IClassFixture<TasklogApp>
{
    private static readonly string[] Defaults = ["İş", "Təhsil", "Şəxsi", "Layihələr"];

    [Fact]
    public async Task Starting_the_app_on_an_empty_database_makes_six_categories_and_three_areas()
    {
        await using var fresh = new TasklogApp();
        try
        {
            using var scope = fresh.Services.CreateScope(); // starts the app
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal(6, await db.Categories.CountAsync());
            await AssertThreeAreas(db);
            Assert.Equal(DataSteps.AreasV1, (await db.DataSteps.SingleAsync()).Name);
        }
        finally
        {
            await ((IAsyncLifetime)fresh).DisposeAsync();
        }
    }

    [Fact]
    public Task The_four_default_categories_become_six_with_three_areas() => WithCategories(Defaults, async db =>
    {
        await Run(db);

        var categories = await db.Categories.ToDictionaryAsync(c => c.Name, c => c.Color);
        Assert.Equal(6, categories.Count);
        Assert.Equal("#DB2777", categories["Sağlamlıq"]);
        Assert.Equal("#4D7C0F", categories["İdman"]);
        await AssertThreeAreas(db);
    });

    [Fact]
    public Task The_second_run_changes_nothing() => WithCategories(Defaults, async db =>
    {
        await Run(db);
        var before = await Snapshot(db);

        await Run(db);

        Assert.Equal(before, await Snapshot(db));
    });

    [Fact]
    public Task What_the_user_undid_does_not_come_back() => WithCategories(Defaults, async db =>
    {
        await Run(db);
        db.Areas.Remove(await db.Areas.SingleAsync(a => a.Icon == "heart"));
        (await db.Categories.SingleAsync(c => c.Name == "İdman")).Name = "Qaçış";
        await db.SaveChangesAsync();
        var before = await Snapshot(db);

        await Run(db);

        Assert.Equal(before, await Snapshot(db));
    });

    [Fact]
    public Task Existing_categories_are_used_whatever_their_case() => WithCategories([.. Defaults, "sağlamlıq", " İDMAN "], async db =>
    {
        await Run(db);

        Assert.Equal(6, await db.Categories.CountAsync());
        Assert.Equal(["sağlamlıq", " İDMAN ", "Təhsil"], (await AreaEndpoints.ListAsync(db, default)).Select(a => a.Name));
    });

    [Fact]
    public Task Without_Təhsil_its_area_is_left_out() => WithCategories(["İş", "Universitet"], async db =>
    {
        await Run(db);

        Assert.Equal(["Sağlamlıq", "İdman"], (await AreaEndpoints.ListAsync(db, default)).Select(a => a.Name));
        Assert.Equal(4, await db.Categories.CountAsync());
        Assert.True(await db.DataSteps.AnyAsync(s => s.Name == DataSteps.AreasV1));
    });

    private static async Task AssertThreeAreas(AppDbContext db) =>
        Assert.Equal(
            [("Sağlamlıq", "heart", 1), ("İdman", "pulse", 2), ("Təhsil", "book", 3)],
            (await AreaEndpoints.ListAsync(db, default)).Select(a => (a.Name, a.Icon, a.Order)));

    private Task Run(AppDbContext db)
    {
        db.ChangeTracker.Clear(); // like a new start
        return DataSteps.AreasV1Async(db, app.Clock, NullLogger.Instance);
    }

    private static async Task<string> Snapshot(AppDbContext db) => JsonSerializer.Serialize(new
    {
        Categories = await db.Categories.AsNoTracking().OrderBy(c => c.Id).ToListAsync(),
        Areas = await db.Areas.AsNoTracking().OrderBy(a => a.Id).ToListAsync(),
        Steps = await db.DataSteps.AsNoTracking().ToListAsync()
    });

    private async Task WithCategories(string[] names, Func<AppDbContext, Task> test)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Areas.ExecuteDeleteAsync();
        await db.DataSteps.ExecuteDeleteAsync();
        await db.Categories.ExecuteDeleteAsync();
        db.Categories.AddRange(names.Select(n => new Category { Name = n, Color = "#123456" }));
        await db.SaveChangesAsync();
        await test(db);
    }
}

public sealed class AreaTests(TasklogApp app) : IClassFixture<TasklogApp>
{
    private static Task<List<AreaDto>> Areas(HttpClient client) => client.GetAsync<List<AreaDto>>("/api/areas");

    private static Task<CategoryDto> NewCategory(HttpClient client, string name) =>
        client.PostAsync<CategoryDto>("/api/categories", new { name, color = "#123456" });

    [Fact]
    public async Task Areas_need_a_login()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Anonymous().GetAsync("/api/areas")).StatusCode);
    }

    [Fact]
    public async Task A_category_becomes_an_area_at_the_end_of_the_list()
    {
        var client = await app.LoggedInAsync();
        var category = await NewCategory(client, "Musiqi");
        var last = (await Areas(client)).Max(a => a.Order);

        var response = await client.PostAsJsonAsync("/api/areas", new { categoryId = category.Id, icon = "target" });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var area = await response.ReadAsync<AreaDto>();
        Assert.Equal(new AreaDto(area.Id, category.Id, "Musiqi", "#123456", "target", last + 1), area);
        Assert.Equal(area, (await Areas(client)).Last());
        Assert.Equal($"/api/areas/{area.Id}", response.Headers.Location?.ToString());
    }

    [Fact]
    public async Task A_name_and_a_color_make_the_category_too()
    {
        var client = await app.LoggedInAsync();

        var area = await client.PostAsync<AreaDto>("/api/areas", new { name = " Maliyyə ", color = "#0F766E", icon = "bolt" });

        Assert.Equal(("Maliyyə", "#0F766E", "bolt"), (area.Name, area.Color, area.Icon));
        Assert.Contains(new CategoryDto(area.CategoryId, "Maliyyə", "#0F766E"),
            await client.GetAsync<List<CategoryDto>>("/api/categories"));
    }

    [Fact]
    public async Task Bad_requests_are_refused_and_create_nothing()
    {
        var client = await app.LoggedInAsync();
        var free = (await NewCategory(client, "Boş")).Id;
        var areas = await Areas(client);
        var categories = await client.GetAsync<List<CategoryDto>>("/api/categories");

        await Refused(new { icon = "heart" }, "categoryId", "Ya mövcud kateqoriya");
        await Refused(new { categoryId = free, name = "X", color = "#123456", icon = "heart" }, "categoryId", "Ya mövcud kateqoriya");
        await Refused(new { categoryId = Guid.NewGuid(), icon = "heart" }, "categoryId", "Kateqoriya tapılmadı.");
        await Refused(new { categoryId = free, icon = "star" }, "icon", "Yanlış ikon.");
        await Refused(new { categoryId = free }, "icon", "Yanlış ikon.");
        await Refused(new { name = "Yeni", color = "#123456", icon = "star" }, "icon", "Yanlış ikon.");
        await Refused(new { name = "İş", color = "#123456", icon = "heart" }, "name", "Bu adda kateqoriya artıq var.");
        await Refused(new { name = "Yeni", icon = "heart" }, "color", "Rəng #RRGGBB");
        await Refused(new { name = new string('a', 51), color = "#123456", icon = "heart" }, "name", "Ad 1–50 simvol");

        Assert.Equal(areas, await Areas(client));
        Assert.Equal(categories, await client.GetAsync<List<CategoryDto>>("/api/categories"));

        async Task Refused(object body, string field, string message)
        {
            var response = await client.PostAsJsonAsync("/api/areas", body);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var errors = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
            Assert.StartsWith(message, errors.GetProperty(field)[0].GetString());
        }
    }

    [Fact]
    public async Task A_category_is_an_area_only_once()
    {
        var client = await app.LoggedInAsync();
        var area = (await Areas(client))[0];

        var response = await client.PostAsJsonAsync("/api/areas", new { categoryId = area.CategoryId, icon = "heart" });

        await AssertConflict(response, "Bu kateqoriya artıq sahədir.");
    }

    [Fact]
    public async Task Taking_an_area_away_keeps_its_category_and_tasks()
    {
        var client = await app.LoggedInAsync();
        var category = await NewCategory(client, "Bağ");
        var area = await client.PostAsync<AreaDto>("/api/areas", new { categoryId = category.Id, icon = "heart" });
        var task = await client.PostAsync<TaskDto>("/api/tasks", new { title = "Gülləri sula", categoryId = category.Id });

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/areas/{area.Id}")).StatusCode);

        Assert.DoesNotContain(await Areas(client), a => a.Id == area.Id);
        Assert.Contains(category, await client.GetAsync<List<CategoryDto>>("/api/categories"));
        Assert.Equal(category.Id, (await client.GetAsync<TaskDto>($"/api/tasks/{task.Id}")).CategoryId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/areas/{area.Id}")).StatusCode);
    }

    [Fact]
    public async Task A_category_that_is_an_area_cannot_be_deleted()
    {
        var client = await app.LoggedInAsync();
        var area = await client.PostAsync<AreaDto>("/api/areas", new { name = "Səyahət", color = "#123456", icon = "target" });

        await AssertConflict(await client.DeleteAsync($"/api/categories/{area.CategoryId}"), "Bu kateqoriya sahədir. Əvvəl sahəni ləğv et.");

        await client.DeleteAsync($"/api/areas/{area.Id}");
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/categories/{area.CategoryId}")).StatusCode);
    }

    [Fact]
    public async Task Areas_are_in_the_backup()
    {
        var client = await app.LoggedInAsync();

        var export = await client.GetAsync<ExportDto>("/api/export");

        Assert.NotEmpty(export.Areas);
        Assert.Equal(await Areas(client), export.Areas);
    }

    [Fact]
    public async Task Todays_counts_per_category()
    {
        var client = await app.LoggedInAsync();
        // The user's day in Baku: 00:00–24:00 local = 20:00–20:00 UTC. The clock is at 13:00.
        var start = app.TodayUtc.AddHours(-4);
        var end = start.AddDays(1).AddSeconds(-1);
        var mixed = (await NewCategory(client, "Qarışıq")).Id;
        var onlyLate = (await NewCategory(client, "Gecikən")).Id;

        await New("bu gün", mixed, start.AddHours(18));
        await New("bu gün, saatı keçib", mixed, start);
        await New("günün sonu", mixed, end);
        await New("gecikən", mixed, start.AddSeconds(-1));
        await New("gələcək", mixed, end.AddMinutes(5));
        await New("tarixsiz", mixed, null);
        await Complete(await New("bu gün edildi", mixed, start.AddHours(12)));
        await Complete(await New("gecikən, bu gün edildi", mixed, start.AddDays(-2)));
        await New("yalnız gecikən", onlyLate, start.AddDays(-1));
        await New("kateqoriyasız", null, start.AddHours(18));
        // Completed one second before the user's day began.
        var yesterday = await New("dünən edildi", mixed, start.AddHours(12));
        await Complete(yesterday);
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.Tasks.SingleAsync(t => t.Id == yesterday)).CompletedAt = start.AddSeconds(-1);
            await db.SaveChangesAsync();
        }

        var counts = await client.GetAsync<TaskCountsDto>(
            $"/api/tasks/counts?todayStart={HttpTestExtensions.Iso(start)}&todayEnd={HttpTestExtensions.Iso(end)}");

        Assert.Equal(new TodayCountDto(Done: 2, Total: 5), counts.TodayByCategory![mixed]);
        Assert.False(counts.TodayByCategory.ContainsKey(onlyLate));
        Assert.Equal(6, counts.ByCategory[mixed]); // every open one, as before

        async Task<Guid> New(string title, Guid? categoryId, DateTime? dueAt) =>
            (await client.PostAsync<TaskDto>("/api/tasks", new { title, categoryId, dueAt })).Id;
        async Task Complete(Guid id) => await client.PostAsync<CompleteTaskResponse>($"/api/tasks/{id}/complete");
    }

    [Fact]
    public async Task Without_todayStart_the_answer_is_the_old_one()
    {
        var client = await app.LoggedInAsync();

        var counts = await client.GetAsync<JsonElement>($"/api/tasks/counts?todayEnd={HttpTestExtensions.Iso(app.TodayUtc.AddHours(20))}");

        Assert.True(counts.TryGetProperty("byCategory", out _));
        Assert.False(counts.TryGetProperty("todayByCategory", out _));
    }

    private static async Task AssertConflict(HttpResponseMessage response, string message)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(message, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
    }
}
