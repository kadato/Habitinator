#!/usr/bin/env bash
# Fails when the published Blazor _framework payload exceeds budget.txt.
# Usage: check.sh <framework-dir>
# The framework dir of a publish is <publish-dir>/wwwroot/_framework.
#
# The budget counts what a browser downloads on a first load. Each logical file
# counts once, at its smallest published encoding: brotli, gzip, or raw. Source
# maps and the duplicate encodings of the same file do not count.
# The last measured payload was 3.8 MB against the 4.2 MB budget. Raise the budget
# only with a reason recorded in the PR, never to silence the gate.
set -euo pipefail

dir="${1:?usage: check.sh <framework-dir>}"
script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
budget="$(tr -d ' \r\n' < "$script_dir/budget.txt")"

if [[ ! -d "$dir" ]]; then
  echo "Framework directory not found: $dir"
  exit 1
fi

# One line per file: "<bytes> <path>". Drop source maps, strip the encoding
# suffix to get the logical name, and keep the smallest size per logical file.
read -r transfer raw <<<"$(
  find "$dir" -type f ! -name '*.map' -printf '%s %p\n' |
    awk '
      {
        size = $1
        base = $2
        sub(/\.(br|gz)$/, "", base)
        if (!(base in best) || size < best[base]) best[base] = size
        if ($2 !~ /\.(br|gz)$/) rawBest[base] = size
      }
      END {
        for (base in best) transfer += best[base]
        for (base in rawBest) raw += rawBest[base]
        printf "%d %d\n", transfer, raw
      }'
)"

echo "WASM _framework transfer bytes: $transfer (budget $budget), raw bytes: $raw"
if [[ "$transfer" -gt "$budget" ]]; then
  echo "WASM payload exceeds budget by $((transfer - budget)) bytes."
  echo "Largest 10 logical files by raw size:"
  find "$dir" -type f ! -name '*.map' ! -name '*.br' ! -name '*.gz' -printf '%s %p\n' |
    sort -rn | head -10
  exit 1
fi
