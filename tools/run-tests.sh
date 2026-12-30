#!/usr/bin/env bash
# Native Electron development checks on Linux/macOS. No release build or real Discord access.
set -euo pipefail
root=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
cd "$root"
configuration=Release
skip_media=0
include_ui=0
no_restore=0
no_build=0
restricted_cpu=0
usage() {
    cat <<'HELP'
Usage: bash tools/run-tests.sh [--configuration Debug|Release] [--skip-media]
       [--include-ui] [--no-restore] [--no-build] [--restricted-cpu]
Runs the native Electron backend regression and JavaScript tests.
By default also verifies the system FFmpeg. --include-ui requires npm ci,
a graphical session (or Xvfb) and an unlocked Secret Service/KWallet on Linux.
No WPF tests or release installers are built.
HELP
}
while (($#)); do
    case "$1" in
        --configuration)
            [[ $# -ge 2 && ( $2 == Debug || $2 == Release ) ]] || { usage >&2; exit 2; }
            configuration=$2; shift ;;
        --skip-media) skip_media=1 ;;
        --include-ui) include_ui=1 ;;
        --no-restore) no_restore=1 ;;
        --no-build) no_build=1 ;;
        --restricted-cpu) restricted_cpu=1 ;;
        -h|--help) usage; exit 0 ;;
        *) echo "Unknown option: $1" >&2; usage >&2; exit 2 ;;
    esac
    shift
done
case "$(uname -s)" in Linux|Darwin) ;; *) echo 'Use tools/run-tests.ps1 on Windows.' >&2; exit 2 ;; esac
for command in dotnet node; do
    command -v "$command" >/dev/null || { echo "Required command not found: $command" >&2; exit 1; }
done
if (( ! skip_media )); then
    command -v ffmpeg >/dev/null || { echo 'FFmpeg missing. Install it or pass --skip-media.' >&2; exit 1; }
fi
if (( include_ui )); then
    # The framework-dependent apphost does not locate a per-user SDK via PATH.
    # Infer its actual root only if the caller did not specify one.
    if [[ -z ${DOTNET_ROOT:-} ]]; then
        dotnet_exe=$(command -v dotnet)
        dotnet_exe=$(node -p 'require("node:fs").realpathSync(process.argv[1])' "$dotnet_exe")
        dotnet_dir=$(dirname "$dotnet_exe")
        if [[ -d "$dotnet_dir/host/fxr" ]]; then export DOTNET_ROOT="$dotnet_dir"; fi
    fi
    command -v npm >/dev/null || { echo 'npm is required for --include-ui.' >&2; exit 1; }
    [[ -d desktop-electron/node_modules/electron ]] || { echo 'Run npm --prefix desktop-electron ci first.' >&2; exit 1; }
    if [[ $(uname -s) == Linux && -z ${DISPLAY:-} && -z ${WAYLAND_DISPLAY:-} ]]; then
        echo 'A graphical session or Xvfb is required for --include-ui.' >&2; exit 1
    fi
fi
project=Organessonium/Organessonium.ElectronBackend/Organessonium.ElectronBackend.csproj
output="Organessonium/Organessonium.ElectronBackend/bin/$configuration/net10.0"
if (( ! no_restore )); then dotnet restore "$project"; fi
if (( ! no_build )); then dotnet build "$project" -c "$configuration" --no-restore; fi
dll="$output/Organessonium.ElectronBackend.dll"
[[ -f "$dll" ]] || { echo "Backend not built: $dll" >&2; exit 1; }
self_test=(--self-test)
if ((skip_media)); then self_test+=(--skip-media); fi
if ((restricted_cpu)); then
    DOTNET_EnableHWIntrinsic=0 DOTNET_ReadyToRun=0 dotnet "$dll" "${self_test[@]}"
else
    dotnet "$dll" "${self_test[@]}"
fi
if (( ! skip_media )); then dotnet "$dll" --verify-media-runtime; fi
node --test desktop-electron/test/host.test.cjs tests/library-view-isolation.test.js
if ((include_ui)); then
    ORGANESSONIUM_ELECTRON_BACKEND="$root/$output/Organessonium.ElectronBackend" npm --prefix desktop-electron run test:ui
fi
echo 'Native Electron regression checks passed.'
