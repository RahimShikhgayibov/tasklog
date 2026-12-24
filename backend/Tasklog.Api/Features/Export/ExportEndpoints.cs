using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Tasklog.Api.Common;
using Tasklog.Api.Data;
using Tasklog.Api.Features.Activity;
using Tasklog.Api.Features.Areas;
using Tasklog.Api.Features.Categories;
using Tasklog.Api.Features.Journal;
using Tasklog.Api.Features.Plans;
using Tasklog.Api.Features.Tasks;

namespace Tasklog.Api.Features.Export;

/// <summary>Everything the user has written, in one file.</summary>
public sealed record ExportDto(
    int Version,
    DateTime ExportedAt,
    IReadOnlyList<CategoryDto> Categories,
    IReadOnlyList<AreaDto> Areas,
    IReadOnlyList<PlanExportDto> Plans,
    IReadOnlyList<PlanDayExportDto> PlanDays,
    IReadOnlyList<TaskDto> Tasks,
    IReadOnlyList<JournalDto> Journal,
    IReadOnlyList<ActivityDto> Activity);

public static class ExportEndpoints
{
    /// <summary>Bump when the file's shape changes, so an importer can tell versions apart.</summary>
    public const int FormatVersion = 1;

    public static RouteGroupBuilder MapExportEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/export", Export).WithTags("Export");
        return api;
    }

    /// <summary>
    /// GET /api/export → tasklog-backup-YYYY-MM-DD.json (a download).
    ///
    /// The real backup: Neon's free plan can restore only the last 6 hours.
    /// The same DTOs as the API, so the file reads like the API's answers.
    /// The cookie-encryption keys (DataProtectionKeys) are left out on purpose.
    /// </summary>
    private static async Task<IResult> Export(
        AppDbContext db,
        TimeProvider clock,
        HttpContext http,
        IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> json,
        CancellationToken ct)
    {
        var categories = await db.Categories.AsNoTracking()
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.Id)
            .Select(c => new CategoryDto(c.Id, c.Name, c.Color))
            .ToListAsync(ct);

        var tasks = await db.Tasks.AsNoTracking()
            .Include(t => t.SubTasks)
            .OrderBy(t => t.CreatedAt).ThenBy(t => t.Id)
            .ToListAsync(ct);

        var journal = await db.JournalEntries.AsNoTracking()
            .OrderBy(j => j.Date)
            .ToListAsync(ct);

        var activity = await db.ActivityEntries.AsNoTracking()
            .OrderBy(e => e.Id)
            .ToListAsync(ct);

        var plans = await db.Plans.AsNoTracking().OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).ToListAsync(ct);
        var planDays = await db.PlanDays.AsNoTracking().OrderBy(d => d.Date).ThenBy(d => d.PlanId).ToListAsync(ct);

        var now = clock.GetUtcNow().UtcDateTime;
        var export = new ExportDto(
            FormatVersion,
            now,
            categories,
            await AreaEndpoints.ListAsync(db, ct),
            plans.Select(PlanMapping.ToExport).ToList(),
            planDays.Select(PlanMapping.ToExport).ToList(),
            tasks.Select(t => t.ToDto()).ToList(),
            journal.Select(JournalEndpoints.ToDto).ToList(),
            activity.Select(ActivityEndpoints.ToDto).ToList());

        // Same JSON settings as every other endpoint (camelCase, enums as text).
        var bytes = JsonSerializer.SerializeToUtf8Bytes(export, json.Value.SerializerOptions);

        var day = TimeZoneResolver.LocalDate(now, TimeZoneResolver.Resolve(http))
            .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return Results.File(bytes, "application/json; charset=utf-8", $"tasklog-backup-{day}.json");
    }
}
