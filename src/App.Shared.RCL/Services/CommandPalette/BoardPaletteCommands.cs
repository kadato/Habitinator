using App.Shared.RCL.Components;
using App.Shared.RCL.Components.Dialogs;
using App.Shared.RCL.Models;

using MudBlazor;

namespace App.Shared.RCL.Services.CommandPalette;

/// <summary>Board catalog fragments, search matches, sub-actions, and board mutations.</summary>
/// <remarks>
///     The class is split by concern: catalog and shared state in this file, search in
///     <c>BoardPaletteCommands.Search.cs</c>, item sub-actions in
///     <c>BoardPaletteCommands.SubActions.cs</c>, create flows in
///     <c>BoardPaletteCommands.Create.cs</c>, and bulk actions in
///     <c>BoardPaletteCommands.Actions.cs</c>.
/// </remarks>
internal sealed partial class BoardPaletteCommands( // NOSONAR: grouping these dependencies would change the only call site in CommandPaletteService.
    IBoardDataService boardData,
    IUndoService undo,
    IDialogService dialogs,
    IUserNotifier notifier,
    Action<string, string, Guid?> startTimerOn,
    Action close,
    Func<Task> notifyRefresh,
    BoardUiSessionState? uiSession = null,
    IUserDayService? userDay = null)
{
    private readonly IBoardDataService _boardData = boardData;
    private readonly IUndoService _undo = undo;
    private readonly IDialogService _dialogs = dialogs;
    private readonly IUserNotifier _notifier = notifier;
    private readonly Action<string, string, Guid?> _startTimerOn = startTimerOn;
    private readonly Action _close = close;
    private readonly Func<Task> _notifyRefresh = notifyRefresh;
    private readonly BoardUiSessionState? _uiSession = uiSession;
    private readonly IUserDayService? _userDay = userDay;

    private bool _isCreatingItem;

    private const string SuggestedCategory = "Suggested";
    private const string ActionsCategory = "Actions";
    private const string DeleteItemsCategory = "Delete Items";
    private static string StartTimerSubtitle => Loc.Board["Set timer target and start stopwatch"];
    private static string MoveToArchiveSubtitle => Loc.Board["Move item to archive"];
    private const string KwDelete = "delete";
    private const string KwRemove = "remove";
    private const string KwTrash = "trash";
    private const string KwDestroy = "destroy";
    private const string KwArchive = "archive";
    private const string KwHide = "hide";
    private const string KwAdd = "add";
    private const string KwDone = "done";
    private const string KwComplete = "complete";
    private const string KwCreate = "create";
    private const string KwNew = "new";
    private const string KwTodos = "todos";
    private const string KwTimer = "timer";
    private const string KwStart = "start";
    private const string KwFocus = "focus";
    private const string KwStopwatch = "stopwatch";
    private const string KwEdit = "edit";
    private const string KwRename = "rename";
    private const string KwChange = "change";
    private const string KwNotes = "notes";
    private const string KwChecklist = "checklist";

    public List<CommandItem> GetSuggestedCreateCommands() =>
    [
            new(
                Id: "create-todo",
                Title: Loc.Board["New to-do"],
                Subtitle: Loc.Board["Add a single task to your board"],
                Category: SuggestedCategory,
                Icon: Icons.Material.Filled.CheckBoxOutlineBlank,
                ShortcutBadge: "Alt+T",
                Action: () => CreateItemAsync(BoardSection.Todo),
                Keywords: ["todo", "task", KwCreate, KwNew, KwAdd]),

            new(
                Id: "create-habit",
                Title: Loc.Board["New habit"],
                Subtitle: Loc.Board["Add a countable positive or negative habit"],
                Category: SuggestedCategory,
                Icon: Icons.Material.Filled.Repeat,
                ShortcutBadge: "Ctrl+H",
                Action: () => CreateItemAsync(BoardSection.Habit),
                Keywords: ["habit", KwCreate, KwNew, KwAdd, "streak"]),

            new(
                Id: "create-daily",
                Title: Loc.Board["New daily"],
                Subtitle: Loc.Board["Add a recurring daily habit"],
                Category: SuggestedCategory,
                Icon: Icons.Material.Filled.CalendarToday,
                ShortcutBadge: "Ctrl+D",
                Action: () => CreateItemAsync(BoardSection.Daily),
                Keywords: ["daily", "recurring", "schedule", KwCreate, KwNew, KwAdd])
    ];

    public void AddBoardCleanupCommands(List<CommandItem> list)
    {
        list.Add(new(
            Id: "action-delete-completed-todos",
            Title: Loc.Board["Delete completed to-dos"],
            Subtitle: Loc.Board["Permanently remove all completed to-do items"],
            Category: ActionsCategory,
            Icon: Icons.Material.Filled.DeleteSweep,
            IsDanger: true,
            Action: DeleteCompletedTodosAsync,
            Keywords: [KwDelete, KwRemove, "clear", "completed", KwDone, KwTodos, "clean", KwTrash]));

        list.Add(new(
            Id: "action-archive-completed-todos",
            Title: Loc.Board["Archive completed to-dos"],
            Subtitle: Loc.Board["Move all completed to-do tasks to archive"],
            Category: ActionsCategory,
            Icon: Icons.Material.Filled.Archive,
            Action: ArchiveCompletedTodosAsync,
            Keywords: [KwArchive, "completed", KwDone, KwTodos, KwHide]));

        list.Add(new(
            Id: "action-manage-items",
            Title: Loc.Board["Manage and delete items"],
            Subtitle: Loc.Board["Browse active items to quickly delete, archive, or edit"],
            Category: ActionsCategory,
            Icon: Icons.Material.Filled.DeleteOutline,
            ChildrenProvider: GetManageItemsSubActionsAsync,
            Keywords: [KwDelete, KwRemove, "manage", "items", "browse", "habits", "dailies", KwTodos, KwTrash]));
    }

    public void AddUndoCommand(List<CommandItem> list)
    {
        list.Add(new(
            Id: "action-undo",
            Title: Loc.Board["Undo last action"],
            Subtitle: Loc.Board["Revert the most recent change"],
            Category: ActionsCategory,
            Icon: Icons.Material.Filled.Undo,
            ShortcutBadge: "Ctrl+Z",
            Action: UndoAsync,
            Keywords: ["undo", "revert"]));

        list.Add(new(
            Id: "action-redo",
            Title: Loc.Board["Redo last action"],
            Subtitle: Loc.Board["Reapply the change you just undid"],
            Category: ActionsCategory,
            Icon: Icons.Material.Filled.Redo,
            ShortcutBadge: "Ctrl+Shift+Z",
            Action: RedoAsync,
            Keywords: ["redo", "forward", "restore"]));

        list.Add(new(
            Id: "action-undo-history",
            Title: Loc.Board["Show undo history"],
            Subtitle: Loc.Board["Browse recent changes and undo or redo any of them"],
            Category: ActionsCategory,
            Icon: Icons.Material.Filled.History,
            Action: ShowHistoryAsync,
            Keywords: ["history", "undo", "redo", "changes", "recent"]));
    }

    /// <summary>
    ///     Today's date on the same local calendar the board and retro prompt use, including the
    ///     configured day-start rollback. Commands that add or backdate items must not use the UTC day.
    /// </summary>
    private DateOnly GetLocalToday() => _userDay?.Today ?? DailySchedule.LocalToday();
}
