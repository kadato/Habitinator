globalThis.HabitinatorSortable = {
    instances: {},

    // Drop the entry before destroying it. Sortable throws when its element is already
    // detached, and a throw here used to leave a destroyed instance behind, so the next
    // init tried to destroy it again and the component died. Removing it first keeps the
    // registry usable whatever Sortable does.
    forget: function (columnId) {
        const instance = this.instances[columnId];
        if (!instance) return;
        delete this.instances[columnId];
        instance.dotNetRef = null;
        if (!instance.el) return;
        try {
            instance.destroy();
        } catch (error) {
            // The element is gone; there is nothing left to unbind.
        }
    },

    init: function (columnId, containerElement, dotNetRef) {
        const existing = this.instances[columnId];
        if (existing && existing.el === containerElement) {
            existing.dotNetRef = dotNetRef;
            return;
        }
        this.forget(columnId);

        if (!containerElement) return;

        const isMaui = !!globalThis.habitinatorIsMaui;
        const instance = new Sortable(containerElement, {
            animation: 0,
            ghostClass: 'board-sortable-ghost',
            chosenClass: 'board-sortable-chosen',
            dragClass: 'board-sortable-drag',
            handle: '.board-card',
            forceFallback: isMaui,
            fallbackOnBody: true,
            fallbackClass: 'board-sortable-fallback-drag',
            filter: '.board-sq, .board-check, .board-card__delete, .board-subtask-pill, .board-subtask-cb, [data-no-drag]',
            preventOnFilter: false,
            delay: 250,
            delayOnTouchOnly: true,
            touchStartThreshold: 8,
            fallbackTolerance: 3,
            onEnd: function (evt) {
                const oldIndex = evt.oldIndex;
                const newIndex = evt.newIndex;

                if (oldIndex === undefined || newIndex === undefined || oldIndex === newIndex) {
                    return;
                }

                // Revert the DOM changes made by Sortable immediately
                // so that Blazor can update the state and re-render cleanly.
                if (evt.from && evt.item) {
                    evt.item.remove();
                    if (oldIndex >= evt.from.children.length) {
                        evt.from.appendChild(evt.item);
                    } else {
                        evt.from.insertBefore(evt.item, evt.from.children[oldIndex]);
                    }
                }

                const currentDotNetRef = instance.dotNetRef;
                if (currentDotNetRef) {
                    try {
                        Promise.resolve(currentDotNetRef.invokeMethodAsync('OnJsReorderAsync', oldIndex, newIndex)).catch(() => {});
                    } catch { /* ignore disposed refs during navigation */ }
                }
            }
        });

        instance.dotNetRef = dotNetRef;
        this.instances[columnId] = instance;
    },
    destroy: function (columnId) {
        this.forget(columnId);
    }
};

