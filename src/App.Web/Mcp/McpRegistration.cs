using App.Web.Auth;
using App.Web.Services;

using ModelContextProtocol;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace App.Web.Mcp;

internal static class McpRegistration
{
    public static IServiceCollection AddHabitinatorMcp(this IServiceCollection services)
    {
        var version = typeof(McpRegistration).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
        services.AddMcpServer(options =>
        {
            options.ServerInfo = new ModelContextProtocol.Protocol.Implementation
            {
                Name = "habitinator",
                Title = "Habitinator board helper",
                Version = version,
            };
            options.ServerInstructions =
                "Habitinator board helper. Authenticate with a JWT bearer token, auth cookie, or MCP personal token. " +
                "Tokens can be scoped to full, tracking_only, or read_only. " +
                "Quick overview is available via get_board_summary or resources board://summary and board://summary.md. " +
                "Items can be targeted by itemId GUID or by title on toggle_item, habit_plus, habit_minus, get_item, archive_item, and daily completion. " +
                "get_snapshot and search_items accept format='markdown' for compact reading, and search_items accepts includeArchived=true. " +
                "Create items individually with create_item or in bulk with batch_create_items. " +
                "Habits move with habit_plus and habit_minus. Past dailies complete with daily_complete_for_date using 'yesterday' or yyyy-MM-dd. " +
                "Today toggles with toggle_item or batch_toggle_items. Bulk archive with bulk_archive and restore with bulk_unarchive. " +
                "Manage tags across items with rename_tag and delete_tag. " +
                "Item section is optional on ID-targeted mutations and auto-detected. " +
                "Past daily completion is append-only. No tool reverses a past daily completion. " +
                "Inspect timer totals with get_timer_summary and activity logs with list_activity_events. " +
                "Dates support yyyy-MM-dd and relative values 'today', 'yesterday', and 'tomorrow'. Times use HH:mm. " +
                "Fix the input and retry on InvalidParams. Reuse eventId on retry for log_activity and log_timer_session so the server logs the event once. " +
                "delete_item, import_data, and mass bulk_archive ask for elicitation confirmation. Clients without elicitation pass confirmToken instead.";
        })
        .WithHttpTransport(o =>
        {
            o.Stateless = true;
            o.SessionMode = HttpServerSessionMode.Stateless;
        })
        .WithToolsFromAssembly()
        .WithPromptsFromAssembly()
        .WithResourcesFromAssembly()
        .WithCompleteHandler(HandleCompleteAsync)
        .WithRequestFilters(b =>
        {
            b.AddListToolsFilter(ListToolsFilter);
            b.AddCallToolFilter(CallToolFilter);
            b.AddGetPromptFilter(GetPromptFilter);
            b.AddReadResourceFilter(ReadResourceFilter);
        });

        return services;
    }

#pragma warning disable S2139 // Filters must log and rethrow so the protocol returns the error to the caller.
    private static McpRequestHandler<ListToolsRequestParams, ListToolsResult> ListToolsFilter(
        McpRequestHandler<ListToolsRequestParams, ListToolsResult> next) =>
        async (ctx, ct) =>
        {
            var result = await next(ctx, ct);
            foreach (var tool in result.Tools)
            {
                tool.InputSchema = McpSchemaNormalizer.Normalize(tool.InputSchema);
                if (tool.OutputSchema.HasValue)
                {
                    tool.OutputSchema = McpSchemaNormalizer.Normalize(tool.OutputSchema.Value);
                }
            }

            return result;
        };

