# WebAssembly size budget

`check.sh` fails when the published `_framework` first-load payload exceeds `budget.txt`. It counts each logical file once, at its smallest published encoding, so the number matches what a browser downloads on a first load. Source maps and duplicate `.gz` and `.br` copies do not count. `budget.txt` holds the budget in bytes.

Assemblies listed in `BlazorWebAssemblyLazyLoad` are fetched on the first navigation to a page that needs them, not with the board boot. The script excludes the `App.Shared.RCL.Features.` prefix from the first-load total and reports those bytes separately. Keep the prefix in sync with `App.Web.Client.csproj` when a lazy assembly is added or renamed.

Publish to an empty directory. `dotnet publish` leaves old fingerprinted files in a reused output directory, and the script counts each fingerprint as a separate file.

```bash
rm -rf /tmp/habitinator-publish
dotnet publish src/App.Web/App.Web.csproj --configuration Release -o /tmp/habitinator-publish
bash tools/wasm-size-budget/check.sh /tmp/habitinator-publish/wwwroot/_framework
```

`measure-first-load.py` measures a running host on a slow phone profile: a 390x844 viewport, 4x CPU slowdown, 1.6 Mbps down, 750 kbps up, and 150 ms round trip, with the cache disabled and service workers blocked. It reports the landing-page LCP and the board's transfer size and time to interactive after the demo guest sign-in.

```bash
pip install playwright && playwright install chromium
python3 tools/wasm-size-budget/measure-first-load.py http://127.0.0.1:5052
```

The published `App.Web` output in the Testing environment is the closest local match to production for both tools.
