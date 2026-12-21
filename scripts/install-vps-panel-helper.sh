#!/usr/bin/env bash
set -Eeuo pipefail

source_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
install -o root -g root -m 0750 "$source_dir/vps-panel-helper" /usr/local/sbin/vps-panel-helper
sed -i 's/\r$//' /usr/local/sbin/vps-panel-helper
python3 -m py_compile /usr/local/sbin/vps-panel-helper
