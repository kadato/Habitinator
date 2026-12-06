// Append-only activity event log. Each row is a JSON string copied from the client model,
// so the C# model defines the shape. The user key is indexed for per-account reads.
globalThis.habActivityStore = (function () {
  var DB_NAME = "habitinator-activity";
  var DB_VERSION = 1;
  var EVENT_STORE = "events";
  var USER_INDEX = "userKey";
  var dbPromise = null;

  function openDb() {
    if (dbPromise) {
      return dbPromise;
    }

    dbPromise = new Promise(function (resolve, reject) {
      try {
        var req = indexedDB.open(DB_NAME, DB_VERSION);
        req.onupgradeneeded = function () {
          var db = req.result;
          if (!db.objectStoreNames.contains(EVENT_STORE)) {
            var store = db.createObjectStore(EVENT_STORE, { keyPath: "id", autoIncrement: true });
            store.createIndex(USER_INDEX, USER_INDEX, { unique: false });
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
        reject(tx.error || new Error("Activity transaction failed."));
      };
      tx.onabort = function () {
        reject(tx.error || new Error("Activity transaction aborted."));
      };
    });
  }

  function sortTicks(json) {
    try {
      var parsed = JSON.parse(json);
      var parsedDate = Date.parse(parsed && parsed.occurredAtUtc);
      return Number.isNaN(parsedDate) ? 0 : parsedDate;
    } catch (err) {
      return 0;
    }
  }

  function append(userKey, json) {
    if (!userKey || typeof json !== "string" || json.length === 0) {
      return Promise.resolve();
    }

    return openDb().then(function (db) {
      return new Promise(function (resolve, reject) {
        var tx;
        try {
          tx = db.transaction(EVENT_STORE, "readwrite");
        } catch (err) {
          reject(err);
          return;
        }

        try {
          tx.objectStore(EVENT_STORE).add({
            userKey: userKey,
            sort: sortTicks(json),
            json: json
          });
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
    });
  }

  function appendMany(userKey, jsonArray) {
    if (!userKey || typeof jsonArray !== "string" || jsonArray.length === 0) {
      return Promise.resolve();
    }

    var rows;
    try {
      rows = JSON.parse(jsonArray);
    } catch (err) {
      return Promise.reject(err);
    }

    if (!Array.isArray(rows) || rows.length === 0) {
      return Promise.resolve();
    }

    return openDb().then(function (db) {
      return new Promise(function (resolve, reject) {
        var tx;
        try {
          tx = db.transaction(EVENT_STORE, "readwrite");
        } catch (err) {
          reject(err);
          return;
        }

        try {
          var store = tx.objectStore(EVENT_STORE);
          rows.forEach(function (json) {
            if (typeof json === "string" && json.length > 0) {
              store.add({
                userKey: userKey,
                sort: sortTicks(json),
                json: json
              });
            }
          });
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
    });
  }

  function readAll(userKey) {
    if (!userKey) {
      return Promise.resolve([]);
    }

    return openDb().then(function (db) {
      return new Promise(function (resolve, reject) {
        var tx;
        try {
          tx = db.transaction(EVENT_STORE, "readonly");
        } catch (err) {
          reject(err);
          return;
        }

        var q = tx.objectStore(EVENT_STORE).index(USER_INDEX).getAll(userKey);
        q.onsuccess = function () {
          var rows = q.result || [];
          rows.sort(function (a, b) {
            if (a.sort !== b.sort) {
              return a.sort - b.sort;
            }

            return a.id - b.id;
          });
          resolve(rows
            .map(function (row) { return row.json; })
            .filter(function (json) { return typeof json === "string" && json.length > 0; }));
        };
        q.onerror = function () {
          reject(q.error);
        };
      });
    });
  }

  function clear(userKey) {
    if (!userKey) {
      return Promise.resolve();
    }

    return openDb().then(function (db) {
      return new Promise(function (resolve, reject) {
        var tx;
        try {
          tx = db.transaction(EVENT_STORE, "readwrite");
        } catch (err) {
          reject(err);
          return;
        }

        var cursorRequest = tx.objectStore(EVENT_STORE)
          .index(USER_INDEX)
          .openCursor(IDBKeyRange.only(userKey));
        cursorRequest.onsuccess = function () {
          var cursor = cursorRequest.result;
          if (cursor) {
            cursor.delete();
            cursor.continue();
          }
        };
        cursorRequest.onerror = function () {
          try {
            tx.abort();
          } catch {
            // Abort is best effort. The rejection below reports the failure.
          }

          reject(cursorRequest.error);
        };
        txDone(tx).then(resolve, reject);
      });
    });
  }

  return {
    append: append,
    appendMany: appendMany,
    readAll: readAll,
    clear: clear
  };
})();
