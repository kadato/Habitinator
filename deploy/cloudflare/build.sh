#!/usr/bin/env bash
set -euo pipefail

OUT_DIR="${1:-artifacts/cloudflare-pages}"
rm -rf "$OUT_DIR"

dotnet publish src/App.Web.Client/App.Web.Client.csproj \
  -c Release \
  -p:StandaloneWeb=true \
  -o "$OUT_DIR"

WWWROOT="$OUT_DIR/wwwroot"

# Copy shared static PWA assets from App.Web/wwwroot.
for asset in favicon.ico favicon.png favicon.svg apple-touch-icon.png manifest.webmanifest og-image.png robots.txt; do
  if [[ -f "src/App.Web/wwwroot/$asset" ]]; then
    cp "src/App.Web/wwwroot/$asset" "$WWWROOT/"
  fi
done
for dir in brand icons; do
  if [[ -d "src/App.Web/wwwroot/$dir" ]]; then
    cp -r "src/App.Web/wwwroot/$dir" "$WWWROOT/"
  fi
done

# Remove precompressed sidecars and source maps: Cloudflare compresses at the edge,
# so keeping .br/.gz/.map files only bloats upload size and deploy time.
find "$WWWROOT" -type f \( -name '*.br' -o -name '*.gz' -o -name '*.map' \) -delete

# Overlay Cloudflare shell and edge cache headers.
cp deploy/cloudflare/index.html "$WWWROOT/index.html"
cp deploy/cloudflare/_headers "$WWWROOT/_headers"

# Also prepare a Cloudflare Build Output bundle for `cf deploy --prebuilt`
# with worker name "habitinator" and SPA fallback routing enabled.
CF_OUT=".cloudflare/output/v1/workers/default"
rm -rf .cloudflare/output
mkdir -p "$CF_OUT"
cp -r "$WWWROOT" "$CF_OUT/assets"
cat > "$CF_OUT/worker.config.json" <<'EOF'
{"name":"habitinator","compatibilityDate":"2026-12-07","assets":{"notFoundHandling":"single-page-application"}}
EOF
cat > .cloudflare/output/v1/config.json <<'EOF'
{"producer":{"name":"cf","version":"1.0.0"},"buildContext":{"isPreview":false}}
EOF

FILE_COUNT=$(find "$WWWROOT" -type f | wc -l)
TOTAL_SIZE=$(du -sh "$WWWROOT" | cut -f1)
echo "Cloudflare bundle ready in: $WWWROOT ($FILE_COUNT files, $TOTAL_SIZE)"
echo "Deploy with: cf deploy --prebuilt"
