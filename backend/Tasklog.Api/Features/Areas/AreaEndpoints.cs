using Microsoft.EntityFrameworkCore;
using Tasklog.Api.Common;
using Tasklog.Api.Data;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Categories;

namespace Tasklog.Api.Features.Areas;

/// <summary>The name and the color are the category's.</summary>
public sealed record AreaDto(Guid Id, Guid CategoryId, string Name, string Color, string Icon, int Order);

/// <summary>Either a category that exists, or a name and a color for a new one.</summary>
public sealed record CreateAreaRequest(Guid? CategoryId, string? Name, string? Color, string? Icon);

public static class AreaEndpoints
{
    public static RouteGroupBuilder MapAreaEndpoints(this RouteGroupBuilder api)
    {
        var areas = api.MapGroup("/areas").WithTags("Areas");

        areas.MapGet("/", async (AppDbContext db, CancellationToken ct) => Results.Ok(await ListAsync(db, ct)));
        areas.MapPost("/", Create);

        // Only the area goes: its category and tasks stay.
        areas.MapDelete("/{id:guid}", async (Guid id, AppDbContext db, CancellationToken ct) =>
        {
            var area = await db.Areas.FindAsync(new object[] { id }, ct);
            if (area is null) return Results.NotFound();
            if (await db.Plans.AnyAsync(p => p.AreaId == id, ct))
                return Problems.Conflict("Bu sahədə planlar var. Əvvəl planları sil.");

            db.Areas.Remove(area);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        return api;
    }

    public static Task<List<AreaDto>> ListAsync(AppDbContext db, CancellationToken ct) =>
        db.Areas.AsNoTracking()
            .OrderBy(a => a.Order).ThenBy(a => a.Id)
            .Select(a => new AreaDto(a.Id, a.CategoryId, a.Category!.Name, a.Category.Color, a.Icon, a.Order))
            .ToListAsync(ct);

    private static async Task<IResult> Create(CreateAreaRequest req, AppDbContext db, CancellationToken ct)
    {
        var wantsNew = req.Name is not null || req.Color is not null;
        if (req.CategoryId is not null == wantsNew)
            return new Validation()
                .Require(false, "categoryId", "Ya mövcud kateqoriya, ya da yeni ad və rəng verilməlidir.")
                .ToResult();

        var validation = wantsNew
            ? await CategoryEndpoints.Validate(new SaveCategoryRequest(req.Name!, req.Color!), null, db, ct)
            : new Validation();
        validation.Require(req.Icon is not null && Area.Icons.Contains(req.Icon), "icon", "Yanlış ikon.");

        Category? category;
        if (wantsNew)
        {
            if (!validation.IsValid) return validation.ToResult();
            category = new Category { Name = req.Name!.Trim(), Color = req.Color! };
        }
        else
        {
            category = await db.Categories.FindAsync(new object[] { req.CategoryId!.Value }, ct);
            validation.Require(category is not null, "categoryId", "Kateqoriya tapılmadı.");
            if (!validation.IsValid) return validation.ToResult();
            if (await db.Areas.AnyAsync(a => a.CategoryId == category!.Id, ct))
                return Problems.Conflict("Bu kateqoriya artıq sahədir.");
        }

        var area = new Area
        {
            CategoryId = category!.Id,
            Category = category,
            Icon = req.Icon!,
            Order = (await db.Areas.MaxAsync(a => (int?)a.Order, ct) ?? 0) + 1
        };
        db.Areas.Add(area); // with a new category: both in one save
        await db.SaveChangesAsync(ct);

        return Results.Created($"/api/areas/{area.Id}",
            new AreaDto(area.Id, category.Id, category.Name, category.Color, area.Icon, area.Order));
    }
}
