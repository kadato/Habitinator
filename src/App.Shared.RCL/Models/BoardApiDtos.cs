using System.ComponentModel.DataAnnotations;

using Microsoft.Extensions.Validation;

namespace App.Shared.RCL.Models;

[ValidatableType]
public sealed record ItemTitleRequest(
    [Required, StringLength(200)] string Title,
    Guid? ItemId = null);

[ValidatableType]
public sealed record HabitUpdateRequest(
    [Required, StringLength(200)] string Title,
    [StringLength(4000)] string? Notes,
    [StringLength(500)] string? Tags,
    bool TrackPlus,
    bool TrackMinus,
    HabitResetPeriod ResetPeriod,
    int Counter,
    int NegativeCounter,
    [StringLength(8000)] string? ChecklistJson = null,
    double? SortOrder = null,
    [Range(0, 1_000_000)] int? TargetCount = null,
    [Range(0, 127)] int Weekdays = 0,
    BoardPriority Priority = BoardPriority.None);

[ValidatableType]
public sealed record DailyUpdateRequest(
    [Required, StringLength(200)] string Title,
    [StringLength(4000)] string? Notes,
    [StringLength(500)] string? Tags,
    DateOnly? StartDate,
    DailyRepeatType Repeat,
    int RepeatInterval,
    [StringLength(8000)] string? ChecklistJson,
    int Counter = 0,
    double? SortOrder = null,
    int Weekdays = 0,
    BoardPriority Priority = BoardPriority.None);

[ValidatableType]
public sealed record TodoUpdateRequest(
    [Required, StringLength(200)] string Title,
    [StringLength(4000)] string? Notes,
    [StringLength(500)] string? Tags,
    [StringLength(8000)] string? ChecklistJson,
    DateOnly? DueDate,
    double? SortOrder = null,
    TodoRepeatType Repeat = TodoRepeatType.None,
    int RepeatInterval = 1,
    DateOnly? RepeatEndDate = null,
    int? RepeatAnchorDay = null,
    BoardPriority Priority = BoardPriority.None);

[ValidatableType]
public sealed record DailyCompleteForDateRequest(DateOnly CompletedOn);

[ValidatableType]
public sealed record DailySkipForDateRequest(DateOnly SkippedOn);

[ValidatableType]
public sealed record DailyPostponeRequest(DateOnly Until);

[ValidatableType]
public sealed record MoveItemRequest(BoardSection TargetSection);

