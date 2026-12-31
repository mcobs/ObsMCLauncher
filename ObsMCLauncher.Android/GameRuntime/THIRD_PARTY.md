# Android 游戏运行时第三方组件

这些文件不提交进仓库，由 `prepare-third-party.sh` 按固定提交从 [Amethyst-Android](https://github.com/AngelAuraMC/Amethyst-Android) 下载并解压（`GITHUB_MIRROR` 可指定加速镜像）。

| 组件 | 文件 | 许可 | 来源 / 说明 |
|---|---|---|---|
| 定制 LWJGL 3.3.3（含 GLFW 桩） | `Assets/lwjgl3/3.3.3/*.jar`、`libs/<abi>/liblwjgl*.so`、`libfreetype.so` | BSD-3 | Amethyst 自维护的 LWJGL Android 版；`lwjgl-3.3.3-merged-modules.jar` 含纯 Java 的 GLFW 桩与 `CallbackBridge`。未打包 `libshaderc.so`（体积大，原版 1.20.x 不需要）。 |
| OpenAL Soft（Android） | `libs/<abi>/libopenal.so` | GPLv2（见上游附带的 OPENAL-SOFT_GPL2） | Amethyst `openal-soft-release.aar`；Oboe/AAudio 输出。 |
| MobileGlues | `libs/<abi>/libmobileglues.so` | LGPL-2.1 | Amethyst `MobileGlues-release.aar`；桌面 OpenGL → GLES 3.2 翻译层，作为当前默认渲染后端。 |
| pojavexec（精简移植） | `libs/<abi>/libpojavexec.so`（由 `jni/pojavexec` 编译） | LGPLv3 | 源码在本仓库 `GameRuntime/jni/pojavexec`，相对上游的修改见该目录 `README.md`。 |

运行时需要的 OpenAL / LWJGL natives / MobileGlues 都直接打进 APK 的 `lib/<abi>/`，通过 `-Dorg.lwjgl.librarypath` 与 `-Dorg.lwjgl.opengl.libname=libmobileglues.so` 加载；LWJGL 模块 jar 放在 APK assets，由 `GameActivity` 首次启动时释放到应用内部目录（`files/runtime/lwjgl3/3.3.3`）并加入 JVM classpath。

许可证文本可从上游仓库获取（Amethyst/LICENSE、各 AAR 内的 assets/licenses）；发布前需在应用的「开源许可」页列出来源与许可。
