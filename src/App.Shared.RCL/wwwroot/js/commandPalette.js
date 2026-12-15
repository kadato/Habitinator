// Command palette focus management and smooth scrolling
globalThis.HabitinatorCommandPalette = (function () {
  let previousActiveElement = null;
  let globalRef = null;

  function getDialog() {
    return document.querySelector('.cmd-palette-dialog');
  }

  function getFocusable(dialog) {
    const selector = 'a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])';
    return Array.from(dialog.querySelectorAll(selector))
      .filter(function (el) { return el.getClientRects().length > 0; });
  }

  function onKeydown(e) {
    if (e.key !== 'Tab') {
      return;
    }

    const dialog = getDialog();
    if (!dialog) {
      return;
    }

    const focusable = getFocusable(dialog);
    if (focusable.length === 0) {
      e.preventDefault();
      return;
    }

    const first = focusable[0];
    const last = focusable.at(-1);
    const active = document.activeElement;
    const inside = dialog.contains(active);

    if (e.shiftKey) {
      if (!inside || active === first) {
        e.preventDefault();
        last.focus();
      }
    } else if (!inside || active === last) {
      e.preventDefault();
      first.focus();
    }
  }

  function onGlobalKeydown(e) {
    const isMod = e.ctrlKey || e.metaKey;
    if (!isMod) return;
    if ((e.key === 'k' || e.key === 'K') && !e.shiftKey && !e.altKey) {
      if (globalThis.HabitinatorKeyboardShortcuts?.isEnabled?.() === false) return;
      if (document.querySelector('.mud-dialog:not(.cmd-palette-dialog), .hab-modal')) return;
      // Allow toggle from anywhere except when user is selecting text with Ctrl+K in an editor that handles it.
      e.preventDefault();
      try {
        if (globalRef) Promise.resolve(globalRef.invokeMethodAsync('ToggleFromJs')).catch(() => {});
      } catch (err) { /* ignore */ }
    }
  }

  return {
    initGlobal: function (dotNetRef) {
      globalRef = dotNetRef;
      if (!globalThis.__habitinatorPaletteGlobalBound) {
        globalThis.__habitinatorPaletteGlobalBound = true;
        document.addEventListener('keydown', onGlobalKeydown, true);
      }
    },
    loadRecent: function () {
      try {
        const raw = localStorage.getItem('habitinator-palette-recent');
        if (!raw) return [];
        const parsed = JSON.parse(raw);
        return Array.isArray(parsed) ? parsed.slice(0, 5) : [];
      } catch (e) {
        // Malformed storage is treated as no recent items.
      }
      return [];
    },
    saveRecent: function (ids) {
      try {
        localStorage.setItem('habitinator-palette-recent', JSON.stringify(ids || []));
      } catch (e) { /* ignore */ }
    },
    onOpen: function () {
      previousActiveElement = document.activeElement;
      document.addEventListener('keydown', onKeydown, true);
      try {
        const root = document.documentElement;
        if (!root.dataset.habitinatorPaletteScrollLock) {
          root.dataset.habitinatorPaletteScrollLock = root.style.overflow || '';
        }
        root.style.overflow = 'hidden';
      } catch (e) { /* Scroll lock is best effort. */ }
      requestAnimationFrame(function () {
        const input = document.querySelector('.cmd-palette-input');
        if (input) {
          input.focus();
          input.select();
        }
      });
    },

    onClose: function () {
      document.removeEventListener('keydown', onKeydown, true);
      try {
        const root = document.documentElement;
        if ('habitinatorPaletteScrollLock' in root.dataset) {
          root.style.overflow = root.dataset.habitinatorPaletteScrollLock;
          delete root.dataset.habitinatorPaletteScrollLock;
        }
      } catch (e) { /* Scroll lock is best effort. */ }
      if (previousActiveElement && typeof previousActiveElement.focus === 'function' && document.body.contains(previousActiveElement)) {
        try {
          previousActiveElement.focus();
        } catch (e) {
          // ignore focus failures on removed elements
        }
      }
      previousActiveElement = null;
    },

    scrollSelectedIntoView: function (itemId) {
      requestAnimationFrame(function () {
        const selector = itemId ? `#cmd-item-${CSS.escape(itemId)}` : '.cmd-palette-item--selected';
        const selected = document.querySelector(selector);
        const container = document.getElementById('cmd-palette-results');
        if (!selected || !container) return;

        const allItems = container.querySelectorAll('.cmd-palette-item');
        if (allItems.length > 0 && selected === allItems[0]) {
          container.scrollTop = 0;
          return;
        }

        selected.scrollIntoView({ block: 'nearest' });
      });
    }
  };
})();
