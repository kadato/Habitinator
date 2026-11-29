# WebAssembly size budget

`check.sh` fails when the published `_framework` payload exceeds `budget.txt`. It counts each logical file once, at its smallest published encoding, so the number matches what a browser downloads on a first load. Source maps and duplicate `.gz` and `.br` copies do not count. `budget.txt` holds the budget in bytes.

```bash
dotnet publish src/App.Web/App.Web.csproj --configuration Release -o /tmp/habitinator-publish
bash tools/wasm-size-budget/check.sh /tmp/habitinator-publish/wwwroot/_framework
```

`measure-first-load.py` measures a running host on a slow phone profile: a 390x844 viewport, 4x CPU slowdown, 1.6 Mbps down, 750 kbps up, and 150 ms round trip, with the cache disabled and service workers blocked. It reports the landing-page LCP and the board's transfer size and time to interactive after the demo guest sign-in.

```bash
pip install playwright && playwright install chromium
python3 tools/wasm-size-budget/measure-first-load.py http://127.0.0.1:5052
```

The published `App.Web` output in the Testing environment is the closest local match to production for both tools.
