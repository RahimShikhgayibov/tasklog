using System.Net;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Export;
using Tasklog.Api.Features.Journal;
using Tasklog.Api.Features.Tasks;

namespace Tasklog.Api.Tests;

public sealed class ExportTests(TasklogApp app) : IClassFixture<TasklogApp>
{
    [Fact]
    public async Task Export_requires_login()
    {
        var response = await app.Anonymous().GetAsync("/api/export");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Export_is_a_download_with_everything_in_it()
    {
        var client = await app.LoggedInAsync();

        var task = await client.PostAsync<TaskDto>("/api/tasks", new
        {
            title = "Backup-ı yoxla",
            subTasks = new[] { "Faylı yüklə" }
        });
        await client.PostAsync<CompleteTaskResponse>($"/api/tasks/{task.Id}/complete");
        await client.PutAsync<JournalDto>("/api/journal/2026-12-17", new { done = "Backup düyməsini yoxladım" });

        var response = await client.GetAsync("/api/export");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var disposition = response.Content.Headers.ContentDisposition;
        Assert.NotNull(disposition);
        Assert.Equal("attachment", disposition.DispositionType);
        var fileName = (disposition.FileNameStar ?? disposition.FileName)?.Trim('"');
        Assert.Matches(@"^tasklog-backup-\d{4}-\d{2}-\d{2}\.json$", fileName);

        var export = await response.ReadAsync<ExportDto>();

        Assert.Equal(ExportEndpoints.FormatVersion, export.Version);
        Assert.Contains(export.Categories, c => c.Name == "İş"); // seeded defaults

        var exported = export.Tasks.Single(t => t.Id == task.Id);
        Assert.True(exported.IsCompleted);
        Assert.Equal("Faylı yüklə", Assert.Single(exported.SubTasks).Title);

        Assert.Contains(export.Journal, j => j.Done == "Backup düyməsini yoxladım");
        Assert.Contains(export.Activity, a => a.TaskId == task.Id && a.Action == ActivityAction.Completed);
    }

    [Fact]
    public async Task Export_leaves_out_the_cookie_encryption_keys()
    {
        var client = await app.LoggedInAsync();

        var json = await (await client.GetAsync("/api/export")).Content.ReadAsStringAsync();

        Assert.DoesNotContain("dataProtection", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("masterKey", json, StringComparison.OrdinalIgnoreCase); // text inside each key's XML
    }
}
