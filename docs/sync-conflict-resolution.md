# Sync conflict resolution strategy

Habitinator is local-first with an outbound outbox queue. MAUI keeps the local mirror in SQLite. The web app keeps it in IndexedDB with an in-memory read cache. Both hosts run the same data service, `LocalFirstBoardDataService`, over the `IBoardLocalStore` contract. Sync runs in the background. On HTTP 409, the client resolves the conflict without blocking you or prompting you.

The background loop is adaptive. It polls every 30 seconds while work is queued. It polls every 60 seconds after an error, every 5 minutes when idle or paused, and every 15 minutes while offline or backgrounded. Each gap has 20% jitter. A mutation, a visibility change, a reconnect, and a hub event wake it immediately. When the MAUI window stops, the app runs one last drain with a five-second budget before it marks sync inactive.

Android also schedules a unique WorkManager job every 15 minutes with a network constraint. The worker runs a short hidden drain and respects the pause preference and the coordinator lease. When the MAUI container is not ready, it asks for a retry. iOS and the web still rely on resume, reconnect, and visibility triggers.

A mutation commits the local row and its outbox entry together before the UI call returns. So a killed tab or process cannot show a change that never reached the device store. On the web, open tabs take a Web Locks lease so only one drains the outbox, and a `BroadcastChannel` message refreshes the other tabs. A registered background sync wakes a hidden client when the connection returns.

Resolution runs in this order:

## Content-aware verification

Before comparing timestamps, the system checks if the local version's contents match the server's version exactly. The system compares the following fields:

* Title
* Completion status, `IsCompleted`
* Habit counter, `Counter` and `NegativeCounter`
* Notes and Tags
* Checklist items, `ChecklistJson`
* Section-specific configurations, for example reset periods, due dates, and start dates
* Drag-and-drop ordering, `SortOrder`
* Archive status, `IsArchived`

If all user-facing content fields match exactly, the conflict is a trivial metadata collision. The client keeps the server version. The client moves the local tracking timestamp to the server value. The client drops the duplicate outbox operation.

## Last-Write-Wins (LWW) and field merge

If content differs, the client compares timestamps:

* **Local timestamp.** The time the edit entered the local outbox, `BoardOutboxEntry.CreatedAtUtc`. The client converts this value into the server clock before comparing. The offset comes from the `Date` header of the 409 response. The conversion removes device clock skew. A device clock that runs hours fast or slow no longer decides the winner. If the header is missing, the client compares the raw local time.
* **Server timestamp.** The time when the item was last updated on the server, `BoardItem.ServerUpdatedAtUtc`.

The conversion is accurate to one network round trip. Two edits within that window still resolve by the raw comparison.

### Field-level merge

Every mutation records the row as it looked before the edit in `BoardOutboxEntry.BaseItemJson`. The 409 handler uses that snapshot as the common base for a three-way merge:

* A field only the device changed keeps the device value.
* A field only the server changed keeps the server value.
* A field both sides changed follows the later write. The local timestamp comparison above decides which write that is.

Full `UpdateHabit`, `UpdateTodo`, and `UpdateDaily` operations send every editable field, so the client rebuilds the payload from the merged row and retries it on top of the server version. A server edit to tags is not lost because the device renamed the title at the same time.

A scoped operation (`Rename`, `Toggle`, `Archive`, `Unarchive`, `Move`) changes one field. When the server did not change that field, the client replays the operation on top of the server version even if the server edit is newer. When the server did change the same field, the later write wins.

A conflict with no base snapshot, for example an entry queued by an older build, falls back to plain last-write-wins.

### Resolution paths

* **Device edit is newer and cannot be merged, `LocalTime >= ServerTime`.** The client keeps the local device version. It rewrites the outbox entry with the server concurrency version and retries it. The server accepts the retry.
* **Server edit is newer and cannot be merged, `LocalTime < ServerTime`.** The client keeps the server version. It deletes the conflicting local outbox operation and writes the server properties into the local mirror.
* **The client never drops additive operations.** `HabitIncrement`, `HabitDecrement`, and `CompleteDailyForDate` retry on top of the server version. Both sides count. Merges stay silent. The **sync icon** opens the merge log. When the server wins, the losing device row is kept in a per-user journal, capped at 20 entries, and the log offers **Restore my version** to queue it again.

Checklist rows merge by their stable item id, and tags merge as a set. Two devices checking different subtasks, or adding different tags, keep both.

## Offline queue health

The client quarantines operations that fail 8 times with a deterministic error, such as a 4xx response. Network failures, timeouts, and 5xx responses are transient. They back off but never quarantine, so a server outage cannot block your edits. One failed operation no longer blocks newer ones. The rest of the pass skips it and tries the next due operation.

