package net.kdt.pojavlaunch.utils;

/**
 * 仅保留项目需要的 native 声明（符号与 Amethyst/Pojav 的 libpojavexec.so 一致）。
 * 加载 libpojavexec 时它在 JNI_OnLoad 里记录当前 JavaVM（Android/Dalvik 侧），
 * 供后续 JVM 里 GLFW 桩再次加载时识别并建立桥接。
 */
public final class JREUtils {
    static {
        System.loadLibrary("pojavexec");
    }

    private JREUtils() {
    }

    /** 把 SurfaceView 的 Surface 交给原生 egl_bridge（必须在启动 JVM 之前调用）。 */
    public static native void setupBridgeWindow(Object surface);

    public static native void releaseBridgeWindow();

    public static native boolean dlopen(String libPath);

    public static native void setLdLibraryPath(String ldLibraryPath);

    public static native int chdir(String path);
}
