// Chat behavior: tap a bubble on touch to reveal its copy/edit buttons,
// follow streamed tokens only while the reader stays near the bottom.
globalThis.HabitinatorAiChat = {
    initScrollArea: function () {
        var scrollArea = document.getElementById("ai-messages-scroll-area");
        if (scrollArea) {
            globalThis.HabitinatorAiChat.init(scrollArea);
        }
        globalThis.HabitinatorAiChat.initGlobalDismiss();
    },
    init: function (scrollArea) {
        if (!scrollArea || scrollArea.dataset.habitinatorAiChat === "1") return;
        scrollArea.dataset.habitinatorAiChat = "1";

        var interactive = "button, a, input, textarea, select, [role=\"button\"], " +
            "[contenteditable=\"true\"], .mud-popover, .mud-menu-item";

        // Tap (not scroll, not swipe) toggles one bubble's actions.
        var downX = 0;
        var downY = 0;
        scrollArea.addEventListener("pointerdown", function (e) {
            try {
                if (e.pointerType !== "touch" && e.pointerType !== "pen") return;
                downX = e.clientX;
                downY = e.clientY;
            } catch (error_) { /* never break taps */ }
        }, { passive: true });

        scrollArea.addEventListener("pointerup", function (e) {
            try {
                if (e.pointerType !== "touch" && e.pointerType !== "pen") return;
                var dx = e.clientX - downX;
                var dy = e.clientY - downY;
                if (dx * dx + dy * dy > 144) return; // moved: it was a scroll
                var t = e.target;
                if (!t?.closest) return;
                if (t.closest(interactive)) return;
                var message = t.closest(".ai-message");
                if (!message || !scrollArea.contains(message)) return;
                var wasOpen = message.classList.contains("show-actions");
                var open = scrollArea.querySelectorAll(".ai-message.show-actions");
                for (const item of open) item.classList.remove("show-actions");
                if (!wasOpen) message.classList.add("show-actions");
            } catch (error_) { /* never break taps */ }
        }, { passive: true });

        // Reaching the bottom by hand dismisses the jump button.
        var scrollRaf = 0;
        scrollArea.addEventListener("scroll", function () {
            if (scrollRaf) return;
            scrollRaf = requestAnimationFrame(function () {
                scrollRaf = 0;
                try {
                    if (globalThis.HabitinatorAiChat.isNearBottom(scrollArea)) {
                        globalThis.HabitinatorAiChat.hideJump(scrollArea);
                    }
                } catch (error_) { /* a failed scroll hint does not affect the chat */ }
            });
        }, { passive: true });
    },
    area: function () {
        return document.getElementById("ai-messages-scroll-area");
    },
    isNearBottom: function (area) {
        if (!area) return true;
        return area.scrollHeight - area.scrollTop - area.clientHeight < 120;
    },
    scrollToBottom: function () {
        try {
            var area = globalThis.HabitinatorAiChat.area();
            if (!area) return;
            globalThis.HabitinatorAiChat.hideJump(area);
            area.scrollTop = area.scrollHeight;
        } catch (error_) { /* scroll is best effort */ }
    },
    scrollIfNear: function () {
        try {
            var area = globalThis.HabitinatorAiChat.area();
            if (!area) return;
            if (globalThis.HabitinatorAiChat.isNearBottom(area)) {
                area.scrollTop = area.scrollHeight;
                globalThis.HabitinatorAiChat.hideJump(area);
            } else {
                globalThis.HabitinatorAiChat.showJump(area);
            }
        } catch (error_) { /* scroll is best effort */ }
    },
    jumpLabel: "↓ Latest",
    jumpAriaLabel: "Jump to latest message",
    setJumpLabels: function (label, ariaLabel) {
        if (typeof label === "string" && label.length > 0) this.jumpLabel = label;
        if (typeof ariaLabel === "string" && ariaLabel.length > 0) this.jumpAriaLabel = ariaLabel;
        var area = this.area();
        var btn = area ? area.querySelector(":scope > .ai-jump-latest") : null;
        if (btn) {
            btn.textContent = this.jumpLabel;
            btn.setAttribute("aria-label", this.jumpAriaLabel);
        }
    },
    showJump: function (area) {
        var btn = area.querySelector(":scope > .ai-jump-latest");
        if (!btn) {
            btn = document.createElement("button");
            btn.type = "button";
            btn.className = "ai-jump-latest";
            btn.textContent = this.jumpLabel;
            btn.setAttribute("aria-label", this.jumpAriaLabel);
            btn.addEventListener("click", function () {
                globalThis.HabitinatorAiChat.scrollToBottom();
            });
            area.appendChild(btn);
        }
        btn.hidden = false;
    },
    hideJump: function (area) {
        var scope = area || document;
        var btn = scope.querySelector ? scope.querySelector(".ai-jump-latest") : null;
        if (btn) btn.hidden = true;
    },
    clearActions: function () {
        try {
            var open = document.querySelectorAll(".ai-drawer-container .ai-message.show-actions");
            for (const item of open) item.classList.remove("show-actions");
            var active = document.activeElement;
            if (active?.closest?.(".ai-drawer-container")) {
                active.blur();
            }
        } catch (error_) { /* Clearing is best effort. */ }
    },
    drawerPreviousActive: null,
    drawerKeyHandler: null,
    drawerEnter: function () {
        try {
            var container = document.querySelector('.ai-drawer-container');
            if (!container) return false;
            if (!this.drawerPreviousActive || !document.contains(this.drawerPreviousActive)) {
                this.drawerPreviousActive = document.activeElement;
            }
            if (!this.drawerKeyHandler) {
                this.drawerKeyHandler = function (e) {
                    if (e.key !== 'Tab') return;
                    if (document.querySelector('.mud-popover.mud-popover-open')) return;
                    var box = document.querySelector('.ai-drawer-container');
                    if (!box) return;
                    var items = box.querySelectorAll('a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])');
                    var focusable = [];
                    for (const item of items) {
                        if (item.getClientRects().length > 0) focusable.push(item);
                    }
                    if (focusable.length === 0) { e.preventDefault(); return; }
                    var first = focusable[0];
                    var last = focusable.at(-1);
                    var active = document.activeElement;
                    if (e.shiftKey) {
                        if (!box.contains(active) || active === first) { e.preventDefault(); last.focus(); }
                    } else if (!box.contains(active) || active === last) { e.preventDefault(); first.focus(); }
                };
            }
            document.addEventListener('keydown', this.drawerKeyHandler, true);
            var coarse = false;
            try {
                coarse = globalThis.habitinatorIsMaui === true ||
                    (typeof globalThis.matchMedia === 'function' && globalThis.matchMedia('(pointer: coarse)').matches);
            } catch (error_) { /* Assume a fine pointer. */ }
            if (!coarse) {
                var target = container.querySelector('.ai-text-field textarea:not([disabled]), .ai-text-field input:not([disabled])') ||
                    container.querySelector('button:not([disabled])');
                if (target) target.focus();
            }
            return true;
        } catch (error_) {
            // A missing drawer means there is nothing to focus or trap.
        }
        return false;
    },
    drawerLeave: function () {
        try {
            if (this.drawerKeyHandler) document.removeEventListener('keydown', this.drawerKeyHandler, true);
            var prev = this.drawerPreviousActive;
            this.drawerPreviousActive = null;
            if (prev && typeof prev.focus === 'function' && document.contains(prev)) prev.focus();
        } catch (error_) { /* Focus restore is best effort. */ }
    },
    initGlobalDismiss: function () {
        try {
            if (document.documentElement.dataset.habitinatorAiDismiss === "1") return;
            document.documentElement.dataset.habitinatorAiDismiss = "1";
            var downX = 0;
            var downY = 0;
            document.addEventListener("pointerdown", function (e) {
                try {
                    if (e.pointerType !== "touch" && e.pointerType !== "pen") return;
                    downX = e.clientX;
                    downY = e.clientY;
                } catch (error_) { /* never break taps */ }
            }, { passive: true });
            document.addEventListener("pointerup", function (e) {
                try {
                    if (e.pointerType !== "touch" && e.pointerType !== "pen") return;
                    var dx = e.clientX - downX;
                    var dy = e.clientY - downY;
                    if (dx * dx + dy * dy > 144) return; // moved: it was a scroll
                    var t = e.target;
                    if (!t?.closest) return;
                    if (t.closest(".ai-message")) return; // bubbles toggle themselves
                    globalThis.HabitinatorAiChat.clearActions();
                } catch (error_) { /* never break taps */ }
            }, { passive: true });
        } catch (error_) { /* dismiss is best effort */ }
    }
};

// Removes the per-user chat history key and the legacy global key on logout.
globalThis.habitinatorClearAiChatStorage = function (key) {
    try {
        if (key) {
            localStorage.removeItem(key);
        }
        localStorage.removeItem("habitinator-ai-threads");
    } catch (error_) { /* storage may be unavailable */ }
};
