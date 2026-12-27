using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace App.Shared.RCL.Services.Js;

/// <summary>Typed JS interop helper for the shared lazy script loader.</summary>
public static class ScriptLoaderJs
{
    public const string LoadFunction = "habitinatorLoadScript";
    public const string BoardVisibility = "_content/App.Shared.RCL/js/boardVisibility.js";
    public const string BoardViewport = "_content/App.Shared.RCL/js/boardViewport.js";
    public const string BoardSwipe = "_content/App.Shared.RCL/js/boardSwipe.js";
    public const string BoardSortable = "_content/App.Shared.RCL/js/boardSortable.js";
    public const string BoardLocalStore = "_content/App.Shared.RCL/js/boardLocalStore.js";
    public const string BoardUiState = "_content/App.Shared.RCL/js/boardUiState.js";
    public const string SortableMin = "_content/App.Shared.RCL/js/sortable.min.js";
    public const string ModalSwipe = "_content/App.Shared.RCL/js/modalSwipe.js";
    public const string AiChat = "_content/App.Shared.RCL/js/aiChat.js";
    public const string CommandPalette = "_content/App.Shared.RCL/js/commandPalette.js";
    public const string DialogLabel = "_content/App.Shared.RCL/js/dialogLabel.js";
    public const string MobileBack = "_content/App.Shared.RCL/js/mobileBack.js";

    public static Task LoadAsync(IJSRuntime js, string path, CancellationToken cancellationToken = default) =>
        js.InvokeVoidAsync(LoadFunction, cancellationToken, path).AsTask();

    public static Task SafeLoadAsync(IJSRuntime js, string path, CancellationToken cancellationToken = default) =>
        JsInvokeSafe.InvokeVoidAsync(js, LoadFunction, cancellationToken, path);

    internal static async Task<bool> TryLoadAndInvokeVoidAsync(
        IJSRuntime js,
        string[] scripts,
        string identifier,
        CancellationToken cancellationToken,
        params object?[] args)
    {
        try
        {
            foreach (var script in scripts)
            {
                await LoadAsync(js, script, cancellationToken);
            }

            await js.InvokeVoidAsync(identifier, cancellationToken, args);
            return true;
        }
        catch (Exception ex) when (JsInvokeSafe.IsBenignJsFailure(ex))
        {
            return false;
        }
    }
}

/// <summary>Typed JS interop wrapper for <c>HabitinatorBoardViewport</c>.</summary>
public static class BoardViewportJs
{
    public static ValueTask<bool> IsMobileAsync(IJSRuntime js, CancellationToken cancellationToken = default) =>
        js.InvokeAsync<bool>("HabitinatorBoardViewport.isMobile", cancellationToken);

    public static ValueTask<bool> IsPhoneAsync(IJSRuntime js, CancellationToken cancellationToken = default) =>
        js.InvokeAsync<bool>("HabitinatorBoardViewport.isPhone", cancellationToken);

    public static ValueTask WatchAsync<T>(
        IJSRuntime js,
        DotNetObjectReference<T>? dotNetRef,
        CancellationToken cancellationToken = default)
        where T : class =>
        js.InvokeVoidAsync("HabitinatorBoardViewport.watch", cancellationToken, dotNetRef);

    public static Task SafeUnwatchAsync(IJSRuntime js) =>
        JsInvokeSafe.InvokeVoidAsync(js, "HabitinatorBoardViewport.unwatch");

    public static ValueTask WatchPhoneSheetAsync<T>(
        IJSRuntime js,
        DotNetObjectReference<T>? dotNetRef,
        CancellationToken cancellationToken = default)
        where T : class =>
        js.InvokeVoidAsync("HabitinatorBoardViewport.watchPhoneSheet", cancellationToken, dotNetRef);

    public static Task SafeUnwatchPhoneSheetAsync(IJSRuntime js) =>
        JsInvokeSafe.InvokeVoidAsync(js, "HabitinatorBoardViewport.unwatchPhoneSheet");
}

/// <summary>Typed JS interop wrapper for <c>HabitinatorKeyboardShortcuts</c>.</summary>
public static class KeyboardShortcutsJs
{
    public static ValueTask StartAsync<T>(
        IJSRuntime js,
        DotNetObjectReference<T>? dotNetRef,
        CancellationToken cancellationToken = default)
        where T : class =>
        js.InvokeVoidAsync("HabitinatorKeyboardShortcuts.start", cancellationToken, dotNetRef);

    public static Task SafeStopAsync(IJSRuntime js) =>
        JsInvokeSafe.InvokeVoidAsync(js, "HabitinatorKeyboardShortcuts.stop");

