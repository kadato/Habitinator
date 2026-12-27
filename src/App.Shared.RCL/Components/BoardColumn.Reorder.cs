#pragma warning disable S8949, S6966, IDE0028, IDE0042, CA1859
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Js;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

using MudBlazor;

namespace App.Shared.RCL.Components;

public partial class BoardColumn
{
    private readonly string _columnInstanceId = Guid.NewGuid().ToString("N");
    private ElementReference _containerRef;
    private DotNetObjectReference<BoardColumn>? _selfRef;
    private bool _needRefresh;
    private IReadOnlyList<BoardItem>? _lastItemsForRefresh;
    private int _lastItemsCount = -1;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!SelectionMode && IsItemDraggable() && VisibleItems().Count > 0 && (firstRender || _needRefresh))
        {
            _needRefresh = false;
            await InitSortableAsync();
        }
    }

    private async Task InitSortableAsync()
    {
        _selfRef ??= DotNetObjectReference.Create(this);
        await BoardSortableJs.SafeInitAsync(JS, _columnInstanceId, _containerRef, _selfRef);
    }

    [JSInvokable]
    public Task OnJsReorderAsync(int oldIndex, int newIndex)
    {
        if (!IsItemDraggable())
        {
            return Task.CompletedTask;
        }

        List<BoardItem> visible = [.. VisibleItems()];
        return MoveVisibleItemAsync(visible, oldIndex, newIndex, refreshWhenNoGap: true);
    }

    private Task PersistReorderAsync(BoardItem item, double newSortOrder)
    {
        return item switch
        {
            HabitItem habit => BoardData.UpdateHabitAsync(
                item.Id,
                UpdateHabitArgs.From(habit) with { SortOrder = newSortOrder }),

            DailyItem daily => BoardData.UpdateDailyAsync(
                item.Id,
                UpdateDailyArgs.From(daily) with { SortOrder = newSortOrder }),

            TodoItem todo => BoardData.UpdateTodoAsync(
                item.Id,
                UpdateTodoArgs.From(todo) with { SortOrder = newSortOrder }),

            _ => Task.CompletedTask
        };
    }

    private Task MoveToTopAsync(BoardItem item) => MoveToIndexAsync(item, 0);

    private Task MoveToBottomAsync(BoardItem item) => MoveToIndexAsync(item, VisibleItems().Count - 1);

    private Task MoveUpAsync(BoardItem item) => MoveByOffsetAsync(item, -1);

    private Task MoveDownAsync(BoardItem item) => MoveByOffsetAsync(item, 1);

    private Task MoveByOffsetAsync(BoardItem item, int delta)
    {
        List<BoardItem> visible = [.. VisibleItems()];
        var sourceIndex = visible.FindIndex(x => x.Id == item.Id);
        return MoveVisibleItemAsync(visible, sourceIndex, sourceIndex + delta, refreshWhenNoGap: false);
    }

    private Task MoveToIndexAsync(BoardItem item, int targetIndex)
    {
        List<BoardItem> visible = [.. VisibleItems()];
        var sourceIndex = visible.FindIndex(x => x.Id == item.Id);
        return MoveVisibleItemAsync(visible, sourceIndex, targetIndex, refreshWhenNoGap: false);
    }

    private async Task MoveVisibleItemAsync(List<BoardItem> visible, int sourceIndex, int targetIndex, bool refreshWhenNoGap)
    {
        if (sourceIndex < 0
            || sourceIndex >= visible.Count
            || sourceIndex == targetIndex
            || targetIndex < 0
            || targetIndex >= visible.Count)
        {
            return;
        }

        var item = visible[sourceIndex];
        List<BoardItem> reordered = [.. visible];
        reordered.RemoveAt(sourceIndex);
        reordered.Insert(targetIndex, item);

        var newSortOrder = Section == BoardSection.Todo && _todoFilter == TodoListFilter.Active
            ? TodoOrdering.ComputeMidpointSortOrderForActiveTab([.. reordered.OfType<TodoItem>()], targetIndex, GetEffectiveSortOrder)
            : BoardItemReorder.ComputeMidpointSortOrder(reordered, targetIndex, GetEffectiveSortOrder);

        if (newSortOrder is not { } sortOrder)
        {
            if (refreshWhenNoGap)
            {
                _needRefresh = true;
                StateHasChanged();
            }

            return;
        }

        await ApplySortOrderAsync(item.Id, sortOrder, () => PersistReorderAsync(item, sortOrder));
    }
}
