#!/usr/bin/env bash
set -euo pipefail
cd -- "$(dirname -- "${BASH_SOURCE[0]}")"
configuration=Debug
run_tests=false
run_smoke=false
publish_runtime=''
while (($#)); do
  case "$1" in
    --release) configuration=Release ;;
    --test) run_tests=true ;;
    --smoke) run_smoke=true ;;
    --publish) shift; publish_runtime="${1:?Specify a runtime, for example linux-x64.}"; configuration=Release ;;
    *) printf 'Unknown option: %s\n' "$1" >&2; exit 2 ;;
  esac
  shift
done
if [[ -n "$publish_runtime" ]]; then
  case "$publish_runtime" in win-x64|win-arm64|linux-x64|linux-arm64|osx-x64|osx-arm64) ;; *) printf 'Unsupported runtime: %s\n' "$publish_runtime" >&2; exit 2 ;; esac
fi
dotnet restore Nawa.slnx --locked-mode --disable-parallel -m:1
dotnet build Nawa.slnx --no-restore -c "$configuration" --nologo -m:1 /p:UseSharedCompilation=false
dotnet run --project tools/Nawa.Verify --no-build -c "$configuration" -- audit .
if $run_tests; then dotnet test Nawa.slnx --no-build -c "$configuration" --nologo -m:1 --logger 'trx;LogFilePrefix=nawa'; fi
if $run_smoke; then dotnet run --project tests/Nawa.Desktop.Smoke --no-build -c "$configuration" -- "$PWD/TestResults/native"; fi
if [[ -n "$publish_runtime" ]]; then
  mkdir -p publish
  staging="$(mktemp -d "publish/.staging-$publish_runtime-XXXXXXXX")"
  previous="$staging.previous"
  trap 'if [[ -n "${staging:-}" && -d "$staging" ]]; then rm -rf -- "$staging"; fi' EXIT
  restore_publish_project() {
    local project="$1"
    if [[ -f "${project%/*}/packages.$publish_runtime.lock.json" ]]; then
      dotnet restore "$project" -r "$publish_runtime" --locked-mode --disable-parallel -m:1 /p:SelfContained=true
    else
      printf 'Creating the first %s lock graph for %s; retain the generated lock files with the source.\n' "$publish_runtime" "$project"
      dotnet restore "$project" -r "$publish_runtime" --disable-parallel -m:1 /p:SelfContained=true
    fi
  }
  restore_publish_project src/Nawa.Desktop/Nawa.Desktop.csproj
  dotnet publish src/Nawa.Desktop/Nawa.Desktop.csproj --no-restore -c Release -r "$publish_runtime" --self-contained true -o "$staging" --nologo -m:1 /p:UseSharedCompilation=false /p:PublishTrimmed=false /p:PublishSingleFile=false
  restore_publish_project src/Nawa.Cli/Nawa.Cli.csproj
  dotnet publish src/Nawa.Cli/Nawa.Cli.csproj --no-restore -c Release -r "$publish_runtime" --self-contained true -o "$staging/cli" --nologo -m:1 /p:UseSharedCompilation=false /p:PublishTrimmed=false /p:PublishSingleFile=false
  if [[ "$publish_runtime" == win-* ]]; then
    restore_publish_project src/Nawa.Ocr.Windows/Nawa.Ocr.Windows.csproj
    dotnet publish src/Nawa.Ocr.Windows/Nawa.Ocr.Windows.csproj --no-restore -c Release -r "$publish_runtime" --self-contained true -o "$staging/ocr" --nologo -m:1 /p:UseSharedCompilation=false /p:PublishTrimmed=false /p:PublishSingleFile=false
    cp -- LICENSE NOTICE "$staging/ocr/"
    dotnet run --project tools/Nawa.Verify --no-build -c "$configuration" -- notices . "$staging/ocr/THIRD-PARTY-NOTICES.md" --assets src/Nawa.Ocr.Windows/obj/project.assets.json --strict
    dotnet run --project tools/Nawa.Verify --no-build -c "$configuration" -- distribution "$staging/ocr" --runtime "$publish_runtime"
    restore_publish_project tools/Nawa.ApprovalAdmin/Nawa.ApprovalAdmin.csproj
    dotnet publish tools/Nawa.ApprovalAdmin/Nawa.ApprovalAdmin.csproj --no-restore -c Release -r "$publish_runtime" --self-contained true -o "$staging/admin" --nologo -m:1 /p:UseSharedCompilation=false /p:PublishTrimmed=false /p:PublishSingleFile=false
    cp -- LICENSE NOTICE "$staging/admin/"
    dotnet run --project tools/Nawa.Verify --no-build -c "$configuration" -- notices . "$staging/admin/THIRD-PARTY-NOTICES.md" --assets tools/Nawa.ApprovalAdmin/obj/project.assets.json --strict
    dotnet run --project tools/Nawa.Verify --no-build -c "$configuration" -- distribution "$staging/admin" --runtime "$publish_runtime"
  fi
  cp -- LICENSE NOTICE "$staging/"
  cp -- LICENSE NOTICE "$staging/cli/"
  dotnet run --project tools/Nawa.Verify --no-build -c "$configuration" -- notices . "$staging/THIRD-PARTY-NOTICES.md" --strict
  dotnet run --project tools/Nawa.Verify --no-build -c "$configuration" -- notices . "$staging/cli/THIRD-PARTY-NOTICES.md" --assets src/Nawa.Cli/obj/project.assets.json --strict
  dotnet run --project tools/Nawa.Verify --no-build -c "$configuration" -- distribution "$staging" --runtime "$publish_runtime"
  dotnet run --project tools/Nawa.Verify --no-build -c "$configuration" -- distribution "$staging/cli" --runtime "$publish_runtime"
  if [[ -d "publish/$publish_runtime" ]]; then mv -- "publish/$publish_runtime" "$previous"; fi
  if mv -- "$staging" "publish/$publish_runtime"; then
    if [[ -d "$previous" ]]; then rm -rf -- "$previous"; fi
  else
    if [[ -d "$previous" ]]; then mv -- "$previous" "publish/$publish_runtime"; fi
    exit 1
  fi
  printf 'Self-contained application: %s/publish/%s\n' "$PWD" "$publish_runtime"
fi
