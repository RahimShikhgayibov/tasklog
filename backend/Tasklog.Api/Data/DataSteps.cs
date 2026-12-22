using Microsoft.EntityFrameworkCore;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Tasks;

namespace Tasklog.Api.Data;

/// <summary>
/// Changes to the user's data that run once, at startup after the migrations.
/// The marker row is written in the same save as the change: either both are
/// there or neither, and what the user undoes later is never done again.
/// </summary>
public static class DataSteps
{
    public const string AreasV1 = "areas-v1";

    /// <summary>The three areas of the design; Sağlamlıq and İdman get a category when there is none.</summary>
    public static async Task AreasV1Async(AppDbContext db, TimeProvider clock, ILogger logger, CancellationToken ct = default)
    {
        if (await db.DataSteps.AnyAsync(s => s.Name == AreasV1, ct)) return;

        // Compared here, not in SQL: the database does not know that İ is a capital i.
        var categories = await db.Categories.OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).ToListAsync(ct);

        Add("Sağlamlıq", "heart", 1, newColor: "#DB2777");
        Add("İdman", "pulse", 2, newColor: "#4D7C0F");
        Add("Təhsil", "book", 3, newColor: null);

        db.DataSteps.Add(new DataStep { Name = AreasV1, AppliedAt = clock.GetUtcNow().UtcDateTime });
        await db.SaveChangesAsync(ct);

        void Add(string name, string icon, int order, string? newColor)
        {
            var category = categories.FirstOrDefault(c => Same(c.Name, name));
            if (category is null && newColor is null)
            {
                logger.LogInformation("{Step}: no category \"{Name}\", its area is not created", AreasV1, name);
                return;
            }

            category ??= new Category { Name = name, Color = newColor! };
            db.Areas.Add(new Area { CategoryId = category.Id, Category = category, Icon = icon, Order = order });
        }
    }

    private static bool Same(string a, string b) =>
        QuickAddParser.AzLower(a.Trim()) == QuickAddParser.AzLower(b.Trim());
}
