#!/bin/sh
set -eu
ROOT=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
if [ -x "$ROOT/runtime/bun/bun" ]; then
  exec "$ROOT/runtime/bun/bun" "$ROOT/install.ts" "$@"
fi
if command -v bun >/dev/null 2>&1; then
  exec bun "$ROOT/install.ts" "$@"
fi
printf 'ERROR: bundled Bun not found and no bun executable is available.\n' >&2
exit 1
