# pojavexec（精简移植说明）

本目录的 C 源码来自 [Amethyst-Android](https://github.com/AngelAuraMC/Amethyst-Android)（分支 `v3_openjdk`，LGPLv3，见 `LICENSE.amethyst`）的 `app_pojavlauncher/src/main/jni/`，用于让定制 LWJGL3 的 GLFW 桩与 Android Surface/EGL/输入桥衔接。

## 相对上游的修改

- `ctxbridges/loader_dlopen.c`：去掉 `androidnsbypass` 依赖，改为简单的 primary → secondary `dlopen` 回退（不加载 Turnip/私有 Vulkan 驱动）。
- `egl_bridge.c`：移除 `androidnsbypass` 头文件与 Turnip 加载实现（`load_turnip_vulkan` 固定返回 NULL），只保留 EGL/GLES 桥（MobileGlues / 系统 GLES 路径）。
- `input_bridge_v3.c`：移除 `jvm_hooks`（`hookExec`/LWJGL dlopen hook/EMUI 修复）调用；`JNI_OnLoad` 对 `org.lwjgl.glfw.CallbackBridge` 的查找做了失败保护（DVM 的 dex 里没有该桩类时不抛异常，只跳过记录）。
- `utils.c`：移除 `androidnsbypass` 的 escaped-namespace 回退。
- 新增 `include/SDL3/SDL.h` 最小桩（仅为满足 `input_bridge_v3.c` 中 Legacy4J 兼容函数的编译；该函数在本项目不会被调用）。
- 未编入：`awt_bridge.c`、`native_hooks/`、`driver_helper/`、`src/main/jniLibs` 中的 Turnip/unpack200 等（本项目暂不需要 AWT 或 Vulkan/Zink）。

## 许可证

Amethyst-Android 为 LGPLv3；修改后的源码在本目录公开，符合 LGPLv3 对衍生源码的要求。
