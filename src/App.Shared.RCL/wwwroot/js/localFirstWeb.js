// Browser-only helpers for the local-first board. Every entry point is a no-op when
// the API it needs is missing, so the same asset is safe inside the MAUI WebView.
globalThis.habitinatorBackgroundSync = (function () {
  var TAG = "habitinator-sync";
  var PERIODIC_TAG = "habitinator-sync-periodic";

  function supported() {
    if (!("serviceWorker" in navigator)) {
      return false;
    }

    if ("SyncManager" in globalThis) {
      return true;
    }

    return "ServiceWorkerRegistration" in globalThis
      && "sync" in globalThis.ServiceWorkerRegistration.prototype;
  }

  function register() {
    if (!supported()) {
      return Promise.resolve(false);
    }

    return navigator.serviceWorker.ready
      .then(function (registration) {
        if (!registration.sync || typeof registration.sync.register !== "function") {
          return false;
        }

        return registration.sync.register(TAG).then(
          function () {
            return true;
          },
          function () {
            return false;
          });
      })
      .catch(function () {
        return false;
      });
  }

  function registerPeriodic() {
    if (!supported()) {
      return Promise.resolve(false);
    }

    return navigator.serviceWorker.ready
      .then(function (registration) {
        if (!registration.periodicSync || typeof registration.periodicSync.register !== "function") {
          return false;
        }

        // The browser clamps this to its own minimum. Twelve hours is the shortest
        // interval Chrome accepts without a notification permission grant.
        return registration.periodicSync
          .register(PERIODIC_TAG, { minInterval: 12 * 60 * 60 * 1000 })
          .then(
            function () {
              return true;
            },
            function () {
              return false;
            });
      })
      .catch(function () {
        return false;
      });
  }

  if ("addEventListener" in globalThis) {
    globalThis.addEventListener("online", function () {
      register();
    });
  }

  return {
    register: register,
    registerPeriodic: registerPeriodic,
    supported: supported
  };
})();

// Tells the other open tabs that this tab changed the mirror. BroadcastChannel is
// the fast path. The storage event is the fallback for older WebViews.
globalThis.habitinatorCrossTab = (function () {
  var CHANNEL_NAME = "habitinator-board";
  var STORAGE_KEY = "habitinator.board.changed";
  var tabId = (function () {
    try {
      if (globalThis.crypto && typeof globalThis.crypto.randomUUID === "function") {
        return globalThis.crypto.randomUUID();
      }
    } catch (err) {
      // Fall through to the time-based id.
    }

    return "tab-" + Date.now() + "-" + Math.random().toString(36).slice(2);
  })();
  var channel = null;
  var helper = null;
  var started = false;

  function notify() {
    if (!helper) {
      return;
    }

    try {
      helper.invokeMethodAsync("OnExternalBoardChanged").catch(function () {});
    } catch (err) {
      // A disposed reference only means the page is going away.
    }
  }

  function onStorage(event) {
    if (event.key !== STORAGE_KEY || !event.newValue) {
      return;
    }

    try {
      var data = JSON.parse(event.newValue);
      if (data && data.source === tabId) {
        return;
      }
    } catch (err) {
      // A malformed value still means some tab wrote. Treat it as a change.
    }

    notify();
  }

  function start(dotNetRef) {
    helper = dotNetRef;
    if (started) {
      return;
    }

    started = true;
    if ("BroadcastChannel" in globalThis) {
      channel = new BroadcastChannel(CHANNEL_NAME);
      channel.onmessage = function (event) {
        if (!event.data || event.data.type !== "board-changed" || event.data.source === tabId) {
          return;
        }

        notify();
      };
      return;
    }

    globalThis.addEventListener("storage", onStorage);
  }

  function broadcast() {
    if (channel) {
      try {
        channel.postMessage({ type: "board-changed", source: tabId });
      } catch (err) {
        // A closed channel is recreated on the next start.
      }

      return;
    }

    try {
      globalThis.localStorage.setItem(STORAGE_KEY, JSON.stringify({ source: tabId, at: Date.now() }));
    } catch (err) {
      // Storage can be disabled. The other tabs still pull on their own timer.
    }
  }

  function stop() {
    helper = null;
    started = false;
    if (channel) {
      try {
        channel.close();
      } catch (err) {
        // Close is best effort.
      }

      channel = null;
    }

    if ("removeEventListener" in globalThis) {
      globalThis.removeEventListener("storage", onStorage);
    }
  }

  return {
    start: start,
    stop: stop,
    broadcast: broadcast
  };
})();