    private static McpRequestHandler<CallToolRequestParams, CallToolResult> CallToolFilter(
        McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        (ctx, ct) => HandleCallToolAsync(next, ctx, ct);

    private static async ValueTask<CallToolResult> HandleCallToolAsync(
        McpRequestHandler<CallToolRequestParams, CallToolResult> next,
        RequestContext<CallToolRequestParams> ctx,
        CancellationToken ct)
    {
        var scope = ctx.User?.FindFirst("scope")?.Value;
        EnforceToolScope(ctx.Params.Name, scope);

        var logger = GetLogger(ctx.Server.Services);
        var userId = AuthenticatedUserId.TryGet(ctx.User)?.ToString() ?? "anon";
        var argCount = ctx.Params.Arguments?.Count ?? 0;
        using var activity = AppTelemetry.Activity.StartActivity("mcp.tool");
        activity?.SetTag("mcp.tool", ctx.Params.Name);
        activity?.SetTag("mcp.arg_count", argCount);
        activity?.SetTag("user.id", userId);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            // Convert native arrays to strings before argument binding.
            if (ctx.Params.Arguments is not null)
            {
                McpArgumentNormalization.Normalize(ctx.Params.Name, ctx.Params.Arguments);
            }

            var result = await next(ctx, ct);
            AppTelemetry.RecordMcpTool(ctx.Params.Name, "ok", sw.ElapsedMilliseconds);
            logger?.LogInformation("MCP tool {Tool} user {User} args {Args} took {Ms}ms",
                ctx.Params.Name, userId, argCount, sw.ElapsedMilliseconds);
            return result;
        }
        catch (InputRequiredException)
        {
            AppTelemetry.RecordMcpTool(ctx.Params.Name, "elicitation", sw.ElapsedMilliseconds);
            throw;
        }
        catch (McpProtocolException)
        {
            // The message is already actionable. It names the field, the expected
            // format, and the received value. Never append raw inputs here.
            AppTelemetry.RecordMcpTool(ctx.Params.Name, "error", sw.ElapsedMilliseconds);
            throw;
        }
        catch (System.Text.Json.JsonException ex)
        {
            // Argument binding failed because the JSON shape is wrong. Name the
            // tool and the flexible fields so the agent can fix the input and retry.
            AppTelemetry.RecordMcpTool(ctx.Params.Name, "error", sw.ElapsedMilliseconds);
            logger?.LogWarning(ex, "MCP tool {Tool} argument binding failed", ctx.Params.Name);
            throw new McpProtocolException(
                $"Invalid arguments for tool '{ctx.Params.Name}': {TrimBindingMessage(ex.Message)} " +
                "tags accepts a comma-separated string or an array of strings, up to 500 characters. " +
                "checklistJson and json accept a JSON string or an array of {text, isDone}, " +
                "up to 8000 characters. Fix the input and retry.",
                McpErrorCode.InvalidParams);
        }
        catch (Exception ex)
        {
            // On an unexpected failure, log the full detail server-side and return
            // a safe message. Never leak tokens, secrets, or connection details.
            AppTelemetry.RecordMcpTool(ctx.Params.Name, "error", sw.ElapsedMilliseconds);
            logger?.LogError(ex, "MCP tool {Tool} failed", ctx.Params.Name);
            throw new McpProtocolException(
                $"Tool '{ctx.Params.Name}' failed unexpectedly. Retry once. " +
                "If it repeats, report the tool name and time.",
                McpErrorCode.InternalError);
        }
    }

    private static McpRequestHandler<GetPromptRequestParams, GetPromptResult> GetPromptFilter(
        McpRequestHandler<GetPromptRequestParams, GetPromptResult> next) =>
        (ctx, ct) => HandleGetPromptAsync(next, ctx, ct);

    private static async ValueTask<GetPromptResult> HandleGetPromptAsync(
        McpRequestHandler<GetPromptRequestParams, GetPromptResult> next,
        RequestContext<GetPromptRequestParams> ctx,
        CancellationToken ct)
    {
        var logger = GetLogger(ctx.Server.Services);
        var userId = AuthenticatedUserId.TryGet(ctx.User)?.ToString() ?? "anon";
        using var activity = AppTelemetry.Activity.StartActivity("mcp.prompt");
        activity?.SetTag("mcp.prompt", ctx.Params.Name);
        activity?.SetTag("user.id", userId);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            return await next(ctx, ct);
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "MCP prompt {Prompt} failed", ctx.Params.Name);
            throw;
        }
        finally
        {
            sw.Stop();
            logger?.LogInformation("MCP prompt {Prompt} user {User} took {Ms}ms",
                ctx.Params.Name, userId, sw.ElapsedMilliseconds);
        }
    }

    private static McpRequestHandler<ReadResourceRequestParams, ReadResourceResult> ReadResourceFilter(
        McpRequestHandler<ReadResourceRequestParams, ReadResourceResult> next) =>
        (ctx, ct) => HandleReadResourceAsync(next, ctx, ct);

    private static async ValueTask<ReadResourceResult> HandleReadResourceAsync(
        McpRequestHandler<ReadResourceRequestParams, ReadResourceResult> next,
        RequestContext<ReadResourceRequestParams> ctx,
        CancellationToken ct)
    {
        var logger = GetLogger(ctx.Server.Services);
        var userId = AuthenticatedUserId.TryGet(ctx.User)?.ToString() ?? "anon";
        using var activity = AppTelemetry.Activity.StartActivity("mcp.resource");
        activity?.SetTag("mcp.uri", ctx.Params.Uri);
        activity?.SetTag("user.id", userId);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            return await next(ctx, ct);
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "MCP resource {Uri} failed", ctx.Params.Uri);
            throw;
        }
        finally
        {
            sw.Stop();
            logger?.LogInformation("MCP resource {Uri} user {User} took {Ms}ms",
                ctx.Params.Uri, userId, sw.ElapsedMilliseconds);
        }
    }
