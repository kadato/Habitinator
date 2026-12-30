# Glossary

Canonical domain and protocol terms used across code, docs, and MCP tools.

## Core domain

- **Board**: A user's collection of items grouped by `BoardSection`.
- **BoardSection**: One of `Habit`, `Daily`, or `Todo`.
- **Habit**: Repeatable counter/action item with `habit_plus` and `habit_minus`.
- **Daily**: Recurring scheduled item completed or skipped per calendar day (`LocalDay`).
- **Todo**: One-off or repeating task with optional due date (`TodoDueDate`), priority, and checklist.
- **Tombstone**: Soft-deleted row (`DeletedAtUtc != null`) returned in `DeletedItemIds` during delta sync.
- **LocalOnlyMode**: Offline-only MAUI mode backed solely by SQLite with no server sync or SignalR hub.

## Sync & local storage

- **Outbox**: Durable `BoardOutboxRow` queue in SQLite storing pending client mutations before server confirmation.
- **Watermark / Cursor**: Composite `watermark|id` token (`LastSyncCursorUtc`) representing the exclusive delta sync position.
- **Widget Snapshot**: Atomic flat JSON file (`today-dailies-widget.json`) containing `{ IsSignedIn, Dailies, UpdatedAtUtc, ExpiresAtUtc }`.
- **BoardHub**: SignalR hub at `/hubs/board` sending `BoardChanged` pokes (contentless notifications that trigger delta pulls) and `Ping` liveness probes.

## Canonical MCP tool names

- Read: `get_board_summary`, `get_snapshot`, `get_item`, `get_archived`, `get_sync_delta`, `get_streaks`, `search_items`, `list_tags`, `get_overview`, `get_activity_overview`, `get_dashboard`, `get_daily_contributions`, `get_habit_contributions`, `get_day_detail`, `list_activity_events`, `get_checklist`, `get_preferences`, `get_notification_settings`, `get_due_digest`, `get_timer_summary`, `export_data`.
- Create/Edit: `create_item`, `create_items`, `batch_create_items`, `toggle_item`, `batch_toggle_items`, `reorder_item`, `rename_item`, `set_due_date`, `set_priority`, `update_tags`, `append_notes`, `rename_tag`, `delete_tag`, `update_habit`, `set_habit_weekdays`, `update_daily`, `set_daily_weekdays`, `update_todo`, `add_checklist_item`, `set_checklist_item_done`, `remove_checklist_item`, `set_checklist`, `put_preferences`, `set_preferences_json`, `put_notification_settings`, `set_notification_settings_json`.
- Tracking: `habit_plus`, `habit_minus`, `daily_complete_for_date`, `daily_skip_for_date`, `log_activity`, `log_past_activity`, `log_timer_session`.
- Lifecycle/Destructive: `archive_item`, `bulk_archive`, `unarchive_item`, `bulk_unarchive`, `delete_item`, `import_data`.