    public static ValueTask StartGlobalAsync<T>(
        IJSRuntime js,
        DotNetObjectReference<T>? dotNetRef,
        CancellationToken cancellationToken = default)
        where T : class =>
        js.InvokeVoidAsync("HabitinatorKeyboardShortcuts.startGlobal", cancellationToken, dotNetRef);

    public static Task SafeSetEnabledAsync(IJSRuntime js, bool enabled) =>
        JsInvokeSafe.InvokeVoidAsync(js, "HabitinatorKeyboardShortcuts.setEnabled", enabled);
}

/// <summary>Typed JS interop wrapper for <c>HabitinatorModalSwipe</c>.</summary>
public static class ModalSwipeJs
{
    public static Task SafeInitAsync<T>(
        IJSRuntime js,
        ElementReference handle,
        DotNetObjectReference<T>? dotNetRef,
        Dictionary<string, object> options)
        where T : class =>
        InitWithScriptAsync(js, "HabitinatorModalSwipe.init", handle, dotNetRef, options);

    public static ValueTask InitAsync<T>(
        IJSRuntime js,
        ElementReference handle,
        DotNetObjectReference<T>? dotNetRef,
        Dictionary<string, object> options,
        CancellationToken cancellationToken = default)
        where T : class =>
        js.InvokeVoidAsync("HabitinatorModalSwipe.init", cancellationToken, handle, dotNetRef, options);

    public static Task SafeDestroyAsync(IJSRuntime js, ElementReference handle) =>
        JsInvokeSafe.InvokeVoidAsync(js, "HabitinatorModalSwipe.destroy", handle);

    public static Task SafeInitSheetAsync<T>(
        IJSRuntime js,
        ElementReference header,
        DotNetObjectReference<T>? dotNetRef,
        Dictionary<string, object> options)
        where T : class =>
        InitWithScriptAsync(js, "HabitinatorModalSwipe.initSheet", header, dotNetRef, options);

    private static Task<bool> InitWithScriptAsync<T>(
        IJSRuntime js,
        string identifier,
        ElementReference handle,
        DotNetObjectReference<T>? dotNetRef,
        Dictionary<string, object> options)
        where T : class =>
        ScriptLoaderJs.TryLoadAndInvokeVoidAsync(
            js,
            [ScriptLoaderJs.ModalSwipe],
            identifier,
            CancellationToken.None,
            handle,
            dotNetRef,
            options);

    public static Task SafeDestroySheetAsync(IJSRuntime js, ElementReference header) =>
        JsInvokeSafe.InvokeVoidAsync(js, "HabitinatorModalSwipe.destroySheet", header);
}

/// <summary>Typed JS interop wrapper for <c>HabitinatorBoardSwipe</c>.</summary>
public static class BoardSwipeJs
{
    public static Task<bool> TryInitAsync<T>(
        IJSRuntime js,
        ElementReference swipeArea,
        DotNetObjectReference<T> dotNetRef)
        where T : class =>
        ScriptLoaderJs.TryLoadAndInvokeVoidAsync(
            js,
            [ScriptLoaderJs.BoardSwipe],
            "HabitinatorBoardSwipe.init",
            CancellationToken.None,
            swipeArea,
            dotNetRef);

    public static Task SafeDestroyAsync(IJSRuntime js, ElementReference swipeArea) =>
        JsInvokeSafe.InvokeVoidAsync(js, "HabitinatorBoardSwipe.destroy", swipeArea);
}

/// <summary>Typed JS interop wrapper for <c>HabitinatorSortable</c>.</summary>
public static class BoardSortableJs
{
    public static Task SafeInitAsync<T>(
        IJSRuntime js,
        string columnInstanceId,
        ElementReference container,
        DotNetObjectReference<T> dotNetRef)
        where T : class =>
        ScriptLoaderJs.TryLoadAndInvokeVoidAsync(
            js,
            [ScriptLoaderJs.SortableMin, ScriptLoaderJs.BoardSortable],
            "HabitinatorSortable.init",
            CancellationToken.None,
            columnInstanceId,
            container,
            dotNetRef);

    public static Task SafeDestroyAsync(IJSRuntime js, string columnInstanceId) =>
        JsInvokeSafe.InvokeVoidAsync(js, "HabitinatorSortable.destroy", columnInstanceId);
}

/// <summary>Typed JS interop wrapper for <c>HabitinatorAiChat</c>.</summary>
public static class AiChatJs
{
    public static ValueTask SetJumpLabelsAsync(
        IJSRuntime js,
        string latestLabel,
        string jumpTooltip,
        CancellationToken cancellationToken = default) =>
        js.InvokeVoidAsync("HabitinatorAiChat.setJumpLabels", cancellationToken, latestLabel, jumpTooltip);

