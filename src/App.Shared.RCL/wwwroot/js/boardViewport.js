// Single-render viewport source for the board. MainBoard renders either the mobile
// tabbed column or the desktop three-column grid, never both, so hidden columns
// never mount, never init SortableJS, and never double-handle events.
globalThis.HabitinatorBoardViewport = (function () {
  var query = "(max-width: 959.98px)";
  var phoneQuery = "(max-width: 767.98px)";
  var media = null;
  var phoneMedia = null;
  var dotNetHelper = null;
  // Second subscriber slot. MainBoard owns `watch`; overlays such as the AI
  // assistant use `watchPhoneSheet`. Both get phone-breakpoint updates.
  var sheetHelper = null;
  var listening = false;

  function matches(mediaQuery, fallbackMaxWidth) {
    if (typeof globalThis.matchMedia === "function") {
      return globalThis.matchMedia(mediaQuery).matches;
    }
    return (globalThis.innerWidth || 1024) < fallbackMaxWidth;
  }

  function current() {
    return matches(query, 960);
  }

  function isPhone() {
    return matches(phoneQuery, 768);
  }

  function notifyViewport(helper, method, value) {
    if (helper) {
      try {
        helper.invokeMethodAsync(method, value).catch(function () {});
      } catch (e) { /* helper went away; unwatch clears it */ }
    }
  }

  function onChange() {
    notifyViewport(dotNetHelper, "OnViewportChanged", current());
  }

  function onPhoneChange() {
    notifyViewport(dotNetHelper, "OnPhoneViewportChanged", isPhone());
    notifyViewport(sheetHelper, "OnPhoneViewportChanged", isPhone());
  }

  function listen(mediaQuery, handler) {
    if (typeof globalThis.matchMedia === "function") {
      var media = globalThis.matchMedia(mediaQuery);
      if (media && typeof media.addEventListener === "function") {
        media.addEventListener("change", handler);
        return media;
      }
    }
    globalThis.addEventListener("resize", handler);
    return null;
  }

  function unlisten(mediaQuery, handler) {
    if (mediaQuery && typeof mediaQuery.removeEventListener === "function") {
      mediaQuery.removeEventListener("change", handler);
    }
    globalThis.removeEventListener("resize", handler);
  }

  function ensureListening() {
    if (listening) {
      return;
    }
    listening = true;
    media = listen(query, onChange);
    phoneMedia = listen(phoneQuery, onPhoneChange);
  }

  function stopListening() {
    unlisten(media, onChange);
    unlisten(phoneMedia, onPhoneChange);
    media = null;
    phoneMedia = null;
    listening = false;
  }

  return {
    isMobile: function () {
      return current();
    },
    isPhone: function () {
      return isPhone();
    },
    watch: function (dotNetRef) {
      dotNetHelper = dotNetRef;
      ensureListening();
    },
    watchPhoneSheet: function (dotNetRef) {
      sheetHelper = dotNetRef;
      ensureListening();
    },
    unwatch: function () {
      dotNetHelper = null;
      if (!sheetHelper) {
        stopListening();
      }
    },
    unwatchPhoneSheet: function () {
      sheetHelper = null;
      if (!dotNetHelper) {
        stopListening();
      }
    }
  };
})();
