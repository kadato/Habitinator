# Architecture

High-level module layout and dependency invariants for Habitinator.

## Top-level projects

| Project | Role |
| :--- | :--- |
| `src/App.Shared.RCL` | Shared domain models, sync coordinator, client services, trim-safe JSON (`SharedJson`), Razor UI shell, and CSS tokens. |
| `src/App.Shared.RCL.Features` | Lazy-loaded feature UI (statistics, upcoming schedule, settings, AI, MCP). |
| `src/App.LocalBoard.Sqlite` | Local-first SQLite WAL store (`LocalBoardDbContext`, `SqliteBoardLocalStore`, `SqliteActivityEventLocalStore`). |
| `src/App.MAUI` | Native mobile/desktop Blazor Hybrid host, SignalR hub client (`MauiBoardHubService`), `WorkManager` background sync, daily reminders, and widget snapshot publisher. |
| `src/App.Web.Client` | Blazor WebAssembly client host. |
| `src/App.Web` | ASP.NET Core API, PostgreSQL EF Core persistence, `BoardHub` SignalR server, and Streamable HTTP MCP server (`src/App.Web/Mcp/`). |
| `src/AppHost` | .NET Aspire orchestration host for local development. |

## Negative invariants

- `src/App.Shared.RCL` must never depend on `src/App.MAUI`, `src/App.Web`, or `src/App.LocalBoard.Sqlite`.
- `src/App.LocalBoard.Sqlite` must never depend on `src/App.MAUI` or `src/App.Web`.
- Feature Razor components must not branch on `Platform.OS`/MAUI APIs directly; platform behavior sits behind interfaces registered by each host.
- Widgets must never open the live SQLite database directly; they read the flat atomic JSON snapshot exported by `MauiTodayDailiesWidgetService`.
- Client-side serialization in shared/MAUI code must go through `SharedJson` (`SharedJsonSerializerContext`) rather than reflection-based `JsonSerializer`.
- All transport retries for SignalR and sync stay in their single owner (`MauiBoardHubService` / `BoardSyncCoordinator`).
- Destructive MCP tools must verify signed `requestState` (or explicit `confirmToken`) bound to the canonical arguments before executing.