#pragma warning restore S2139

    private static readonly string[] PeriodValues = ["last_7_days", "last_30_days", "this_month", "last_month"];

    private static async ValueTask<CompleteResult> HandleCompleteAsync(
        RequestContext<CompleteRequestParams> ctx, CancellationToken ct)
    {
        // Tool arguments do not support completions in the spec, only prompt
        // arguments and resource template parameters.
        if (ctx.Params.Ref is PromptReference prompt)
        {
            return await CompletePromptArgumentAsync(ctx, prompt, ct);
        }

        if (ctx.Params.Ref is ResourceTemplateReference resource)
        {
            return await CompleteResourceArgumentAsync(ctx, resource, ct);
        }

        return Complete([]);
    }

    private static async ValueTask<CompleteResult> CompletePromptArgumentAsync(
        RequestContext<CompleteRequestParams> ctx,
        PromptReference prompt,
        CancellationToken ct)
    {
        var partial = ctx.Params.Argument?.Value ?? "";
        return (prompt.Name, ctx.Params.Argument?.Name) switch
        {
            ("plan_day" or "review_week" or "daily_standup" or "weekly_retro" or "backlog_triage", "tag")
                => CompleteMatches(await GetTagsAsync(ctx, ct), partial),
            ("plan_day" or "daily_standup" or "evening_review", "date")
                => CompleteMatches(await GetPromptDatesAsync(ctx, ct), partial),
            ("review_week" or "weekly_retro", "period")
                => CompleteMatches(PeriodValues, partial),
            ("habit_coach", "habitId") => Complete(await GetHabitIdsAsync(ctx, partial, ct)),
            ("break_down_todo", "todoId") => Complete(await GetTodoIdsAsync(ctx, partial, ct)),
            ("streak_recovery", "dailyId") => Complete(await GetDailyIdsAsync(ctx, partial, ct)),
            _ => Complete([]),
        };
    }

    private static async ValueTask<CompleteResult> CompleteResourceArgumentAsync(
        RequestContext<CompleteRequestParams> ctx,
        ResourceTemplateReference resource,
        CancellationToken ct)
    {
        var uri = resource.Uri ?? "";
        var argumentName = ctx.Params.Argument?.Name;
        var partial = ctx.Params.Argument?.Value ?? "";
        if (uri.StartsWith("board://item/", StringComparison.Ordinal)
            && string.Equals(argumentName, "id", StringComparison.Ordinal))
        {
            return Complete(await GetItemIdsAsync(ctx, partial, ct));
        }

        if (uri.StartsWith("activity://day/", StringComparison.Ordinal)
            && string.Equals(argumentName, "date", StringComparison.Ordinal))
        {
            return CompleteMatches(await GetRecentDatesAsync(ctx, ct), partial);
        }

        return Complete([]);
    }

    private static CompleteResult CompleteMatches(IEnumerable<string> values, string partial)
    {
        var matches = values
            .Where(value => value.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
            .Take(20)
            .ToList();
        return Complete(matches);
    }

    private static async Task<IReadOnlyList<string>> GetPromptDatesAsync(
        RequestContext<CompleteRequestParams> ctx, CancellationToken ct)
    {
        var today = await GetTodayAsync(ctx, ct);
        var dates = new List<string> { FormatDate(today.AddDays(1)) };
        dates.AddRange(Enumerable.Range(0, 7).Select(i => FormatDate(today.AddDays(-i))));
        return dates;
    }

    private static async Task<IReadOnlyList<string>> GetRecentDatesAsync(
        RequestContext<CompleteRequestParams> ctx, CancellationToken ct)
    {
        var today = await GetTodayAsync(ctx, ct);
        return [.. Enumerable.Range(0, 7).Select(i => FormatDate(today.AddDays(-i)))];
    }

    private static string FormatDate(DateOnly date) =>
        date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static CompleteResult Complete(IReadOnlyList<string> values) => new()
    {
        Completion = new Completion { Values = [.. values], Total = values.Count, HasMore = false },
    };

    private static async Task<DateOnly> GetTodayAsync(RequestContext<CompleteRequestParams> ctx, CancellationToken ct)
    {
        var userId = AuthenticatedUserId.TryGet(ctx.User);
        if (!userId.HasValue || ctx.Services is null)
        {
            return DateOnly.FromDateTime(DateTime.UtcNow);
        }

        var boards = (BoardPersistenceService?)ctx.Services.GetService(typeof(BoardPersistenceService));
        return boards is null ? DateOnly.FromDateTime(DateTime.UtcNow) : await boards.TodayAsync(userId.Value, ct);
    }

    private static async Task<string[]> GetTagsAsync(RequestContext<CompleteRequestParams> ctx, CancellationToken ct)
    {
        var userId = AuthenticatedUserId.TryGet(ctx.User);
        if (!userId.HasValue || ctx.Services is null)
        {
            return [];
        }

        var boards = (BoardPersistenceService?)ctx.Services.GetService(typeof(BoardPersistenceService));
        return boards is null ? [] : await boards.GetDistinctTagsAsync(userId.Value, ct);
    }

    private static async Task<IReadOnlyList<string>> GetHabitIdsAsync(
        RequestContext<CompleteRequestParams> ctx, string partial, CancellationToken ct)
    {
        var userId = AuthenticatedUserId.TryGet(ctx.User);
        if (!userId.HasValue || ctx.Services is null)
        {
            return [];
        }

        var boards = (BoardPersistenceService?)ctx.Services.GetService(typeof(BoardPersistenceService));
        if (boards is null)
        {
            return [];
        }

        var habits = await boards.SearchItemsAsync(userId.Value, null, null, App.Shared.RCL.Models.BoardSection.Habit, 50, false, ct);
        return habits
            .Where(h => h.Id.ToString("D").StartsWith(partial, StringComparison.OrdinalIgnoreCase)
                || h.Title.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
            .Select(h => h.Id.ToString("D"))
            .Take(20)
            .ToList();
    }

    private static async Task<IReadOnlyList<string>> GetItemIdsAsync(
        RequestContext<CompleteRequestParams> ctx, string partial, CancellationToken ct)
    {
        var userId = AuthenticatedUserId.TryGet(ctx.User);
        if (!userId.HasValue || ctx.Services is null)
        {
            return [];
        }

        var boards = (BoardPersistenceService?)ctx.Services.GetService(typeof(BoardPersistenceService));
        if (boards is null)
        {
            return [];
        }

        var items = await boards.SearchItemsAsync(userId.Value, null, null, null, 50, false, ct);
        return items
            .Where(i => i.Id.ToString("D").StartsWith(partial, StringComparison.OrdinalIgnoreCase)
                || i.Title.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
            .Select(i => i.Id.ToString("D"))
            .Take(20)
            .ToList();
    }

    private static async Task<IReadOnlyList<string>> GetTodoIdsAsync(
        RequestContext<CompleteRequestParams> ctx, string partial, CancellationToken ct)
    {
        var userId = AuthenticatedUserId.TryGet(ctx.User);
        if (!userId.HasValue || ctx.Services is null)
        {
            return [];
        }

        var boards = (BoardPersistenceService?)ctx.Services.GetService(typeof(BoardPersistenceService));
        if (boards is null)
        {
            return [];
        }

        var todos = await boards.SearchItemsAsync(userId.Value, null, null, App.Shared.RCL.Models.BoardSection.Todo, 50, false, ct);
        return todos
            .Where(t => t.Id.ToString("D").StartsWith(partial, StringComparison.OrdinalIgnoreCase)
                || t.Title.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
            .Select(t => t.Id.ToString("D"))
            .Take(20)
            .ToList();
    }

    private static async Task<IReadOnlyList<string>> GetDailyIdsAsync(
        RequestContext<CompleteRequestParams> ctx, string partial, CancellationToken ct)
    {
        var userId = AuthenticatedUserId.TryGet(ctx.User);
        if (!userId.HasValue || ctx.Services is null)
        {
            return [];
        }

        var boards = (BoardPersistenceService?)ctx.Services.GetService(typeof(BoardPersistenceService));
        if (boards is null)
        {
            return [];
        }

        var dailies = await boards.SearchItemsAsync(userId.Value, null, null, App.Shared.RCL.Models.BoardSection.Daily, 50, false, ct);
        return dailies
            .Where(d => d.Id.ToString("D").StartsWith(partial, StringComparison.OrdinalIgnoreCase)
                || d.Title.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
            .Select(d => d.Id.ToString("D"))
            .Take(20)
            .ToList();
    }

    public static IEndpointRouteBuilder MapHabitinatorMcp(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapMcp("/mcp")
            .RequireCors("McpPublic")
            .DisableAntiforgery()
            .RequireAuthorization("BoardOrJwt")
            .RequireRateLimiting("mcp");
        return endpoints;
    }

    private static void EnforceToolScope(string toolName, string? scope)
    {
        var normalized = App.Shared.RCL.Models.McpTokenScopes.Normalize(scope);
        if (normalized == App.Shared.RCL.Models.McpTokenScopes.Full)
        {
            return;
        }

        var isRead = IsReadOnlyTool(toolName);
        if (normalized == App.Shared.RCL.Models.McpTokenScopes.ReadOnly)
        {
            if (!isRead)
            {
                throw new McpProtocolException(
                    $"Token scope 'read_only' permits read-only tools and resources only. Tool '{toolName}' was blocked.",
                    McpErrorCode.InvalidRequest);
            }

            return;
        }

        if (normalized == App.Shared.RCL.Models.McpTokenScopes.TrackingOnly)
        {
            if (isRead || IsTrackingTool(toolName))
            {
                return;
            }

            throw new McpProtocolException(
                $"Token scope 'tracking_only' permits tracking tools such as toggle_item, habit_plus, habit_minus, daily_complete_for_date, log_timer_session, and read-only tools only. Tool '{toolName}' was blocked.",
                McpErrorCode.InvalidRequest);
        }
    }

    private static bool IsReadOnlyTool(string name) =>
        name.StartsWith("get_", StringComparison.Ordinal)
        || name.StartsWith("list_", StringComparison.Ordinal)
        || name.StartsWith("search_", StringComparison.Ordinal)
        || string.Equals(name, "export_data", StringComparison.Ordinal);

    private static bool IsTrackingTool(string name) =>
        string.Equals(name, "toggle_item", StringComparison.Ordinal)
        || string.Equals(name, "batch_toggle_items", StringComparison.Ordinal)
        || string.Equals(name, "habit_plus", StringComparison.Ordinal)
        || string.Equals(name, "habit_minus", StringComparison.Ordinal)
        || string.Equals(name, "daily_complete_for_date", StringComparison.Ordinal)
        || string.Equals(name, "daily_skip_for_date", StringComparison.Ordinal)
        || string.Equals(name, "log_timer_session", StringComparison.Ordinal)
        || string.Equals(name, "log_activity", StringComparison.Ordinal)
        || string.Equals(name, "set_checklist_item_done", StringComparison.Ordinal);

    private static ILogger? GetLogger(IServiceProvider? services)
    {
        var factory = services?.GetService(typeof(ILoggerFactory)) as ILoggerFactory;
        return factory?.CreateLogger("Habitinator.Mcp");
    }

    private static string TrimBindingMessage(string message)
    {
        var singleLine = message.Replace('\r', ' ').Replace('\n', ' ');
        return singleLine.Length <= 200 ? singleLine : singleLine[..200] + " (truncated)";
    }
}
