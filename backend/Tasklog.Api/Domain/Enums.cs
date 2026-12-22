namespace Tasklog.Api.Domain;

// Enums are stored as integers in the database (so ORDER BY Priority works)
// and serialized as strings in JSON (see Program.cs).

public enum Priority
{
    Low = 0,
    Medium = 1,
    High = 2
}

public enum Recurrence
{
    None = 0,
    Daily = 1,
    Weekdays = 2,
    Weekly = 3,
    Monthly = 4
}

/// <summary>How the day planner treats a task. UI: Vacib iş / Dərin fokus / Adi.</summary>
public enum TaskKind
{
    /// <summary>A short must-do (a call, the bank, a form). Default 30 minutes.</summary>
    Quick = 0,

    /// <summary>Focused work that needs a long quiet block. Default 90 minutes.</summary>
    Deep = 1,

    /// <summary>
    /// Everything else. Default 30 minutes. Never put into the plan
    /// automatically: only the user does that ("Plana qoy").
    /// </summary>
    Normal = 2
}

public enum ActivityAction
{
    Created = 0,
    Updated = 1,
    Completed = 2,
    Reopened = 3,
    Deleted = 4
}

public enum ActivityEntityType
{
    Task = 0,
    SubTask = 1
}