The **sync icon** shows the pending count. The icon opens a list with `AttemptCount`, `LastError`, **Retry**, and **Discard**. Retry clears the counter and backoff for that operation. Discard removes every operation for the item, restores the local row from its base snapshot or deletes a pending create, and forces a full pull. The pull makes the item converge from the server. The pending count is the board outbox plus queued activity events. Failed settings writes stay on the device. The client sends them on the next read or save.

A failed device-store write sets `LocalStoreProblem`. The sync indicator shows **Not saved**, and a toast explains that changes are not durable on this device.

## Activity events and statistics

Activity events are append-only. The web client keeps them in IndexedDB. MAUI keeps them in the SQLite database. Every row carries the user key, and the client imports the old single-document JSON log once and clears it.

The statistics page reads the local event log before the network when no cached overview exists. After a successful activity flush, the client reads `GET /api/activity/cursor`. The cursor combines the event count and the newest event timestamp. The client drops its cached views only when the cursor changed, so a flush that added nothing new keeps the cache.

The local log keeps about 400 days. Appends prune older rows at most once per hour, so the local log does not grow without bound. The server stays the long-range source for periods the device has not stored.

Range reads use the `(UserKey, OccurredAtUtcTicks)` index in SQLite and a `[userKey, sort]` compound index in IndexedDB. The statistics page therefore does not load the whole log to show one period.

## Offline shell

The service worker keeps an anonymous copy of the app shell for offline reloads. App navigations go to the network first while online, so the server renders the signed-in email, language, and theme into the document. When the request fails, the cached shell boots the WebAssembly client, which restores identity and board data from local storage. The shell cache never holds an authenticated response.

## Settings documents

Preferences and notification settings sync separately from the board. Each document carries a version, returned as the `ETag` header on `GET /api/settings/preferences` and `GET /api/settings/notifications`.

The local-first settings service stores three values per user: the current document, the base document from the last server read, and that read's version. A save writes the new document and a pending envelope with the base, version, and new value. The PUT sends `If-Match` with the base version.

On a version mismatch the server returns 409 with the current document and its `ETag`. The client merges three ways:

* A field only the device changed keeps the device value.
* A field only the server changed keeps the server value.
* A field both sides changed keeps the device value, because that is the write being sent now.
* Nested objects, including `Ai`, merge field by field.

The merged document is saved locally and retried on top of the server version. If the merge equals the server document, the client accepts the server copy and drops the retry. At most three conflict rounds run. A newer save that arrives mid-flight updates the pending base instead of being overwritten.

The AI API key stays write-only. The version is a server-assigned UUID, so a merged write sends the key only when the user typed or cleared it. Every server write to a settings document bumps its version, including the import service, MCP tools, and the key encryption pass.

Requests without `If-Match` still write. That keeps older clients working, at the cost of last-device-wins for those clients. Pending settings written before this protocol use a raw document key and go out without a precondition.

## Why SQLite and IndexedDB can mirror PostgreSQL

Sync goes through the HTTP API. The client and the server share three data types: `BoardSnapshot`, `BoardSyncDelta`, and `BoardItem`. There is no shared schema and no log shipping between the databases.

`BoardPersistenceService` translates the server storage model into the shared types. PostgreSQL-only details stay on the server:

* `jsonb` columns hold per-user settings, `NotificationSettingsJson` and `UserPreferencesJson`. Those settings sync through separate settings endpoints, never through the board mirror.
* `ChecklistJson` is `text` in PostgreSQL and `TEXT` in SQLite. Every store keeps it as an opaque string. `DailyChecklistJson` validates and normalizes it.
* Native types map to portable equivalents: `uuid` to `TEXT`, `timestamptz` to ISO-8601 `TEXT`, `boolean` to `INTEGER`, `double` to `REAL`, dates to `TEXT`. GIN indexes, cascades, and the idempotency table stay server-side.

The sync protocol enforces correctness: `Idempotency-Key` headers, `X-Board-Expected-Updated-At-Utc` version checks, HTTP 409 with the server row in the body, the outbox queue, and the content check, merge, and write-order stages above. The client mirror is a cache with a write queue. PostgreSQL is the source of truth.

## Protocol versioning

`BoardSnapshot.ProtocolVersion`, `BoardSyncDelta.ProtocolVersion`, and `UserDataExportDto.FormatVersion` all carry `BoardProtocolVersion.Current`. Every board read and mutation response also sends it in `X-Board-Protocol-Version`. Read the current value in `src/App.Shared.RCL/Models/BoardProtocolVersion.cs`.

If the delta version is newer than the client understands, the client discards the delta and loads a full snapshot. Snapshots cached before versioning deserialize to 0, and the client reads them as version 1. The import service reads export files without a version as version 1.
