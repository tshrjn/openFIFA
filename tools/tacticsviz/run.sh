#!/usr/bin/env bash
# Compiles and runs TacticsViz.cs via Unity's Roslyn csc.dll in ~5 seconds, then renders Opta/StatsBomb comparison PNGs.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../.." && pwd)"
U="${UNITY_EDITOR_DATA:-$HOME/Unity/6000.3.10f1/Editor/Data}"
DOTNET="$U/NetCoreRuntime/dotnet"
CSC="$U/DotNetSdkRoslyn/csc.dll"
FX="$(ls -d "$U"/NetCoreRuntime/shared/Microsoft.NETCore.App/*/ | tail -1)"
out="${OUT_DIR:-$here/bin}"
review_dir="${1:-/home/linuxuser/GameDev/review/goal-team-behavior}"
mkdir -p "$out" "$review_dir"

core="$root/OpenFifa/Assets/Scripts/Core"
mapfile -t srcs < <(find "$core" -name '*.cs')
refs=()
for f in "$FX"*.dll; do
  case "$(basename "$f")" in
    Microsoft.VisualBasic*|*Native*) ;;
    *) refs+=("-r:$f") ;;
  esac
done

"$DOTNET" "$CSC" -nologo -nowarn:CS1591,CS0618,CS8632,CS0414,CS0169,CS0649 -optimize+ -langversion:9 -nostdlib -noconfig \
  -target:exe -out:"$out/tacticsviz.dll" "${refs[@]}" "$here/TacticsViz.cs" "${srcs[@]}" >&2

v="$(basename "$FX")"
printf '{"runtimeOptions":{"tfm":"net6.0","framework":{"name":"Microsoft.NETCore.App","version":"%s"},"configProperties":{"System.GC.Concurrent":false,"System.Runtime.TieredCompilation":false}}}' "$v" > "$out/tacticsviz.runtimeconfig.json"

"$DOTNET" "$out/tacticsviz.dll" "$review_dir"
python3 "$here/visualize.py" "$review_dir"
