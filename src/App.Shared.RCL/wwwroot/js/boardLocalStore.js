globalThis.habBoardStore = (function () {
  var DB_NAME = "habitinator-board";
  var DB_VERSION = 2;
  var LEGACY_STORE = "kv";
  var ITEM_STORE = "items";
  var OUTBOX_STORE = "outbox";
  var META_KEY = "board-meta-v2";
  var READY_KEY = "board-store-v2-ready";
  var LEGACY_STATE_KEY = "board-state-v1";
  var LEGACY_TS_KEY = "board-state-v1-ts";
  var LEGACY_CHUNK_COUNT_KEY = "board-state-v1-chunks";
  var LEGACY_CHUNK_PREFIX = "board-state-v1-chunk-";
  var LEGACY_CHUNK_LIMIT = 64;
  var LS_KEY = "habitinator_board_state_v1";
  var LS_TS_KEY = "habitinator_board_state_v1_ts";
  var dbPromise = null;
  var hiddenHandler = null;
  var legacyChecked = false;
  var preloadPartsPromise = null;

  function openDb() {
    if (dbPromise) {
      return dbPromise;
    }

    dbPromise = new Promise(function (resolve, reject) {
      try {
        var req = indexedDB.open(DB_NAME, DB_VERSION);
        req.onupgradeneeded = function () {
          var db = req.result;
          if (!db.objectStoreNames.contains(LEGACY_STORE)) {
            db.createObjectStore(LEGACY_STORE);
          }
          if (!db.objectStoreNames.contains(ITEM_STORE)) {
            db.createObjectStore(ITEM_STORE);
          }
          if (!db.objectStoreNames.contains(OUTBOX_STORE)) {
            db.createObjectStore(OUTBOX_STORE);
          }
        };
        req.onsuccess = function () {
          resolve(req.result);
        };
        req.onerror = function () {
          reject(req.error);
        };
      } catch (err) {
        reject(err);
      }
    });

    return dbPromise;
  }

  function txDone(tx) {
    return new Promise(function (resolve, reject) {
      tx.oncomplete = function () {
        resolve();
      };
      tx.onerror = function () {
        reject(tx.error || new Error("IndexedDB transaction failed."));
      };
      tx.onabort = function () {
        reject(tx.error || new Error("IndexedDB transaction aborted."));
      };
    });
  }

  async function idbGet(storeName, key) {
    const db = await openDb();
    return new Promise(function (resolve, reject) {
      try {
        var tx = db.transaction(storeName, "readonly");
        var q = tx.objectStore(storeName).get(key);
        q.onsuccess = function () {
          resolve(q.result == null ? null : q.result);
        };
        q.onerror = function () {
          reject(q.error);
        };
      } catch (err) {
        reject(err);
      }
    });
  }

  async function idbGetAll(storeName) {
    const db = await openDb();
    return new Promise(function (resolve, reject) {
      try {
        var tx = db.transaction(storeName, "readonly");
        var q = tx.objectStore(storeName).getAll();
        q.onsuccess = function () {
          resolve(q.result || []);
        };
        q.onerror = function () {
          reject(q.error);
        };
      } catch (err) {
        reject(err);
      }
    });
  }

  async function idbSet(storeName, key, val) {
    const db = await openDb();
    return new Promise(function (resolve, reject) {
      var tx;
      try {
        tx = db.transaction(storeName, "readwrite");
      } catch (err) {
        reject(err);
        return;
      }

      try {
        tx.objectStore(storeName).put(val, key);
      } catch (err) {
        try {
          tx.abort();
        } catch {
          // Abort is best effort. The rejection below reports the failure.
        }

        reject(err);
        return;
      }

      // Resolve only after the transaction commits. A request success can be
      // reported before the write is durable.
      txDone(tx).then(resolve, reject);
    });
  }

  function toTs(val) {
    var n = Number.parseInt(val, 10);
    return Number.isNaN(n) ? 0 : n;
  }

  function lsGet(key) {
    try {
      return localStorage.getItem(key);
    } catch (err) {
      return null;
    }
  }

  function lsGetTs() {
    return toTs(lsGet(LS_TS_KEY));
  }

  function lsClear() {
    try {
      localStorage.removeItem(LS_KEY);
      localStorage.removeItem(LS_TS_KEY);
    } catch (err) {
      // Clear is best effort. IndexedDB deletes still run.
    }
  }

  function clearLegacyStore(store) {
    store.delete(LEGACY_STATE_KEY);
    store.delete(LEGACY_TS_KEY);
    store.delete(LEGACY_CHUNK_COUNT_KEY);
    for (var i = 0; i < LEGACY_CHUNK_LIMIT; i++) {
      store.delete(LEGACY_CHUNK_PREFIX + i);
    }
  }

  async function readLegacyChunks() {
    try {
      const countRaw = await idbGet(LEGACY_STORE, LEGACY_CHUNK_COUNT_KEY)
        .catch(function () { return null; });
      const count = toTs(countRaw);
      if (!count || count <= 0 || count > LEGACY_CHUNK_LIMIT) {
        return null;
      }

      const reads = [];
      for (let i = 0; i < count; i++) {
        reads.push(idbGet(LEGACY_STORE, LEGACY_CHUNK_PREFIX + i)
          .catch(function () { return null; }));
      }

      const chunks = await Promise.all(reads);
      for (const chunk of chunks) {
        if (typeof chunk !== "string") {
          return null;
        }
      }

      return chunks.join("");
    } catch (error_) {
      // An unreadable chunk means there is no legacy state to migrate.
    }
    return null;
  }

  async function readLegacyRaw() {
    try {
      const chunked = await readLegacyChunks();
      if (chunked != null && chunked.length > 0) {
        return chunked;
      }

      const vals = await Promise.all([
        idbGet(LEGACY_STORE, LEGACY_STATE_KEY).catch(function () { return null; }),
        idbGet(LEGACY_STORE, LEGACY_TS_KEY).catch(function () { return null; })
      ]);
      const raw = vals[0];
      const lsRaw = lsGet(LS_KEY);
      if (lsRaw != null && (raw == null || lsGetTs() > toTs(vals[1]))) {
        return lsRaw;
      }

      return raw != null ? raw : lsRaw;
    } catch (error_) {
      // A failed legacy read falls back to localStorage.
    }
    return lsGet(LS_KEY);
  }

  function writeMigratedState(db, state) {
    return new Promise(function (resolve, reject) {
      var tx;
      try {
        tx = db.transaction([ITEM_STORE, OUTBOX_STORE, LEGACY_STORE], "readwrite");
      } catch (err) {
        reject(err);
        return;
      }

      var items = tx.objectStore(ITEM_STORE);
      var outbox = tx.objectStore(OUTBOX_STORE);
      var kv = tx.objectStore(LEGACY_STORE);
      try {
        clearLegacyStore(kv);
        (Array.isArray(state.items) ? state.items : []).forEach(function (item) {
          if (item?.id) {
            items.put(JSON.stringify(item), item.id);
          }
        });
        (Array.isArray(state.outbox) ? state.outbox : []).forEach(function (entry) {
          if (entry?.operationId) {
            outbox.put(JSON.stringify(entry), entry.operationId);
          }
        });
        if (state.meta) {
          kv.put(JSON.stringify(state.meta), META_KEY);
        }
        kv.put("1", READY_KEY);
      } catch (err) {
        try {
          tx.abort();
        } catch {
          // Abort is best effort. The rejection below reports the failure.
        }

        reject(err);
        return;
      }

      txDone(tx).then(resolve, reject);
    });
  }

  function clearLegacyState(db) {
    return new Promise(function (resolve, reject) {
      var tx;
      try {
        tx = db.transaction(LEGACY_STORE, "readwrite");
      } catch (err) {
        reject(err);
        return;
      }

      clearLegacyStore(tx.objectStore(LEGACY_STORE));
      txDone(tx).then(resolve, reject);
    }).then(function () {
      lsClear();
    });
  }

  async function migrateLegacy(db) {
    if (legacyChecked) {
      return;
    }

    const ready = await idbGet(LEGACY_STORE, READY_KEY)
      .catch(function () { return null; });
    if (ready) {
      legacyChecked = true;
      return;
    }

    const raw = await readLegacyRaw();
    if (!raw) {
      legacyChecked = true;
      try {
        await idbSet(LEGACY_STORE, READY_KEY, "1");
      } catch (error_) {
        // The marker is an optimization. A missing one only repeats the scan.
      }
      return;
    }

    var state = null;
    try {
      state = JSON.parse(raw);
    } catch (error_) {
      state = null;
    }

    if (!state) {
      await clearLegacyState(db);
      legacyChecked = true;
      try {
        await idbSet(LEGACY_STORE, READY_KEY, "1");
      } catch (error_) {
        // The marker is an optimization. A missing one only repeats the scan.
      }
      return;
    }

    await writeMigratedState(db, state);
    legacyChecked = true;
    lsClear();
  }

  function assembleState(items, outbox, meta) {
    var itemRows = (items || []).filter(function (x) {
      return typeof x === "string" && x.length > 0;
    });
    var outboxRows = (outbox || []).filter(function (x) {
      return typeof x === "string" && x.length > 0;
    });
    if (itemRows.length === 0 && outboxRows.length === 0 && !meta) {
      return null;
    }

    var metaRaw = typeof meta === "string" && meta.length > 0 ? meta : "{}";
    return "{\"items\":[" + itemRows.join(",") + "],\"outbox\":[" + outboxRows.join(",") + "],\"meta\":" + metaRaw + "}";
  }

  function writeStoreChanges(db, opts) {
    return new Promise(function (resolve, reject) {
      var needMeta = Boolean(opts.clearAll || opts.hasMeta || !legacyChecked);
      var stores = needMeta ? [ITEM_STORE, OUTBOX_STORE, LEGACY_STORE] : [ITEM_STORE, OUTBOX_STORE];
      var tx;
      try {
        tx = db.transaction(stores, "readwrite");
      } catch (err) {
        reject(err);
        return;
      }

      var items = tx.objectStore(ITEM_STORE);
      var outbox = tx.objectStore(OUTBOX_STORE);
      var kv = needMeta ? tx.objectStore(LEGACY_STORE) : null;
      try {
        if (opts.clearAll) {
          items.clear();
          outbox.clear();
          kv.delete(META_KEY);
          clearLegacyStore(kv);
          lsClear();
        }

        if (opts.replaceItems) {
          items.clear();
        }

        (Array.isArray(opts.deletedItemIds) ? opts.deletedItemIds : []).forEach(function (id) {
          if (id) {
            items.delete(id);
          }
        });
        opts.writeItems(items);

        if (opts.replaceOutbox) {
          outbox.clear();
        }

        (Array.isArray(opts.deletedOutboxIds) ? opts.deletedOutboxIds : []).forEach(function (id) {
          if (id) {
            outbox.delete(id);
          }
        });
        opts.writeOutbox(outbox);

        if (kv) {
          opts.writeMeta(kv);
          if (!legacyChecked || opts.clearAll) {
            kv.put("1", READY_KEY);
          }
        }
      } catch (err) {
        try {
          tx.abort();
        } catch {
          // Abort is best effort. The rejection below reports the failure.
        }

        reject(err);
        return;
      }

      txDone(tx).then(resolve, reject);
    });
  }

  function applyPayload(db, payload) {
    return writeStoreChanges(db, {
      clearAll: Boolean(payload.clearAll),
      replaceItems: Boolean(payload.replaceItems),
      deletedItemIds: payload.deletedItemIds,
      replaceOutbox: Boolean(payload.replaceOutbox),
      deletedOutboxIds: payload.deletedOutboxIds,
      hasMeta: Boolean(payload.meta),
      writeItems: function (items) {
        (Array.isArray(payload.items) ? payload.items : []).forEach(function (item) {
          if (item?.id) {
            items.put(JSON.stringify(item), item.id);
          }
        });
      },
      writeOutbox: function (outbox) {
        (Array.isArray(payload.outbox) ? payload.outbox : []).forEach(function (entry) {
          if (entry?.operationId) {
            outbox.put(JSON.stringify(entry), entry.operationId);
          }
        });
      },
      writeMeta: function (kv) {
        if (payload.meta) {
          kv.put(JSON.stringify(payload.meta), META_KEY);
        }
      }
    });
  }

  function applySerializedParts(db, args) {
    return writeStoreChanges(db, {
      clearAll: Boolean(args.clearAll),
      replaceItems: Boolean(args.replaceItems),
      deletedItemIds: args.deletedItemIds,
      replaceOutbox: Boolean(args.replaceOutbox),
      deletedOutboxIds: args.deletedOutboxIds,
      hasMeta: typeof args.metaJson === "string" && args.metaJson.length > 0,
      writeItems: function (items) {
        if (Array.isArray(args.itemIds) && Array.isArray(args.itemJsons)) {
          var len = Math.min(args.itemIds.length, args.itemJsons.length);
          for (var i = 0; i < len; i++) {
            if (args.itemIds[i] && typeof args.itemJsons[i] === "string") {
              items.put(args.itemJsons[i], args.itemIds[i]);
            }
          }
        }
      },
      writeOutbox: function (outbox) {
        if (Array.isArray(args.outboxIds) && Array.isArray(args.outboxJsons)) {
          var len = Math.min(args.outboxIds.length, args.outboxJsons.length);
          for (var i = 0; i < len; i++) {
            if (args.outboxIds[i] && typeof args.outboxJsons[i] === "string") {
              outbox.put(args.outboxJsons[i], args.outboxIds[i]);
            }
          }
        }
      },
      writeMeta: function (kv) {
        if (typeof args.metaJson === "string" && args.metaJson.length > 0) {
          kv.put(args.metaJson, META_KEY);
        }
      }
    });
  }

  function readAllPartsTx(db) {
    return new Promise(function (resolve, reject) {
      try {
        var tx = db.transaction([ITEM_STORE, OUTBOX_STORE, LEGACY_STORE], "readonly");
        var itemsReq = tx.objectStore(ITEM_STORE).getAll();
        var outboxReq = tx.objectStore(OUTBOX_STORE).getAll();
        var metaReq = tx.objectStore(LEGACY_STORE).get(META_KEY);
        tx.oncomplete = function () {
          resolve([
            itemsReq.result || [],
            outboxReq.result || [],
            metaReq.result == null ? null : metaReq.result
          ]);
        };
        tx.onerror = function () {
          reject(tx.error || new Error("IndexedDB read transaction failed."));
        };
        tx.onabort = function () {
          reject(tx.error || new Error("IndexedDB read transaction aborted."));
        };
      } catch (err) {
        reject(err);
      }
    });
  }

  async function loadPartsCore() {
    const db = await openDb();
    await migrateLegacy(db);
    const vals = await readAllPartsTx(db);
    return {
      items: (vals[0] || []).filter(function (x) { return typeof x === "string" && x.length > 0; }),
      outbox: (vals[1] || []).filter(function (x) { return typeof x === "string" && x.length > 0; }),
      meta: typeof vals[2] === "string" && vals[2].length > 0 ? vals[2] : null
    };
  }

  // Warm IndexedDB while Blazor WebAssembly downloads and boots so the first
  // loadParts() call resolves immediately from the in-flight read.
  if (typeof indexedDB !== "undefined") {
    preloadPartsPromise = loadPartsCore().catch(function () {
      preloadPartsPromise = null;
      return null;
    });
  }

  return {
    isOnline: function () {
      return navigator.onLine !== false;
    },
    load: async function () {
      try {
        const db = await openDb();
        await migrateLegacy(db);
        const vals = await Promise.all([
          idbGetAll(ITEM_STORE),
          idbGetAll(OUTBOX_STORE),
          idbGet(LEGACY_STORE, META_KEY)
        ]);
        return assembleState(vals[0], vals[1], vals[2]);
      } catch (error_) {
        // A failed read falls back to the legacy localStorage mirror.
      }
      return lsGet(LS_KEY);
    },
    // Rows stay in their own JSON strings so the caller can deserialize them one
    // at a time. Joining the whole mirror into one document doubled the peak
    // memory and blocked the first paint on a large board.
    loadParts: async function () {
      if (preloadPartsPromise) {
        const pending = preloadPartsPromise;
        preloadPartsPromise = null;
        const result = await pending;
        if (result !== null) {
          return result;
        }
      }
      return loadPartsCore();
    },
    save: async function (payloadRaw) {
      preloadPartsPromise = null;
      const payload = JSON.parse(payloadRaw || "{}");
      const db = await openDb();
      await migrateLegacy(db);
      return applyPayload(db, payload);
    },
    saveParts: async function (
      clearAll,
      replaceItems,
      deletedItemIds,
      itemIds,
      itemJsons,
      replaceOutbox,
      deletedOutboxIds,
      outboxIds,
      outboxJsons,
      metaJson
    ) {
      preloadPartsPromise = null;
      const db = await openDb();
      await migrateLegacy(db);
      return applySerializedParts(db, {
        clearAll: clearAll,
        replaceItems: replaceItems,
        deletedItemIds: deletedItemIds,
        itemIds: itemIds,
        itemJsons: itemJsons,
        replaceOutbox: replaceOutbox,
        deletedOutboxIds: deletedOutboxIds,
        outboxIds: outboxIds,
        outboxJsons: outboxJsons,
        metaJson: metaJson
      });
    },
    clear: async function () {
      preloadPartsPromise = null;
      try {
        const db = await openDb();
        await new Promise(function (resolve, reject) {
          var tx;
          try {
            tx = db.transaction([ITEM_STORE, OUTBOX_STORE, LEGACY_STORE], "readwrite");
          } catch (err) {
            reject(err);
            return;
          }

          var txItems = tx.objectStore(ITEM_STORE);
          var txOutbox = tx.objectStore(OUTBOX_STORE);
          var kv = tx.objectStore(LEGACY_STORE);
          txItems.clear();
          txOutbox.clear();
          kv.delete(META_KEY);
          clearLegacyStore(kv);
          kv.put("1", READY_KEY);
          txDone(tx).then(resolve, reject);
        });
        legacyChecked = true;
        lsClear();
      } catch (err) {
        lsClear();
        throw err;
      }
    },
    onHidden: function (dotNetRef) {
      if (hiddenHandler) {
        return;
      }

      hiddenHandler = function () {
        if (document.visibilityState === "hidden") {
          try {
            Promise.resolve(dotNetRef.invokeMethodAsync("OnHidden")).catch(function () {});
          } catch {
            // Flush is best effort. The next save retries it.
          }
        }
      };
      document.addEventListener("visibilitychange", hiddenHandler);
      globalThis.addEventListener("pagehide", hiddenHandler);
    },
    clearHidden: function () {
      if (hiddenHandler) {
        document.removeEventListener("visibilitychange", hiddenHandler);
        try {
          globalThis.removeEventListener("pagehide", hiddenHandler);
        } catch {
          // Listener removal is best effort during teardown.
        }
        hiddenHandler = null;
      }
    }
  };
})();