// Wakes the Blazor runtime when the service worker runs a background sync. The
// service worker cannot drain the .NET outbox itself, so it messages any client
// still alive. A closed app syncs on its next launch.
globalThis.habitinatorServiceWorkerSync = (function () {
  var helper = null;
  var handler = null;

  function start(dotNetRef) {
    if (!("serviceWorker" in navigator) || handler) {
      return;
    }

    helper = dotNetRef;
    handler = function (event) {
      if (!event.data || event.data.type !== "habitinator-sync") {
        return;
      }

      try {
        helper.invokeMethodAsync("OnBackgroundSync").catch(function () {});
      } catch (err) {
        // A disposed reference only means the page is going away.
      }
    };
    navigator.serviceWorker.addEventListener("message", handler);
  }

  function stop() {
    helper = null;
    if (handler && "serviceWorker" in navigator) {
      navigator.serviceWorker.removeEventListener("message", handler);
    }

    handler = null;
  }

  return {
    start: start,
    stop: stop
  };
})();

// Cross-tab sync lease built on the Web Locks API. The callback holds the lock
// until release(), so a second tab sees it as taken instead of racing the drain.
globalThis.habitinatorSyncLock = (function () {
  var NAME = "habitinator-board-sync";
  var releaseCurrent = null;

  function supported() {
    return !!(navigator.locks && typeof navigator.locks.request === "function");
  }

  function acquire() {
    if (!supported()) {
      return Promise.resolve(true);
    }

    return new Promise(function (resolve) {
      navigator.locks
        .request(NAME, { ifAvailable: true }, function (lock) {
          if (!lock) {
            resolve(false);
            return undefined;
          }

          resolve(true);
          return new Promise(function (done) {
            releaseCurrent = done;
          });
        })
        .catch(function () {
          // A lock API failure must not stop sync. Run without the lease.
          resolve(true);
        });
    });
  }

  function release() {
    var done = releaseCurrent;
    releaseCurrent = null;
    if (done) {
      try {
        done();
      } catch (err) {
        // Release is best effort. The tab closing releases it anyway.
      }
    }
  }

  return {
    acquire: acquire,
    release: release,
    supported: supported
  };
})();

// Storage status for the local mirror. Persistence keeps the browser from
// evicting IndexedDB under pressure, which is the difference between an
// offline board and an empty one.
globalThis.habitinatorStorage = (function () {
  function supported() {
    return !!(navigator.storage && typeof navigator.storage.persist === "function");
  }

  function requestPersist() {
    if (!supported()) {
      return Promise.resolve(false);
    }

    return navigator.storage.persist().catch(function () {
      return false;
    });
  }

  function persisted() {
    if (!navigator.storage || typeof navigator.storage.persisted !== "function") {
      return Promise.resolve(false);
    }

    return navigator.storage.persisted().catch(function () {
      return false;
    });
  }

  function estimate() {
    if (!navigator.storage || typeof navigator.storage.estimate !== "function") {
      return Promise.resolve(null);
    }

    return navigator.storage
      .estimate()
      .then(function (value) {
        return {
          usage: value && typeof value.usage === "number" ? value.usage : 0,
          quota: value && typeof value.quota === "number" ? value.quota : 0
        };
      })
      .catch(function () {
        return null;
      });
  }

  function status() {
    return Promise.all([persisted(), estimate()]).then(function (results) {
      var usage = results[1] ? results[1].usage : 0;
      var quota = results[1] ? results[1].quota : 0;
      return {
        supported: supported(),
        persisted: results[0],
        usage: usage,
        quota: quota
      };
    });
  }

  return {
    supported: supported,
    requestPersist: requestPersist,
    persisted: persisted,
    estimate: estimate,
    status: status
  };
})();
