using System.Globalization;
using System.Text.Json;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Tasks;

namespace Tasklog.Api.Tests;

/// <summary>
/// The server's quick-add parser against shared/quick-add-cases.json, the
/// same file the frontend's Vitest tests read: the two parsers must agree.
/// </summary>
public sealed class QuickAddParserTests
{
    private sealed record Expected(
        string Title, string[] Tags, string? Priority, string? Category, string? DueAt, string? Recurrence,
        string? Kind, int? EstimateMinutes);

    private sealed record Case(string Name, string Input, Expected Expected);

    private sealed record CategoryJson(string Id, string Name);

    private sealed record CasesFile(string Now, string TimeZone, CategoryJson[] Categories, Case[] Cases);

    private static readonly CasesFile File = JsonSerializer.Deserialize<CasesFile>(
        System.IO.File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "quick-add-cases.json")),
        new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    public static TheoryData<string> CaseNames()
    {
        var data = new TheoryData<string>();
        foreach (var c in File.Cases) data.Add(c.Name);
        return data;
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void Shared_case(string name)
    {
        var c = File.Cases.Single(x => x.Name == name);
        var tz = TimeZoneInfo.FindSystemTimeZoneById(File.TimeZone);

        // Random ids; the expected one is looked up by the category name.
        var categories = File.Categories
            .Select(x => new QuickAddCategory(Guid.NewGuid(), x.Name))
            .ToList();

        var result = QuickAddParser.Parse(c.Input, categories, LocalToUtc(File.Now, tz), tz);

        var e = c.Expected;
        Assert.Equal(e.Title, result.Title);
        Assert.Equal(e.Tags, result.Tags);
        Assert.Equal(e.Priority is null ? null : Enum.Parse<Priority>(e.Priority), result.Priority);
        Assert.Equal(e.Category is null ? null : categories.Single(x => x.Name == e.Category).Id, result.CategoryId);
        Assert.Equal(e.DueAt is null ? null : LocalToUtc(e.DueAt, tz), result.DueAtUtc);
        Assert.Equal(e.Recurrence is null ? null : Enum.Parse<Recurrence>(e.Recurrence), result.Recurrence);
        Assert.Equal(e.Kind is null ? null : Enum.Parse<TaskKind>(e.Kind), result.Kind);
        Assert.Equal(e.EstimateMinutes, result.EstimateMinutes);
    }

    [Fact]
    public void The_shared_file_has_cases() => Assert.True(File.Cases.Length >= 11);

    [Fact]
    public void Azerbaijani_lower_case_does_not_depend_on_the_culture()
    {
        Assert.Equal("iş", QuickAddParser.AzLower("İŞ"));
        Assert.Equal("ışıq", QuickAddParser.AzLower("IŞIQ"));
    }

    private static DateTime LocalToUtc(string local, TimeZoneInfo tz) =>
        TimeZoneInfo.ConvertTimeToUtc(
            DateTime.ParseExact(local, "yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None),
            tz);
}
