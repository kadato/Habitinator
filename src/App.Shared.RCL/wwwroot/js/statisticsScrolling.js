// Snaps heatmap and week bar wrappers to the end, the rightmost edge, on load and filter changes.
// Snaps instantly. The wraps use CSS smooth scrolling for user gestures. That smoothing would turn
// a programmatic scrollLeft assignment into a slow crawl across the whole grid.
globalThis.scrollHeatmapsToEnd = function () {
    requestAnimationFrame(() => {
        const updates = [];
        const collect = (selector) => {
            document.querySelectorAll(selector).forEach(el => {
                const max = el.scrollWidth - el.clientWidth;
                if (el.scrollLeft < max - 2) {
                    updates.push({ el, target: el.scrollWidth });
                }
            });
        };
        collect('.stats-heatmap-wrap');
        collect('.stats-week-bars');

        for (const { el, target } of updates) {
            const prev = el.style.scrollBehavior;
            el.style.scrollBehavior = 'auto';
            el.scrollLeft = target;
            el.style.scrollBehavior = prev;
        }
    });
};

// Moves DOM focus to one heatmap cell. Blazor owns the roving tabindex state
// and calls here after arrow keys. Scoped by grid id, since a page can hold
// several grids at once.
globalThis.focusHeatmapCell = function (gridId, row, col) {
    const btn = document.querySelector(
        `.stats-heatmap-grid[data-grid="${gridId}"] .stats-heatmap-day-btn[data-row="${row}"][data-col="${col}"]`);
    if (btn) {
        btn.focus();
    }
};
