#!/usr/bin/env bash
# 构建 Android 游戏运行时的 native 库：
#   libjre_launcher.so —— JVM 启动器 + EGL 自检（本项目）
#   libpojavexec.so    —— 精简移植的 Amethyst pojavexec（GLFW 桩的 EGL/输入桥，LGPLv3）
# 用法：ANDROID_NDK_HOME=/path/to/ndk ./build-native.sh
# 产物：ObsMCLauncher.Android/GameRuntime/libs/<abi>/*.so（已 gitignore）
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
NDK="${ANDROID_NDK_HOME:-${ANDROID_NDK_ROOT:-}}"
if [ -z "$NDK" ] || [ ! -d "$NDK" ]; then
  for candidate in "/h/android-sdk/ndk/r28/android-ndk-r28" "H:/android-sdk/ndk/r28/android-ndk-r28" "$HOME/Android/Sdk/ndk/28.0.13004108"; do
    if [ -d "$candidate" ]; then NDK="$candidate"; break; fi
  done
fi
if [ -z "$NDK" ] || [ ! -d "$NDK" ]; then
  echo "ANDROID_NDK_HOME is not set and no default NDK was found." >&2
  exit 1
fi

case "$(uname -s)" in
  MINGW*|MSYS*|CYGWIN*) HOST=windows-x86_64 ;;
  Darwin) HOST=darwin-x86_64 ;;
  *) HOST=linux-x86_64 ;;
esac
TOOLCHAIN="$NDK/toolchains/llvm/prebuilt/$HOST/bin"
if [ ! -d "$TOOLCHAIN" ]; then
  echo "NDK toolchain not found: $TOOLCHAIN" >&2
  exit 1
fi

OUT="$HERE/libs"
SRC="$HERE/jni/jre_launcher.c"
EGL_SRC="$HERE/jni/egl_surface.cpp"
PX="$HERE/jni/pojavexec"

build_abi() {
  local abi="$1" cc="$2"
  mkdir -p "$OUT/$abi"

  "$TOOLCHAIN/$cc" \
    -shared -fPIC -O2 -Wall -Wextra -Wno-unused-parameter \
    -DANDROID \
    -Wl,-z,max-page-size=16384 \
    -Wl,-soname,libjre_launcher.so \
    -o "$OUT/$abi/libjre_launcher.so" \
    "$SRC" "$EGL_SRC" \
    -llog -ldl -landroid -lEGL -lGLESv2
  echo "built $OUT/$abi/libjre_launcher.so"

  "$TOOLCHAIN/$cc" \
    -shared -fPIC -O2 -DANDROID -w \
    -I"$PX" -I"$PX/include" \
    -Wl,-z,max-page-size=16384 \
    -Wl,-soname,libpojavexec.so \
    -o "$OUT/$abi/libpojavexec.so" \
    "$PX/bigcoreaffinity.c" \
    "$PX/egl_bridge.c" \
    "$PX/ctxbridges/loader_dlopen.c" \
    "$PX/ctxbridges/gl_bridge.c" \
    "$PX/ctxbridges/osm_bridge.c" \
    "$PX/ctxbridges/egl_loader.c" \
    "$PX/ctxbridges/osmesa_loader.c" \
    "$PX/ctxbridges/swap_interval_no_egl.c" \
    "$PX/environ/environ.c" \
    "$PX/input_bridge_v3.c" \
    "$PX/utils.c" \
    "$PX/stdio_is.c" \
    -llog -ldl -landroid -lEGL -lGLESv2 -lm
  echo "built $OUT/$abi/libpojavexec.so"

  # OpenGL 桥接层：必须先运行 prepare-third-party.sh（依赖其中的 libmobileglues.so）
  if [ ! -s "$OUT/$abi/libmobileglues.so" ]; then
    echo "libmobileglues.so missing for $abi; run prepare-third-party.sh before build-native.sh" >&2
    exit 1
  fi
  "$TOOLCHAIN/$cc" \
    -shared -fPIC -O2 -Wall -Wextra -Wno-unused-parameter \
    -DANDROID \
    -Wl,-z,max-page-size=16384 \
    -Wl,--no-as-needed \
    -Wl,-soname,libobs_gl_bridge.so \
    -o "$OUT/$abi/libobs_gl_bridge.so" \
    "$HERE/jni/gl_tex_sanitize.c" \
    "$OUT/$abi/libmobileglues.so" \
    -llog -ldl
  echo "built $OUT/$abi/libobs_gl_bridge.so"
}

build_abi arm64-v8a aarch64-linux-android24-clang
build_abi x86_64 x86_64-linux-android24-clang
