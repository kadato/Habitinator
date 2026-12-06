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

  function idbGet(storeName, key) {
    return openDb().then(function (db) {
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
    });
  }

  function idbGetAll(storeName) {
    return openDb().then(function (db) {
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
    });
  }

  function idbSet(storeName, key, val) {
    return openDb().then(function (db) {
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
    });
  }

  function idbDel(storeName, key) {
    return openDb().then(function (db) {
      return new Promise(function (resolve) {
        try {
          var tx = db.transaction(storeName, "readwrite");
          var q = tx.objectStore(storeName).delete(key);
          q.onsuccess = function () {
            resolve();
          };
          q.onerror = function () {
            // Delete is best effort. Resolve either way so clear never hangs.
            resolve();
          };
        } catch (err) {
          // Delete is best effort. Resolve either way so clear never hangs.
          resolve();
        }
      });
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

  function readLegacyChunks() {
    return idbGet(LEGACY_STORE, LEGACY_CHUNK_COUNT_KEY).catch(function () {
      return null;
    }).then(function (countRaw) {
      var count = toTs(countRaw);
      if (!count || count <= 0 || count > LEGACY_CHUNK_LIMIT) {
        return null;
      }

      var reads = [];
      for (var i = 0; i < count; i++) {
        reads.push(idbGet(LEGACY_STORE, LEGACY_CHUNK_PREFIX + i).catch(function () {
          return null;
        }));
      }

      return Promise.all(reads).then(function (chunks) {
        for (var j = 0; j < chunks.length; j++) {
          if (typeof chunks[j] !== "string") {
            return null;
          }
        }

        return chunks.join("");
      });
    }).catch(function () {
      return null;
    });
  }

  function readLegacyRaw() {
    return readLegacyChunks().then(function (chunked) {
      if (chunked != null && chunked.length > 0) {
        return chunked;
      }

      return Promise.all([
        idbGet(LEGACY_STORE, LEGACY_STATE_KEY).catch(function () {
          return null;
        }),
        idbGet(LEGACY_STORE, LEGACY_TS_KEY).catch(function () {
          return null;
        })
      ]).then(function (vals) {
        var raw = vals[0];
        var lsRaw = lsGet(LS_KEY);
        if (lsRaw != null && (raw == null || lsGetTs() > toTs(vals[1]))) {
          return lsRaw;
        }

        return raw != null ? raw : lsRaw;
      });
    }).catch(function () {
      return lsGet(LS_KEY);
    });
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
          if (item && item.id) {
            items.put(JSON.stringify(item), item.id);
          }
        });
        (Array.isArray(state.outbox) ? state.outbox : []).forEach(function (entry) {
          if (entry && entry.operationId) {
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

  function migrateLegacy(db) {
    if (legacyChecked) {
      return Promise.resolve();
    }

    return idbGet(LEGACY_STORE, READY_KEY).catch(function () {
      return null;
    }).then(function (ready) {
      if (ready) {
        legacyChecked = true;
        return null;
      }

      return readLegacyRaw().then(function (raw) {
        if (!raw) {
          legacyChecked = true;
          return idbSet(LEGACY_STORE, READY_KEY, "1").catch(function () {
            // The marker is an optimization. A missing one only repeats the scan.
          });
        }

        var state = null;
        try {
          state = JSON.parse(raw);
        } catch (err) {
          state = null;
        }

        if (!state) {
          return clearLegacyState(db).then(function () {
            legacyChecked = true;
            return idbSet(LEGACY_STORE, READY_KEY, "1").catch(function () {});
          });
        }

        return writeMigratedState(db, state).then(function () {
          legacyChecked = true;
          lsClear();
        });
      });
    });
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

  function applyPayload(db, payload) {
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
        if (payload.clearAll) {
          items.clear();
          outbox.clear();
          kv.delete(META_KEY);
          clearLegacyStore(kv);
          lsClear();
        }

        if (payload.replaceItems) {
          items.clear();
        }

        (Array.isArray(payload.deletedItemIds) ? payload.deletedItemIds : []).forEach(function (id) {
          if (id) {
            items.delete(id);
          }
        });
        (Array.isArray(payload.items) ? payload.items : []).forEach(function (item) {
          if (item && item.id) {
            items.put(JSON.stringify(item), item.id);
          }
        });

        if (payload.replaceOutbox) {
          outbox.clear();
        }

        (Array.isArray(payload.deletedOutboxIds) ? payload.deletedOutboxIds : []).forEach(function (id) {
          if (id) {
            outbox.delete(id);
          }
        });
        (Array.isArray(payload.outbox) ? payload.outbox : []).forEach(function (entry) {
          if (entry && entry.operationId) {
            outbox.put(JSON.stringify(entry), entry.operationId);
          }
        });

        if (payload.meta) {
          kv.put(JSON.stringify(payload.meta), META_KEY);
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

  return {
    isOnline: function () {
      return navigator.onLine !== false;
    },
    load: function () {
      return openDb().then(function (db) {
        return migrateLegacy(db).then(function () {
          return Promise.all([
            idbGetAll(ITEM_STORE),
            idbGetAll(OUTBOX_STORE),
            idbGet(LEGACY_STORE, META_KEY)
          ]);
        }).then(function (vals) {
          return assembleState(vals[0], vals[1], vals[2]);
        });
      }).catch(function () {
        return lsGet(LS_KEY);
      });
    },
    // Rows stay in their own JSON strings so the caller can deserialize them one
    // at a time. Joining the whole mirror into one document doubled the peak
    // memory and blocked the first paint on a large board.
    loadParts: function () {
      return openDb().then(function (db) {
        return migrateLegacy(db).then(function () {
          return Promise.all([
            idbGetAll(ITEM_STORE),
            idbGetAll(OUTBOX_STORE),
            idbGet(LEGACY_STORE, META_KEY)
          ]);
        }).then(function (vals) {
          return {
            items: (vals[0] || []).filter(function (x) { return typeof x === "string" && x.length > 0; }),
            outbox: (vals[1] || []).filter(function (x) { return typeof x === "string" && x.length > 0; }),
            meta: typeof vals[2] === "string" && vals[2].length > 0 ? vals[2] : null
          };
        });
      });
    },
    save: function (payloadRaw) {
      var payload;
      try {
        payload = JSON.parse(payloadRaw || "{}");
      } catch (err) {
        return Promise.reject(err);
      }

      return openDb().then(function (db) {
        return migrateLegacy(db).then(function () {
          return applyPayload(db, payload);
        });
      });
    },
    clear: function () {
      return openDb().then(function (db) {
        return new Promise(function (resolve, reject) {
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
        }).then(function () {
          legacyChecked = true;
          lsClear();
        });
      }).catch(function (err) {
        lsClear();
        throw err;
      });
    },
    onHidden: function (dotNetRef) {
      if (hiddenHandler) {
        return;
      }

      hiddenHandler = function () {
        if (document.visibilityState === "hidden") {
          try {
            dotNetRef.invokeMethodAsync("OnHidden");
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
