#!/bin/bash
# Genel kabul betiği: bir asset'i iki kez build eder, geometri hash'ini karşılaştırır, verify koşar.
# Kullanım (repo kökünden): bash tools/blender/kabul.sh <asset> [beklenen dosya ...]
#   <asset>  build_<asset>.py ve verify_<asset>.py adındaki kısım (ör. thief, villagers_a)
#   beklenen dosya: repo köküne göre yol (ör. Export/Thief/SK_Thief_Red.fbx)
# is-birlestir.js ile: --kabul "bash tools/blender/kabul.sh thief Export/Thief/SK_Thief_Red.fbx"
# Build betiği geometri hash'ini "GEOMETRY_SHA256 <hash>" satırıyla basmalı (büyük/küçük harf fark etmez).
set -e
A="${1:?asset adi gerekli (ornek: thief)}"; shift
BUILD="tools/blender/build_$A.py"; VERIFY="tools/blender/verify_$A.py"
[ -f "$BUILD" ] || { echo "KABUL FAIL: $BUILD yok"; exit 1; }
[ -f "$VERIFY" ] || { echo "KABUL FAIL: $VERIFY yok"; exit 1; }
# Commit'lenmemiş değişiklik varsa çalışma: aşağıdaki geri yükleme onları silerdi
git diff --quiet HEAD -- || { echo "KABUL FAIL: commit'lenmemis degisiklik var; once commit at"; git diff --stat HEAD | tail -5; exit 1; }
# Build çıktıları bayt düzeyinde farklı olabilir (zaman damgası); bitince izlenen dosyaları geri yükle
trap 'git checkout -q -- . 2>/dev/null' EXIT
B="${BLENDER:-C:/Program Files/Blender Foundation/Blender 5.2/blender.exe}"
run() { "$B" -b --factory-startup --python-exit-code 1 --python "$1" -- ${4:-} > "$2" 2>&1 || { tail -40 "$2"; echo "KABUL FAIL: $1"; exit 1; }; grep -q "$3" "$2" || { tail -40 "$2"; echo "KABUL FAIL: '$3' yok ($1)"; exit 1; }; }
T=$(mktemp -d)
# KABUL_RENDER=1 verilmezse build'ler render almaz (hızlı kabul)
FLAGS=""; [ "${KABUL_RENDER:-0}" = "1" ] || FLAGS="--no-render"
run "$BUILD" "$T/b1.log" "BUILD OK" "$FLAGS"
H1=$(grep -ai "geometry_sha256" "$T/b1.log" | tail -1)
run "$BUILD" "$T/b2.log" "BUILD OK" "$FLAGS"
H2=$(grep -ai "geometry_sha256" "$T/b2.log" | tail -1)
[ -n "$H1" ] && [ "$H1" = "$H2" ] || { echo "KABUL FAIL: geometri SHA256 yok ya da iki build'de farkli ($H1 / $H2)"; exit 1; }
git status --porcelain --untracked-files=no > "$T/pre.txt"
run "$VERIFY" "$T/v.log" "VERIFY OK"
git status --porcelain --untracked-files=no > "$T/post.txt"
cmp -s "$T/pre.txt" "$T/post.txt" || { echo "KABUL FAIL: verify izlenen dosya degistirdi"; diff "$T/pre.txt" "$T/post.txt"; exit 1; }
for f in "$@"; do [ -f "$f" ] || { echo "KABUL FAIL: $f yok"; exit 1; }; done
echo "KABUL OK: $A ($H1)"
