#!/usr/bin/env bash
# Compiles and runs the OpenFootball 10-match 90-minute gameplay soak & telemetry benchmark harness.
# Usage: bash tools/gameplay-bench/run.sh [output_dir] [num_matches]
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../.." && pwd)"
out_dir="${1:-/home/linuxuser/GameDev/review/goal-gameplay}"
num_matches="${2:-10}"
mkdir -p "$out_dir"

U="${UNITY_EDITOR_DATA:-$HOME/Unity/6000.3.10f1/Editor/Data}"
DOTNET="$U/NetCoreRuntime/dotnet"
CSC="$U/DotNetSdkRoslyn/csc.dll"
FX="$(ls -d "$U"/NetCoreRuntime/shared/Microsoft.NETCore.App/*/ | tail -1)"
bin="$root/build/gameplay-bench"
mkdir -p "$bin"

core="$root/OpenFifa/Assets/Scripts/Core"
mapfile -t srcs < <(find "$core" -name '*.cs')
refs=()
for f in "$FX"*.dll; do
  case "$(basename "$f")" in
    Microsoft.VisualBasic*|mscorlib.dll|netstandard.dll|System.Private.*) ;;
    *) refs+=("-r:$f") ;;
  esac
done
refs+=("-r:$FX/System.Private.CoreLib.dll" "-r:$FX/System.Private.Uri.dll" "-r:$FX/netstandard.dll" "-r:$FX/mscorlib.dll")

"$DOTNET" "$CSC" -nologo -nowarn:CS1591,CS0618,CS8632,CS0168,CS0219 -optimize+ -langversion:9 -nostdlib -noconfig \
  -target:exe -out:"$bin/GameplayBench.dll" "${refs[@]}" "$here/GameplayBench.cs" "${srcs[@]}" >&2

v="$(basename "$FX")"
printf '{"runtimeOptions":{"tfm":"net6.0","framework":{"name":"Microsoft.NETCore.App","version":"%s"},"configProperties":{"System.GC.Concurrent":false,"System.Runtime.TieredCompilation":false}}}' "$v" \
  > "$bin/GameplayBench.runtimeconfig.json"

cd "$root/OpenFifa"
export BENCH_GIT_HEAD="$(git -C "$root" rev-parse HEAD)"
export BENCH_GIT_DIRTY="$(git -C "$root" status --porcelain | wc -l)"
"$DOTNET" "$bin/GameplayBench.dll" "$out_dir" "$num_matches"
python3 "$here/plot_charts.py" "$out_dir"
