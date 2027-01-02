#!/usr/bin/env bash
# 准备 Android 游戏运行时的第三方二进制（LWJGL 3.3.3 Android 定制版、OpenAL Soft、MobileGlues）：
#   - LWJGL 模块 jar -> ObsMCLauncher.Android/Assets/lwjgl3/3.3.3/（APK assets，运行时由 GameActivity 释放到内部目录）
#   - 各 ABI 的 .so -> ObsMCLauncher.Android/GameRuntime/libs/<abi>/
# 产物均已 gitignore；来源固定到 Amethyst-Android 的一个提交，可通过 GITHUB_MIRROR 指定加速镜像。
# 用法：./prepare-third-party.sh          （直连 GitHub）
#       GITHUB_MIRROR=https://gh-proxy.com/ ./prepare-third-party.sh
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ANDROID_DIR="$(cd "$HERE/.." && pwd)"
AMETHYST_COMMIT="b0c24f8b7646aeda6dba23bdbb1c71d778ef904f"
BASE="https://raw.githubusercontent.com/AngelAuraMC/Amethyst-Android/${AMETHYST_COMMIT}"
MIRROR="${GITHUB_MIRROR:-}"
CACHE="$HERE/.cache/third-party"

mkdir -p "$CACHE/jars"

fetch() {
  local url="$1" out="$2"
  if [ -s "$out" ]; then
    return 0
  fi
  mkdir -p "$(dirname "$out")"
  echo "fetch $(basename "$out")"
  curl -fsSL --retry 3 --retry-delay 1 -m 600 -o "$out.part" "$url"
  mv "$out.part" "$out"
}

for aar in lwjgl-3.3.3-natives-release.aar openal-soft-release.aar MobileGlues-release.aar; do
  fetch "${MIRROR}${BASE}/app_pojavlauncher/libs/${aar}" "$CACHE/${aar}"
done

LWJGL_JARS="jsr305.jar lwjgl-3.3.3-merged-modules.jar lwjgl-freetype.jar lwjgl.jar lwjgl-nanovg.jar lwjgl-openal.jar lwjgl-stb.jar lwjgl-tinyfd.jar lwjgl-vma.jar"
ASSETS_DIR="$ANDROID_DIR/Assets/lwjgl3/3.3.3"
mkdir -p "$ASSETS_DIR"
for jar in $LWJGL_JARS; do
  fetch "${MIRROR}${BASE}/app_pojavlauncher/src/main/assets/components/lwjgl3/3.3.3/${jar}" "$CACHE/jars/${jar}"
  cp "$CACHE/jars/${jar}" "$ASSETS_DIR/${jar}"
done

# 修复上游 GLFW 回调闭包未强引用保活导致 GC 后输入静默失效的问题（详见 patch-glfw-callbacks.py）
GLFW_SRC_BASE="${MIRROR}https://raw.githubusercontent.com/AngelAuraMC/Amethyst-Android/${AMETHYST_COMMIT}/jre_lwjgl3glfw/lwjgl-3.3.3/src/main/java/org/lwjgl/glfw"
GLFW_SRC_CACHE="$CACHE/glfw-src"
mkdir -p "$GLFW_SRC_CACHE"
for f in GLFW.java Callbacks.java CallbackBridge.java GLFWWindowProperties.java; do
  fetch "${GLFW_SRC_BASE}/${f}" "$GLFW_SRC_CACHE/${f}"
done

JAVAC_BIN="${JAVAC:-}"
if [ -z "$JAVAC_BIN" ] && [ -n "${JAVA_HOME:-}" ] && [ -x "$JAVA_HOME/bin/javac" ]; then
  JAVAC_BIN="$JAVA_HOME/bin/javac"
fi
if [ -z "$JAVAC_BIN" ] && command -v javac >/dev/null 2>&1; then
  JAVAC_BIN="$(command -v javac)"
fi
if [ -z "$JAVAC_BIN" ]; then
  for c in "/c/Program Files/Java/jdk-21/bin/javac.exe" "/c/Program Files/Java/jdk-17/bin/javac.exe" \
           "C:/Program Files/Java/jdk-21/bin/javac.exe" "C:/Program Files/Java/jdk-17/bin/javac.exe"; do
    if [ -x "$c" ]; then JAVAC_BIN="$c"; break; fi
  done
fi
if [ -z "$JAVAC_BIN" ]; then
  echo "javac not found (required for GLFW callback patch); set JAVA_HOME or JAVAC" >&2
  exit 1
fi
PY_BIN="$(command -v python3 || command -v python)"
"$PY_BIN" "$HERE/patch-glfw-callbacks.py" "$GLFW_SRC_CACHE" "$ASSETS_DIR" \
  "$ASSETS_DIR/lwjgl.jar" "$ASSETS_DIR/jsr305.jar" "$JAVAC_BIN" "$CACHE/glfw-patch-build"

for abi in arm64-v8a x86_64; do
  LIBS_DIR="$HERE/libs/$abi"
  mkdir -p "$LIBS_DIR"
  unzip -j -o -q "$CACHE/lwjgl-3.3.3-natives-release.aar" "assets/components/lwjgl-3.3.3-natives/${abi}/*.so" -d "$LIBS_DIR"
  rm -f "$LIBS_DIR/libshaderc.so"
  unzip -j -o -q "$CACHE/openal-soft-release.aar" "jni/${abi}/libopenal.so" -d "$LIBS_DIR"
  unzip -j -o -q "$CACHE/MobileGlues-release.aar" "jni/${abi}/libmobileglues.so" -d "$LIBS_DIR"
done

echo "third-party runtime files are ready."
