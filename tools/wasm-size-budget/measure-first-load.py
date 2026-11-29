#!/usr/bin/env python3
"""Measures the first load of a running Habitinator host on a slow phone profile.

Usage:
    python3 tools/wasm-size-budget/measure-first-load.py http://127.0.0.1:5052

Requires the Playwright Python package and its Chromium build:
    pip install playwright && playwright install chromium

The profile is a 390x844 mobile viewport, 4x CPU throttling, and 1.6 Mbps
download, 750 kbps upload, 150 ms round trip. Service workers are blocked and
the cache is disabled, so this is a cold first visit. The script prints the
landing-page LCP, the board's transfer size, and the time until the board is
interactive after the demo guest sign-in.
"""

import json
import statistics
import sys

from playwright.sync_api import sync_playwright

BASE = sys.argv[1] if len(sys.argv) > 1 else "http://127.0.0.1:5052"

LCP_INIT = """
window.__lcp = 0;
new PerformanceObserver((list) => {
  for (const entry of list.getEntries()) {
    if (entry.startTime > window.__lcp) window.__lcp = entry.startTime;
  }
}).observe({ type: 'largest-contentful-paint', buffered: true });
"""

READ_METRICS = """
() => {
  const nav = performance.getEntriesByType('navigation')[0];
  const resources = performance.getEntriesByType('resource');
  let transfer = 0, decoded = 0, framework = 0, frameworkTransfer = 0;
  for (const r of resources) {
    transfer += r.transferSize || 0;
    decoded += r.decodedBodySize || 0;
    if (r.name.includes('/_framework/')) {
      framework++;
      frameworkTransfer += r.transferSize || 0;
    }
  }
  return {
    lcp: window.__lcp,
    ttfb: nav ? nav.responseStart : null,
    load: nav ? nav.loadEventEnd : null,
    resourceCount: resources.length,
    transferBytes: transfer,
    decodedBytes: decoded,
    frameworkRequests: framework,
    frameworkTransferBytes: frameworkTransfer
  };
}
"""


def measure(browser):
    context = browser.new_context(
        viewport={"width": 390, "height": 844},
        device_scale_factor=2,
        is_mobile=True,
        has_touch=True,
        service_workers="block",
    )
    page = context.new_page()
    page.add_init_script(LCP_INIT)
    cdp = context.new_cdp_session(page)
    cdp.send("Network.enable")
    cdp.send("Network.setCacheDisabled", {"cacheDisabled": True})
    cdp.send(
        "Network.emulateNetworkConditions",
        {
            "offline": False,
            "latency": 150,
            "downloadThroughput": 1_600_000 / 8,
            "uploadThroughput": 750_000 / 8,
        },
    )
    cdp.send("Emulation.setCPUThrottlingRate", {"rate": 4})

    page.goto(BASE + "/", wait_until="load", timeout=180_000)
    page.wait_for_timeout(3_000)
    page.wait_for_load_state("networkidle", timeout=180_000)
    landing = page.evaluate(READ_METRICS)

    page.get_by_role("button", name="Try the demo board").click(timeout=60_000)
    page.wait_for_selector(".board-card", timeout=120_000)
    # The layout loads the keyboard script over JS interop after the interactive
    # board renders, so this fires once WebAssembly owns the page.
    page.wait_for_function(
        "() => !!window.HabitinatorKeyboardShortcuts", timeout=180_000
    )
    interactive_ms = page.evaluate("() => performance.now()")
    page.wait_for_load_state("networkidle", timeout=180_000)
    page.wait_for_timeout(2_000)
    board = page.evaluate(READ_METRICS)

    context.close()
    return {"landing": landing, "board": board, "interactiveAfterMs": interactive_ms}


def main():
    runs = []
    with sync_playwright() as p:
        browser = p.chromium.launch(headless=True)
        for _ in range(2):
            runs.append(measure(browser))
        browser.close()

    landing_lcps = [r["landing"]["lcp"] for r in runs]
    landing_loads = [r["landing"]["load"] for r in runs]
    print(
        f"landing: LCP median {statistics.median(landing_lcps):.0f} ms, "
        f"load median {statistics.median(landing_loads):.0f} ms"
    )
    for key in ("landing", "board"):
        transfers = [r[key]["transferBytes"] for r in runs]
        framework = [r[key]["frameworkTransferBytes"] for r in runs]
        print(
            f"{key}: transfer median {statistics.median(transfers) / 1e6:.2f} MB "
            f"(framework {statistics.median(framework) / 1e6:.2f} MB, "
            f"{runs[0][key]['frameworkRequests']} requests)"
        )
    print(
        "board interactive after demo click (ms): "
        + ", ".join(f"{r['interactiveAfterMs']:.0f}" for r in runs)
    )
    print(json.dumps(runs, indent=2))


if __name__ == "__main__":
    sys.exit(main())
