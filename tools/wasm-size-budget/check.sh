#!/usr/bin/env bash
# Fails when the published Blazor first-load payload exceeds budget.txt.
# Usage: check.sh <framework-dir>
# The framework dir of a publish is <publish-dir>/wwwroot/_framework.
# Publish to an empty directory because old fingerprinted files stay in a reused one.
#
# The budget counts what a browser downloads on a first load. Each logical file
# counts once, at its smallest published encoding: brotli, gzip, or raw. Source
# maps and the duplicate encodings of the same file do not count. Lazy assemblies
# are reported separately and do not count.
# Raise the budget only with a reason recorded in the PR, never to silence the gate.
set -euo pipefail

dir="${1:?usage: check.sh <framework-dir>}"
script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
budget="$(tr -d ' \r\n' < "$script_dir/budget.txt")"

if [[ ! -d "$dir" ]]; then
  echo "Framework directory not found: $dir"
  exit 1
fi

# Assemblies listed in BlazorWebAssemblyLazyLoad are fetched on first navigation
# to a route that needs them, not with the board boot. Keep this prefix in sync
# with that item in App.Web.Client.csproj.
lazy_prefix="App.Shared.RCL.Features."

# One line per file: "<bytes> <path>". Drop source maps, strip the encoding
# suffix to get the logical name, and keep the smallest size per logical file.
read -r transfer lazy raw <<<"$(
  find "$dir" -type f ! -name '*.map' -printf '%s %p\n' |
    awk -v lazy_prefix="$lazy_prefix" '
      {
        size = $1
        base = $2
        sub(/\.(br|gz)$/, "", base)
        name = base
        sub(/^.*\//, "", name)
        if (!(base in best) || size < best[base]) best[base] = size
        if ($2 !~ /\.(br|gz)$/) rawBest[base] = size
        if (index(name, lazy_prefix) == 1) lazyBase[base] = 1
      }
      END {
        for (base in best) {
          if (base in lazyBase) lazy += best[base]
          else transfer += best[base]
        }
        for (base in rawBest) raw += rawBest[base]
        printf "%d %d %d\n", transfer, lazy, raw
      }'
)"

echo "WASM _framework first-load transfer bytes: $transfer (budget $budget), lazy assembly bytes: $lazy, raw bytes: $raw"
if [[ "$transfer" -gt "$budget" ]]; then
  echo "WASM first-load payload exceeds budget by $((transfer - budget)) bytes."
  echo "Largest 10 logical files by raw size:"
  find "$dir" -type f ! -name '*.map' ! -name '*.br' ! -name '*.gz' -printf '%s %p\n' |
    sort -rn | head -10
  exit 1
fi