    public static ValueTask InitScrollAreaAsync(IJSRuntime js, CancellationToken cancellationToken = default) =>
        js.InvokeVoidAsync("HabitinatorAiChat.initScrollArea", cancellationToken);

    public static Task SafeDrawerEnterAsync(IJSRuntime js, CancellationToken cancellationToken = default) =>
        JsInvokeSafe.InvokeVoidAsync(js, "HabitinatorAiChat.drawerEnter", cancellationToken);

    public static Task SafeClearActionsAsync(IJSRuntime js, CancellationToken cancellationToken = default) =>
        JsInvokeSafe.InvokeVoidAsync(js, "HabitinatorAiChat.clearActions", cancellationToken);

    public static Task SafeDrawerLeaveAsync(IJSRuntime js, CancellationToken cancellationToken = default) =>
        JsInvokeSafe.InvokeVoidAsync(js, "HabitinatorAiChat.drawerLeave", cancellationToken);

    public static Task SafeScrollToBottomAsync(IJSRuntime js, CancellationToken cancellationToken = default) =>
        InvokeScrollAsync(js, "HabitinatorAiChat.scrollToBottom", cancellationToken);

    public static Task SafeScrollIfNearAsync(IJSRuntime js, CancellationToken cancellationToken = default) =>
        InvokeScrollAsync(js, "HabitinatorAiChat.scrollIfNear", cancellationToken);

    private static async Task InvokeScrollAsync(
        IJSRuntime js,
        string identifier,
        CancellationToken cancellationToken)
    {
        await ScriptLoaderJs.SafeLoadAsync(js, ScriptLoaderJs.AiChat, cancellationToken);
        await JsInvokeSafe.InvokeVoidAsync(js, identifier, cancellationToken);
    }
}

/// <summary>Typed JS interop wrapper for <c>HabitinatorCommandPalette</c>.</summary>
public static class CommandPaletteJs
{
    public static Task<bool> TryInitGlobalAsync<T>(
        IJSRuntime js,
        DotNetObjectReference<T> dotNetRef,
        CancellationToken cancellationToken = default)
        where T : class =>
        ScriptLoaderJs.TryLoadAndInvokeVoidAsync(
            js,
            [ScriptLoaderJs.CommandPalette],
            "HabitinatorCommandPalette.initGlobal",
            cancellationToken,
            dotNetRef);

    public static Task SafeOnOpenAsync(IJSRuntime js) =>
        SafeInvokeWithScriptAsync(js, "HabitinatorCommandPalette.onOpen");

    public static Task SafeOnCloseAsync(IJSRuntime js) =>
        SafeInvokeWithScriptAsync(js, "HabitinatorCommandPalette.onClose");

    public static Task SafeScrollSelectedIntoViewAsync(IJSRuntime js, string? selectedItemId) =>
        SafeInvokeWithScriptAsync(js, "HabitinatorCommandPalette.scrollSelectedIntoView", selectedItemId);

    public static async Task<string[]?> SafeLoadRecentAsync(IJSRuntime js, CancellationToken cancellationToken = default)
    {
        await ScriptLoaderJs.SafeLoadAsync(js, ScriptLoaderJs.CommandPalette, cancellationToken);
        return await JsInvokeSafe.InvokeAsync<string[]?>(js, "HabitinatorCommandPalette.loadRecent", cancellationToken);
    }

    public static async Task SafeSaveRecentAsync(
        IJSRuntime js,
        string[] recentIds,
        CancellationToken cancellationToken = default)
    {
        await ScriptLoaderJs.SafeLoadAsync(js, ScriptLoaderJs.CommandPalette, cancellationToken);
        await JsInvokeSafe.InvokeVoidAsync(js, "HabitinatorCommandPalette.saveRecent", cancellationToken, (object?)recentIds);
    }

    private static async Task SafeInvokeWithScriptAsync(IJSRuntime js, string identifier, params object?[] args)
    {
        await ScriptLoaderJs.SafeLoadAsync(js, ScriptLoaderJs.CommandPalette);
        await JsInvokeSafe.InvokeVoidAsync(js, identifier, args);
    }
}

/// <summary>Typed JS interop wrapper for <c>habBoardStore</c>.</summary>
public static class BoardStoreJs
{
    public static Task SafeRegisterOnHiddenAsync<T>(
        IJSRuntime js,
        DotNetObjectReference<T> dotNetRef)
        where T : class =>
        ScriptLoaderJs.TryLoadAndInvokeVoidAsync(
            js,
            [ScriptLoaderJs.BoardLocalStore],
            "habBoardStore.onHidden",
            CancellationToken.None,
            dotNetRef);

    public static Task SafeClearHiddenAsync(IJSRuntime js) =>
        JsInvokeSafe.InvokeVoidAsync(js, "habBoardStore.clearHidden");
}
