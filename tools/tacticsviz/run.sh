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

export TACTICSVIZ_HEAD="$(git -C "$root" rev-parse --short HEAD 2>/dev/null || echo unknown)"
export TACTICSVIZ_DIRTY="$(git -C "$root" status --porcelain 2>/dev/null | wc -l | tr -d ' ')"
export TACTICSVIZ_RUN_ID="$(date -u +%Y%m%dT%H%M%SZ)-${TACTICSVIZ_HEAD}"
"$DOTNET" "$out/tacticsviz.dll" "$review_dir"
python3 "$here/visualize.py" "$review_dir"
# Also build compact <=1600px 92% JPEGs (<3 MB total) in preview_jpg/ for zero-drop multimodal council inspection.
python3 - "$review_dir" <<'PY'
import os, sys
from PIL import Image
rdir = sys.argv[1]
pdir = os.path.join(rdir, "preview_jpg")
os.makedirs(pdir, exist_ok=True)
total = 0
for fn in sorted(os.listdir(rdir)):
    if not fn.endswith(".png"):
        continue
    im = Image.open(os.path.join(rdir, fn)).convert("RGB")
    w, h = im.size
    scale = min(1.0, 1600.0 / max(w, h))
    if scale < 1.0:
        im = im.resize((int(w * scale), int(h * scale)), Image.LANCZOS)
    out = os.path.join(pdir, fn[:-4] + ".jpg")
    im.save(out, "JPEG", quality=92, optimize=True)
    total += os.path.getsize(out)
print(f"[run.sh] preview_jpg/ ready ({total / 1024 / 1024:.2f} MB total)")
PY
