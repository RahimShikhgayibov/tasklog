namespace Tasklog.Api.Domain;

/// <summary>Entities with CreatedAt/UpdatedAt are stamped automatically on save.</summary>
public interface IHasTimestamps
{
    DateTime CreatedAt { get; set; }
    DateTime UpdatedAt { get; set; }
}

public class TaskItem : IHasTimestamps
{
    public TaskItem()
    {
        // A non-recurring task is its own series. Occurrences of a recurring
        // task share the SeriesId of the first one (used for habit stats).
        SeriesId = Id;
    }

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Title { get; set; }
    public string? Description { get; set; }
    public Priority Priority { get; set; } = Priority.Medium;

    /// <summary>UTC. Null = no deadline.</summary>
    public DateTime? DueAt { get; set; }

    public bool IsCompleted { get; set; }
    public DateTime? CompletedAt { get; set; }

    public Guid? CategoryId { get; set; }
    public Category? Category { get; set; }

    /// <summary>Stored as a JSON column (EF Core primitive collection).</summary>
    public List<string> Tags { get; set; } = [];

    public Recurrence Recurrence { get; set; } = Recurrence.None;
    public Guid SeriesId { get; set; }

    public TaskKind Kind { get; set; } = TaskKind.Quick;

    /// <summary>Minutes, 5–480. Null = the kind's default (Deep 90, Quick 30, Normal 30).</summary>
    public int? EstimateMinutes { get; set; }

    /// <summary>
    /// UTC. The day planner's time block for this task; written only by the
    /// planner and cleared when the task is moved to another day. A completed
    /// task keeps it (the day's record), but it takes no time. Bookkeeping:
    /// not part of the history.
    /// </summary>
    public DateTime? PlannedStart { get; set; }

    /// <inheritdoc cref="PlannedStart"/>
    public DateTime? PlannedEnd { get; set; }

    /// <summary>
    /// The user fixed the block at its time: nothing moves or clears it until
    /// the user unlocks it or moves the task to another day.
    /// Only true while there is a block. A user field (unlike PlannedStart):
    /// it is in the history.
    /// </summary>
    public bool IsPlanLocked { get; set; }

    /// <summary>
    /// The Google Calendar event that shows this task's block, while there is
    /// one. Written only by the calendar sync; bookkeeping like PlannedStart.
    /// </summary>
    public string? CalendarEventId { get; set; }

    /// <summary>The plan that made this task (see <see cref="Plan"/>). Null for every other task, and once the plan is deleted.</summary>
    public Guid? PlanId { get; set; }

    /// <summary>Which time of the course this is, e.g. 11 of 30. Written when the task is made, then never changed.</summary>
    public int? PlanNumber { get; set; }

    public List<SubTask> SubTasks { get; set; } = [];

    /// <summary>Takes the block away; a lock never outlives its block.</summary>
    public void ClearPlan()
    {
        PlannedStart = null;
        PlannedEnd = null;
        IsPlanLocked = false;
    }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class SubTask
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TaskItemId { get; set; }
    public required string Title { get; set; }
    public bool IsDone { get; set; }
    public int Order { get; set; }
}

