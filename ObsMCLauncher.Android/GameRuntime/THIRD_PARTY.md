# Android 游戏运行时第三方组件

这些文件不提交进仓库，由 `prepare-third-party.sh` 按固定提交从 [Amethyst-Android](https://github.com/AngelAuraMC/Amethyst-Android) 下载并解压（`GITHUB_MIRROR` 可指定加速镜像）。

| 组件 | 文件 | 许可 | 来源 / 说明 |
|---|---|---|---|
| 定制 LWJGL 3.3.3（含 GLFW 桩） | `Assets/lwjgl3/3.3.3/*.jar`、`libs/<abi>/liblwjgl*.so`、`libfreetype.so` | BSD-3 | Amethyst 自维护的 LWJGL Android 版；`lwjgl-3.3.3-merged-modules.jar` 含纯 Java 的 GLFW 桩与 `CallbackBridge`；构建期由 `patch-glfw-callbacks.py` 修补回调闭包保活（见文末说明）。未打包 `libshaderc.so`（体积大，原版 1.20.x 不需要）。 |
| OpenAL Soft（Android） | `libs/<abi>/libopenal.so` | GPLv2（见上游附带的 OPENAL-SOFT_GPL2） | Amethyst `openal-soft-release.aar`；Oboe/AAudio 输出。 |
| MobileGlues | `libs/<abi>/libmobileglues.so` | LGPL-2.1 | Amethyst `MobileGlues-release.aar`；桌面 OpenGL → GLES 3.2 翻译层，作为当前默认渲染后端。 |
| pojavexec（精简移植） | `libs/<abi>/libpojavexec.so`（由 `jni/pojavexec` 编译） | LGPLv3 | 源码在本仓库 `GameRuntime/jni/pojavexec`，相对上游的修改见该目录 `README.md`。 |

运行时需要的 OpenAL / LWJGL natives / MobileGlues 都直接打进 APK 的 `lib/<abi>/`，通过 `-Dorg.lwjgl.librarypath` 加载 native 库；EGL 桥（`POJAVEXEC_EGL`）加载 `libmobileglues.so`，LWJGL 的 OpenGL 入口（`-Dorg.lwjgl.opengl.libname`）指向薄桥接库 **`libobs_gl_bridge.so`**（源码 `GameRuntime/jni/gl_tex_sanitize.c`）：经 `DT_NEEDED` 转发其它 GL 符号给 MobileGlues，仅包装 `glTexImage2D`/`glTexImage3D`，在空纹理分配且驱动未绑 PBO 时清零真实驱动的 `GL_UNPACK_*` 状态（修复 MobileGlues 把非零 `UNPACK_*` 写回驱动后 `prepareImage(NULL)` 触发模拟器编码器 `memmove(NULL+skip)` SIGSEGV）；LWJGL 模块 jar 放在 APK assets，由 `GameActivity` 首次启动时释放到应用内部目录（`files/runtime/lwjgl3/3.3.3`）并加入 JVM classpath。

许可证文本可从上游仓库获取（Amethyst/LICENSE、各 AAR 内的 assets/licenses）；发布前需在应用的「开源许可」页列出来源与许可。

### LWJGL GLFW 桩的回调闭包生命周期补丁（构建期自动应用）

上游 `jre_lwjgl3glfw` 的 `GLFW.java`（来自与上面 LWJGL 相同的 Amethyst 固定提交，LGPLv3）在 7 个 `glfwSet*Callback` setter 里用 `Type.createSafe(nglfwSetX(window, memAddressSafe(cbfun)))` 给静态字段赋了**旧回调指针**的包装对象，而真正新建的 `Callback` 闭包对象无人持有强引用——游戏运行一段时间触发 GC 后闭包被回收，MC 所有鼠标/键盘/字符回调静默失效。

`prepare-third-party.sh` 在下载 jar 后会额外从同一固定提交拉取 4 个 `org.lwjgl.glfw` 源文件到 `GameRuntime/.cache/third-party/glfw-src/`，运行本仓库公开的 **`patch-glfw-callbacks.py`** 把这 7 处改为 `Type cb = Type.create(cbfun); mField = cb; nglfwSetX(window, cb.address());`（既保留强引用又不改变回调调用路径），用 `javac --release 17` 编译后替换 `Assets/lwjgl3/3.3.3/lwjgl-3.3.3-merged-modules.jar` 内的 `org/lwjgl/glfw/GLFW*.class`。修改后的完整源码缓存于 `.cache/.../glfw-patch-build/src/`（由补丁脚本生成），满足 LGPLv3 对衍生修改源码可获取的要求。本地/CI 构建需有 JDK 17+ 的 `javac`（`JAVA_HOME`/`JAVAC` 环境变量可指定）与 `python3`/`python`。

**构建顺序**：`build-native.sh` 现在编译 3 个 `.so`（含桥接库 `libobs_gl_bridge.so`，链接 `libmobileglues.so`），因此必须先运行 `prepare-third-party.sh` 再运行 `build-native.sh`，最后构建 APK。OpenGL 入口 `-Dorg.lwjgl.opengl.libname=libobs_gl_bridge.so`（由 `AndroidGameLauncher` 自动注入），EGL 桥 `POJAVEXEC_EGL` 仍为 `libmobileglues.so`。
