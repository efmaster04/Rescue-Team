#!/bin/bash
# Bir render klasörünü tek bir kontak sayfasına dizer (görsel turda tek görsel okumak için).
# Kullanım: bash tools/blender/kontak.sh <klasör> [çıktı.jpg] [sütun=4] [hücre_genişliği=480]
# Çıktı varsayılanı: %TEMP%/kontak_<klasör adı>.jpg. Hücrelere dosya adı yazılır.
set -e
DIR="${1:?render klasoru gerekli}"; COLS="${3:-4}"; W="${4:-480}"; H=$(( W * 9 / 16 ))
OUT="${2:-$(cygpath -m "${TEMP:-/tmp}")/kontak_$(basename "$DIR").jpg}"
T=$(mktemp -d); trap 'rm -rf "$T"' EXIT
i=0
for f in "$DIR"/*.png "$DIR"/*.jpg; do
  [ -f "$f" ] || continue
  case "$(basename "$f")" in compare_*) continue;; esac  # konsept karşılaştırması ayrı okunur
  n=$(printf "%03d" $i)
  ad=$(basename "$f" | sed 's/\.[^.]*$//; s/[:\\]/_/g')
  ffmpeg -loglevel error -y -i "$f" -vf "scale=$W:$H:force_original_aspect_ratio=decrease,pad=$W:$H:(ow-iw)/2:(oh-ih)/2:color=gray,drawtext=fontfile='C\:/Windows/Fonts/arial.ttf':text='$ad':x=6:y=6:fontsize=16:fontcolor=white:box=1:boxcolor=black@0.6" "$T/k_$n.png"
  i=$((i+1))
done
[ $i -gt 0 ] || { echo "KONTAK FAIL: $DIR icinde png/jpg yok"; exit 1; }
ROWS=$(( (i + COLS - 1) / COLS ))
ffmpeg -loglevel error -y -framerate 1 -i "$T/k_%03d.png" -vf "tile=${COLS}x${ROWS}:padding=4:color=black" -frames:v 1 -q:v 4 "$OUT"
echo "KONTAK OK: $OUT ($i gorsel, ${COLS}x${ROWS})"
