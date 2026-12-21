namespace Tasklog.Api.Common;

/// <summary>Collects field errors and turns them into a 400 ValidationProblem.</summary>
public sealed class Validation
{
    private readonly Dictionary<string, string[]> _errors = new();

    public bool IsValid => _errors.Count == 0;

    /// <summary>The first error message, for places that show one line (the Telegram bot).</summary>
    public string? FirstError => _errors.Values.SelectMany(m => m).FirstOrDefault();

    public Validation Require(bool condition, string field, string message)
    {
        if (!condition) _errors[field] = [message];
        return this;
    }

    public IResult ToResult() => Results.ValidationProblem(_errors);

    public const int MinEstimateMinutes = 5;
    public const int MaxEstimateMinutes = 480;

    /// <summary>Null is fine (the kind's default).</summary>
    public Validation Estimate(int? minutes, string field = "estimateMinutes") =>
        Require(minutes is null or (>= MinEstimateMinutes and <= MaxEstimateMinutes), field,
            $"Müddət {MinEstimateMinutes}–{MaxEstimateMinutes} dəqiqə olmalıdır.");

    public static Validation Title(string? title, string field = "title") =>
        new Validation()
            .Require(!string.IsNullOrWhiteSpace(title), field, "Ad boş ola bilməz.")
            .Require((title?.Trim().Length ?? 0) <= 300, field, "Ad 300 simvoldan uzun ola bilməz.");
}
