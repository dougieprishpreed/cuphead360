#!/usr/bin/env bash
# Cuphead360's own xsdk checkout: the xsdk build.sh links, with console/xsdk/patches/xsdk-*.patch on top and its
# libraries built. vulkan4xenon, glslang and the toolchain stay the CTR360-XSDK distro's shared ones in /opt/ctr360-xsdk
# (read only: other projects build against them).
#
#   [XSDK=/opt/cuphead360-xsdk/deps/xsdk TOOLCHAIN=/opt/ctr360-xsdk/toolchain/bin/powerpc-xsdk-elf-] console/xsdk/deps.sh
#
# The checkout starts as a clone of the shared one (or of github.com/xenosworks/xsdk where there's none) at the same
# commit. Patches, in name order:
#   xsdk-interlaced-output     clover360's: 1280x720 scaled onto 1080i outputs, which kept the kernel's 640x480 and so
#                              failed vulkan4xenon's swapchain; progressive outputs unchanged
#   xsdk-sd-interlaced-output  Balatro360's, on top of it: 480i and 576i by the kernel's own scaler set-up (the first
#                              patch alone stops the display there), from xenosworks/xsdk#25's measurements
# The second changes files the first one does, so neither can be reverse-checked alone: the checkout's files are
# compared with its commit plus the first k patches (in a scratch index), and the ones it lacks are applied. A checkout
# with other changes, or a patch that no longer applies, stops here.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
SHARED=/opt/ctr360-xsdk/xsdk
XSDK="${XSDK:-/opt/cuphead360-xsdk/deps/xsdk}"
TOOLCHAIN="${TOOLCHAIN:-/opt/ctr360-xsdk/toolchain/bin/powerpc-xsdk-elf-}"
if [ ! -d "$XSDK/.git" ]; then
  mkdir -p "$(dirname "$XSDK")"
  if [ -d "$SHARED/.git" ]; then
    git clone -q "$SHARED" "$XSDK"
    git -C "$XSDK" checkout -q "$(git -C "$SHARED" rev-parse HEAD)"
    git -C "$XSDK" remote set-url origin https://github.com/xenosworks/xsdk.git
  else
    git clone -q https://github.com/xenosworks/xsdk.git "$XSDK"
  fi
fi
patches=("$ROOT"/console/xsdk/patches/xsdk-*.patch)
index="$(mktemp -u)"
trap 'rm -f "$index" "$index.lock"' EXIT
with_index() { GIT_INDEX_FILE="$index" git -C "$XSDK" "$@"; }
applied=-1
for ((k = ${#patches[@]}; k >= 0; k--)); do
  with_index read-tree HEAD
  fits=1
  for ((i = 0; i < k; i++)); do
    with_index apply --cached "${patches[i]}" 2>/dev/null || { fits=0; break; }
  done
  if [ "$fits" = 1 ] && with_index diff --quiet; then applied=$k; break; fi
done
revision="$(git -C "$XSDK" rev-parse --short HEAD)"
if [ "$applied" -lt 0 ]; then
  echo "xsdk $revision at $XSDK has changes other than Cuphead360's patches, or one no longer applies to it" >&2; exit 1
fi
for ((i = applied; i < ${#patches[@]}; i++)); do
  git -C "$XSDK" apply "${patches[i]}" || { echo "$(basename "${patches[i]}") no longer applies to xsdk $revision" >&2; exit 1; }
  echo "applied $(basename "${patches[i]}")"
done
make -C "$XSDK" -s -j2 TOOLCHAIN="$TOOLCHAIN" build/libxsdk.a build/host/libxsc.so
