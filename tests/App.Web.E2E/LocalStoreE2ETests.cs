using System.Text.Json;

using FluentAssertions;

using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>
///     Exercises the real IndexedDB store script in a browser: the legacy whole-board blob
///     migrates into per-row storage, and later saves apply only the rows they name.
/// </summary>
public sealed class LocalStoreE2ETests
{
    private const string LegacyId = "11111111-1111-1111-1111-111111111111";

    [SkippableFact]
    public async Task Legacy_state_migrates_and_later_saves_are_incremental()
    {
        await WebE2E.EnsureBaseUrlReachableAsync();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        await page.GotoAsync($"{WebE2E.BaseUrl}/health");

        await WriteLegacyStateAsync(page);

        await page.AddScriptTagAsync(new PageAddScriptTagOptions
        {
            Url = $"{WebE2E.BaseUrl}/_content/App.Shared.RCL/js/boardLocalStore.js"
        });

        var result = await page.EvaluateAsync<JsonElement>(
            """
            async () => {
              const store = globalThis.habBoardStore;
              const migrated = JSON.parse(await store.load());

              await store.save(JSON.stringify({
                items: [{ id: '22222222-2222-2222-2222-222222222222', userKey: 'alice', section: 0, title: 'new', counter: 2 }]
              }));
              const afterInsert = JSON.parse(await store.load());

              await store.save(JSON.stringify({
                items: [{ id: '22222222-2222-2222-2222-222222222222', userKey: 'alice', section: 0, title: 'renamed', counter: 3 }],
                deletedItemIds: ['11111111-1111-1111-1111-111111111111']
              }));
              const afterUpdate = JSON.parse(await store.load());

              const db = await new Promise((resolve, reject) => {
                const open = indexedDB.open('habitinator-board', 2);
                open.onsuccess = () => resolve(open.result);
                open.onerror = () => reject(open.error);
              });
              const readValue = (key) => new Promise((resolve, reject) => {
                const tx = db.transaction('kv', 'readonly');
                const request = tx.objectStore('kv').get(key);
                request.onsuccess = () => resolve(request.result);
                request.onerror = () => reject(request.error);
              });
              const legacyKey = await readValue('board-state-v1');
              const readyKey = await readValue('board-store-v2-ready');
              db.close();

              return {
                migratedItems: migrated.items.length,
                migratedTitle: migrated.items[0].title,
                migratedUser: migrated.meta.boundUserKey,
                afterInsertItems: afterInsert.items.length,
                afterInsertCursor: afterInsert.meta.lastSyncCursorUtc,
                afterUpdateItems: afterUpdate.items.length,
                afterUpdateTitle: afterUpdate.items[0].title,
                afterUpdateCounter: afterUpdate.items[0].counter,
                legacyKey,
                readyKey
              };
            }
            """);

        result.GetProperty("migratedItems").GetInt32().Should().Be(1);
        result.GetProperty("migratedTitle").GetString().Should().Be("legacy");
        result.GetProperty("migratedUser").GetString().Should().Be("alice");
        result.GetProperty("afterInsertItems").GetInt32().Should().Be(2);
        result.GetProperty("afterInsertCursor").GetString().Should().Be("cursor-1");
        result.GetProperty("afterUpdateItems").GetInt32().Should().Be(1);
        result.GetProperty("afterUpdateTitle").GetString().Should().Be("renamed");
        result.GetProperty("afterUpdateCounter").GetInt32().Should().Be(3);
        result.GetProperty("legacyKey").ValueKind.Should().Be(JsonValueKind.Null);
        result.GetProperty("readyKey").GetString().Should().Be("1");
    }

    private static Task<JsonElement?> WriteLegacyStateAsync(IPage page) =>
        page.EvaluateAsync(
            $$"""
            async () => {
              const dbName = 'habitinator-board';
              await new Promise((resolve, reject) => {
                const request = indexedDB.deleteDatabase(dbName);
                request.onsuccess = () => resolve();
                request.onerror = () => reject(request.error);
                request.onblocked = () => resolve();
              });

              const db = await new Promise((resolve, reject) => {
                const request = indexedDB.open(dbName, 1);
                request.onupgradeneeded = () => request.result.createObjectStore('kv');
                request.onsuccess = () => resolve(request.result);
                request.onerror = () => reject(request.error);
              });

              const legacy = {
                items: [{ id: '{{LegacyId}}', userKey: 'alice', section: 0, title: 'legacy', counter: 1 }],
                outbox: [],
                meta: { boundUserKey: 'alice', lastSyncCursorUtc: 'cursor-1' }
              };
              await new Promise((resolve, reject) => {
                const tx = db.transaction('kv', 'readwrite');
                tx.objectStore('kv').put(JSON.stringify(legacy), 'board-state-v1');
                tx.oncomplete = () => resolve();
                tx.onerror = () => reject(tx.error);
              });
              db.close();
            }
            """);
}
