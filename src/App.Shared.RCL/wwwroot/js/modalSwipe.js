globalThis.HabitinatorModalSwipe = {
    init: function (element, dotNetRef, options) {
        if (!element || element.dataset.habitinatorModalSwipe === "1") return;
        element.dataset.habitinatorModalSwipe = "1";

        var opts = options || {};
        var allowHorizontal = opts.horizontal !== false;
        var allowDismissDown = opts.dismissDown === true;
        var horizontalMethod = opts.horizontalMethod || "OnModalSwipeAsync";
        var downMethod = opts.downMethod || "OnModalSwipeDownAsync";

        var startX = 0;
        var startY = 0;
        var startTime = 0;
        var tracking = false;
        var ignoreSelector = "input, textarea, select, button, a, [role=\"button\"], " +
            "[contenteditable=\"true\"], .mud-popover, .mud-menu-item, .mud-input, .mud-input-slot";
        var scrollerSelector = ".hab-modal__body, .edit-daily-body, .ai-drawer-body, .mud-dialog-content";

        var onStart = function (e) {
            if (e.changedTouches?.length !== 1) {
                tracking = false;
                return;
            }
            // Edge swipes belong to the OS back gesture. Never steal them.
            try {
                var x = e.changedTouches[0].clientX;
                if (globalThis.HabitinatorMobileBack?.isEdgeSwipe(x)) {
                    tracking = false;
                    return;
                }
            } catch (error_) { /* fall through without the guard */ }
            var t = e.target;
            if (t?.closest?.(ignoreSelector)) {
                tracking = false;
                return;
            }
            // A swipe inside a scrolled body must scroll it, not dismiss the sheet.
            var scroller = t?.closest?.(scrollerSelector);
            if (scroller && scroller.scrollTop > 4) {
                tracking = false;
                return;
            }
            var touch = e.changedTouches[0];
            startX = touch.clientX;
            startY = touch.clientY;
            startTime = Date.now();
            tracking = true;
        };

        var onEnd = function (e) {
            if (!tracking || !e.changedTouches || e.changedTouches.length === 0) return;
            tracking = false;
            if (!dotNetRef) return;
            var touch = e.changedTouches[0];
            var dx = touch.clientX - startX;
            var dy = touch.clientY - startY;
            var dt = Date.now() - startTime;
            var slowDrag = dy > 70 && dy > Math.abs(dx) * 1.2;
            var fastFlick = dt < 350 && dy > 30 && dy > Math.abs(dx) * 2;
            if (allowDismissDown && (slowDrag || fastFlick)) {
                try {
                    Promise.resolve(dotNetRef.invokeMethodAsync(downMethod)).catch(function () {});
                } catch (err) { /* ignore disposed refs */ }
                return;
            }
            if (allowHorizontal && Math.abs(dx) > 60 && Math.abs(dx) > Math.abs(dy) * 1.4) {
                try {
                    Promise.resolve(dotNetRef.invokeMethodAsync(horizontalMethod, dx < 0 ? 1 : -1)).catch(function () {});
                } catch (err) { /* ignore disposed refs */ }
            }
        };

        element.addEventListener("touchstart", onStart, { passive: true });
        element.addEventListener("touchend", onEnd, { passive: true });
        element._habitinatorModalSwipeCleanup = function () {
            element.removeEventListener("touchstart", onStart);
            element.removeEventListener("touchend", onEnd);
            delete element.dataset.habitinatorModalSwipe;
        };
    },
    // Attaches the gesture to the sheet that contains the header, so a swipe on the
    // header or on the top of the body dismisses it.
    initSheet: function (childElement, dotNetRef, options) {
        if (!childElement) return;
        var sheet = childElement.closest?.(".hab-modal") || childElement.closest?.(".mud-dialog") || childElement;
        childElement._habitinatorSwipeSheet = sheet;
        globalThis.HabitinatorModalSwipe.init(sheet, dotNetRef, options);
    },
    destroy: function (element) {
        if (element?._habitinatorModalSwipeCleanup) {
            element._habitinatorModalSwipeCleanup();
            delete element._habitinatorModalSwipeCleanup;
        }
    },
    destroySheet: function (childElement) {
        if (!childElement) return;
        var sheet = childElement._habitinatorSwipeSheet || childElement;
        globalThis.HabitinatorModalSwipe.destroy(sheet);
        delete childElement._habitinatorSwipeSheet;
    }
};
