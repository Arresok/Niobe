#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"

cd "$REPO_ROOT"
echo "Обновление кода из ветки server..."
git pull --ff-only

cd "$SCRIPT_DIR"
chmod +x ./run.sh ./install-service.sh ./update.sh
./install-service.sh