public class Category : IHasTimestamps
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Name { get; set; }

    /// <summary>Hex color, e.g. #3451D1.</summary>
    public required string Color { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>
/// A category with a page of its own. Its name and color are the category's;
/// taking the area away leaves the category and its tasks. Not in the history.
/// </summary>
public class Area : IHasTimestamps
{
    public static readonly string[] Icons = ["heart", "pulse", "book", "target", "bolt"];

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid CategoryId { get; set; }
    public Category? Category { get; set; }

    /// <summary>One of <see cref="Icons"/>.</summary>
    public required string Icon { get; set; }

    public int Order { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>
/// A repeating commitment in an area: a course (so many times, then it ends)
/// or a routine (no end). On each of its days it puts one task into "Bu gün":
/// see <see cref="Features.Plans.PlanDays"/>. Not in the history.
/// </summary>
public class Plan : IHasTimestamps
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid AreaId { get; set; }
    public Area? Area { get; set; }
    public required string Title { get; set; }
    public PlanKind Kind { get; set; }

    public PlanSchedule Schedule { get; set; }

    /// <summary>Monday = 1, Tuesday = 2, … Sunday = 64. Only with <see cref="PlanSchedule.Weekdays"/>.</summary>
    public int? Weekdays { get; set; }

    /// <summary>2–7, counted from <see cref="StartDate"/>. Only with <see cref="PlanSchedule.EveryNDays"/>.</summary>
    public int? IntervalDays { get; set; }

    public PlanTimeMode TimeMode { get; set; }

    /// <summary>Local. Only with <see cref="PlanTimeMode.Fixed"/>.</summary>
    public TimeOnly? FixedTime { get; set; }

    public int DurationMinutes { get; set; }

    /// <summary>How many times the course is done. Null for a routine.</summary>
    public int? Length { get; set; }

    public DateOnly StartDate { get; set; }
    public PlanMiss OnMiss { get; set; }
    public PlanStatus Status { get; set; }
    public DateTime? FinishedAt { get; set; }

    /// <summary>
    /// The last day looked at while the plan was active. Tells the days the
    /// server slept through (missed) from those of a pause (not counted).
    /// </summary>
    public DateOnly? ProcessedOn { get; set; }

    public List<PlanDay> Days { get; set; } = [];

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>One calendar day of a plan; at most one row per day.</summary>
public class PlanDay
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid PlanId { get; set; }
    public DateOnly Date { get; set; }
    public PlanDayStatus Status { get; set; }
    public Guid? TaskId { get; set; }
    public TaskItem? Task { get; set; }

    /// <summary>Which time of the course; null for a routine and for a missed day whose task moved on.</summary>
    public int? Number { get; set; }
}

/// <summary>A one-time data change that has been made: see <see cref="Data.DataSteps"/>.</summary>
public class DataStep
{
    public required string Name { get; set; }
    public DateTime AppliedAt { get; set; }
}

/// <summary>
/// One row of the automatic change history. Written only by
/// <see cref="Data.ActivityLogInterceptor"/>, never by endpoints.
/// No foreign key to the task on purpose: history must survive deletion.
/// </summary>
public class ActivityEntry
{
    public long Id { get; set; }
    public DateTime Timestamp { get; set; }
    public ActivityEntityType EntityType { get; set; }
    public Guid EntityId { get; set; }

    /// <summary>The task this entry belongs to (the parent task for subtasks).</summary>
    public Guid? TaskId { get; set; }

    /// <summary>Snapshot of the task's (or subtask's) title at the time of the change.</summary>
    public required string Title { get; set; }

    /// <summary>For subtask entries: the parent task's title.</summary>
    public string? ParentTitle { get; set; }

    public ActivityAction Action { get; set; }

    /// <summary>JSON array of <see cref="FieldChange"/>; null when nothing field-level changed.</summary>
    public string? ChangesJson { get; set; }
}

public sealed record FieldChange(string Field, string? From, string? To);

public class JournalEntry : IHasTimestamps
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>The user's local calendar day. Unique.</summary>
    public DateOnly Date { get; set; }

    public string? Done { get; set; }
    public string? Learned { get; set; }
    public string? Blockers { get; set; }
    public string? TomorrowPlan { get; set; }
    public int? MinutesSpent { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>
/// The Telegram bot's memory. Exactly one row (Id = 1, created by the migration).
/// </summary>
public class BotState
{
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;

    /// <summary>The chat the bot writes to on its own (morning brief, evening summary). Set by /start.</summary>
    public long? LinkedChatId { get; set; }

    /// <summary>
    /// The newest Telegram update already handled. Telegram resends an update
    /// it got no answer for (e.g. while the free instance wakes up); update ids
    /// only grow, so anything at or below this number is a repeat.
    /// </summary>
    public long LastUpdateId { get; set; }

    /// <summary>
    /// When <see cref="LastUpdateId"/> was handled (UTC). After a week without
    /// updates Telegram picks the next update id at random, possibly below
    /// <see cref="LastUpdateId"/>; past that, any id is accepted.
    /// </summary>
    public DateTime? LastUpdateAt { get; set; }

    /// <summary>The user's local day the morning brief was last sent on.</summary>
    public DateOnly? LastMorningBriefOn { get; set; }

    /// <summary>The user's local day the evening summary was last sent on.</summary>
    public DateOnly? LastEveningSummaryOn { get; set; }
}

/// <summary>
/// The Google Calendar connection. One row, always there (Id 1, seeded).
/// The refresh token is stored only encrypted (ASP.NET Core Data Protection,
/// keys in the database). Meeting titles are never stored anywhere.
/// </summary>
public class CalendarConnection
{
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;

    /// <summary>Null = not connected.</summary>
    public string? ProtectedRefreshToken { get; set; }

    public DateTime? ConnectedAt { get; set; }

    /// <summary>The last successful read from Google.</summary>
    public DateTime? LastSyncAt { get; set; }

    /// <summary>The last failure, short and without any token or meeting title; null after a success.</summary>
    public string? LastError { get; set; }

    /// <summary>When the user was told on Telegram that the connection broke: told once, until they connect again.</summary>
    public DateTime? LastErrorNotifiedAt { get; set; }
}
