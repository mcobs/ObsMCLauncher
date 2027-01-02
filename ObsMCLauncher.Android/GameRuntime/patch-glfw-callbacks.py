#!/usr/bin/env python3
"""修补 Amethyst jre_lwjgl3glfw 回调闭包生命周期 bug（LGPLv3 源码补丁，修改源码随仓库公开）。

上游 GLFW.java 中 7 个回调 setter 写成：
    else mField = Type.createSafe(nglfwSetXxx(window, memAddressSafe(cbfun)));
问题：`CallbackI.address()` 每次都会新建一个 libffi 闭包，而静态保活字段 `mField` 被赋成
`createSafe(oldPointer)`（旧指针的包装对象），新建的闭包对象没有任何强引用持有。
游戏运行几十秒触发 GC 后闭包被回收，C 侧 pojav_environ->GLFW_invoke_* 继续调用闭包地址时
Java 端回调已被回收——所有鼠标/键盘/字符回调静默失效（游戏本身不崩溃）。

修补（仅替换 jar 内 org/lwjgl/glfw/GLFW*.class，不引入额外依赖）：
    else { Type cb = Type.create(cbfun); mField = cb; nglfwSetXxx(window, cb.address()); }

本脚本从 pristine 源文件读取并幂等构建，重复执行结果一致。
"""
import os
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile

PATTERN = re.compile(
    r"else\s+(m\w+)\s*=\s*(\w+)\.createSafe\(\s*"
    r"(nglfwSet\w+)\(\s*window\s*,\s*memAddressSafe\(cbfun\)\s*\)\s*\)\s*;"
)

SOURCES = ("GLFW.java", "Callbacks.java", "CallbackBridge.java", "GLFWWindowProperties.java")
NEEDED_JAR = "lwjgl-3.3.3-merged-modules.jar"


def main():
    if len(sys.argv) != 7:
        print(
            "usage: patch-glfw-callbacks.py <src_cache_dir> <assets_jar_dir> "
            "<lwjgl_jar> <jsr305_jar> <javac> <build_dir>",
            file=sys.stderr,
        )
        return 2

    src_cache = sys.argv[1]
    assets_dir = sys.argv[2]
    lwjgl_jar = sys.argv[3]
    jsr305_jar = sys.argv[4]
    javac = sys.argv[5]
    build_dir = sys.argv[6]

    pristine_path = os.path.join(src_cache, "GLFW.java")
    with open(pristine_path, "r", encoding="utf-8") as f:
        pristine = f.read()

    patched, count = PATTERN.subn(
        lambda m: "else { " + m.group(2) + " cb = " + m.group(2)
        + ".create(cbfun); " + m.group(1) + " = cb; " + m.group(3) + "(window, cb.address()); }",
        pristine,
    )
    if count != 7:
        raise RuntimeError(
            f"expected 7 GLFW callback setter patterns, matched {count}; upstream GLFW.java changed?"
        )

    src_pkg_dir = os.path.join(build_dir, "src", "org", "lwjgl", "glfw")
    classes_dir = os.path.join(build_dir, "classes")
    if os.path.isdir(os.path.join(build_dir, "src")):
        shutil.rmtree(os.path.join(build_dir, "src"))
    if os.path.isdir(classes_dir):
        shutil.rmtree(classes_dir)
    os.makedirs(src_pkg_dir, exist_ok=True)
    os.makedirs(classes_dir, exist_ok=True)

    for name in SOURCES:
        content = patched if name == "GLFW.java" else open(
            os.path.join(src_cache, name), "r", encoding="utf-8"
        ).read()
        with open(os.path.join(src_pkg_dir, name), "w", encoding="utf-8", newline="\n") as out:
            out.write(content)

    cp_entries = [os.path.join(assets_dir, NEEDED_JAR), lwjgl_jar, jsr305_jar]
    classpath = os.pathsep.join(cp_entries)
    java_files = [os.path.join(src_pkg_dir, n) for n in SOURCES]
    cmd = [
        javac, "--release", "17", "-encoding", "UTF-8",
        "-cp", classpath, "-d", classes_dir,
    ] + java_files
    subprocess.run(cmd, check=True)

    merged_jar = os.path.join(assets_dir, NEEDED_JAR)
    replacements = {}
    pkg_classes = os.path.join(classes_dir, "org", "lwjgl", "glfw")
    for root, _, files in os.walk(pkg_classes):
        for fn in files:
            # 只替换 GLFW*.class（GLFW 内部类），保留其它原有类与 Android ArrayMap 桩
            if fn.startswith("GLFW") and fn.endswith(".class"):
                full = os.path.join(root, fn)
                rel = "org/lwjgl/glfw/" + os.path.relpath(full, pkg_classes).replace(os.sep, "/")
                with open(full, "rb") as f:
                    replacements[rel] = f.read()

    tmp_fd, tmp_jar = tempfile.mkstemp(suffix=".jar", dir=os.path.dirname(os.path.abspath(merged_jar)))
    os.close(tmp_fd)
    try:
        with zipfile.ZipFile(merged_jar, "r") as zin, zipfile.ZipFile(tmp_jar, "w", zipfile.ZIP_DEFLATED) as zout:
            for info in zin.infolist():
                data = replacements.pop(info.filename, None)
                if data is None:
                    data = zin.read(info.filename)
                zout.writestr(info.filename, data)
            for name, data in replacements.items():
                zout.writestr(name, data)
        shutil.move(tmp_jar, merged_jar)
    finally:
        if os.path.exists(tmp_jar):
            os.remove(tmp_jar)

    print(f"patched GLFW callback closure references in {merged_jar} ({count} setters)")


if __name__ == "__main__":
    sys.exit(main() or 0)
