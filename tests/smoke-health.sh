#!/usr/bin/env bash
set -euo pipefail

cd "$(dirname "$0")/.."

image_name="easy-lottery-api-smoke"
container_name="easy-lottery-api-smoke"

cleanup() {
  docker rm -f "$container_name" >/dev/null 2>&1 || true
}
trap cleanup EXIT

docker build -f src/EasyLotteryAPI/Dockerfile -t "$image_name" .
docker run -d --name "$container_name" -p 18930:18930 -e ASPNETCORE_ENVIRONMENT=Production -e Storage__Directory=/data "$image_name"

for _ in $(seq 1 30); do
  if curl --fail --silent http://localhost:18930/health/live >/dev/null 2>&1; then
    break
  fi
  sleep 2
  if ! docker ps --format '{{.Names}}' | grep -qx "$container_name"; then
    echo "Container exited before becoming healthy" >&2
    docker logs "$container_name" >&2 || true
    exit 1
  fi
done

curl --fail http://localhost:18930/health/live >/dev/null
curl --fail http://localhost:18930/health/ready >/dev/null
for path in / /vue/index.html; do
  body=$(curl --fail --silent --show-error "http://localhost:18930$path")
  if ! grep -q '/vue/assets/' <<<"$body"; then
    echo "Vue assets missing from $path" >&2
    exit 1
  fi
done

for path in /_framework/blazor.webassembly.js /index.html; do
  status=$(curl --silent --show-error --output /dev/null --write-out '%{http_code}' "http://localhost:18930$path")
  if [[ "$status" != 404 ]]; then
    echo "Retired asset $path returned $status, expected 404" >&2
    exit 1
  fi
done

echo "Health endpoints and Vue static assets are responding"
