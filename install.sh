#!/usr/bin/env bash
set -euo pipefail
cd -- "$(dirname -- "$0")"
if [[ $EUID == 0 ]]; then echo "Build as a regular user with sudo access." >&2; exit 1; fi
for tool in dotnet sudo apt-get; do
  command -v "$tool" >/dev/null || { echo "Missing prerequisite: $tool" >&2; exit 1; }
done
[[ $(uname -m) == x86_64 ]] || { echo 'Requires Linux x64'; exit 1; }
dotnet --list-sdks | grep -q '^10\.' || { echo 'Install the .NET 10 SDK first'; exit 1; }
stage=$(mktemp -d)
trap 'rm -rf -- "$stage"' EXIT
dotnet publish src/VpsDeploymentPanel.Web -c Release -r linux-x64 --self-contained false -o "$stage"
for file in VpsDeploymentPanel.Web.dll appsettings.json install-panel.sh vps-panel-helper; do
  [[ -s "$stage/$file" ]] || { echo "Missing publish file: $file" >&2; exit 1; }
done
echo 'Installer changes system services, Nginx and FTP settings and applies database migrations.'
read -r -p 'Type INSTALL to continue: ' answer
[[ $answer == INSTALL ]] || exit 1
cd "$stage"
sudo bash ./install-panel.sh
