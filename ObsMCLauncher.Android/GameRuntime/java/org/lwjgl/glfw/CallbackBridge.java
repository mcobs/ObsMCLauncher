package org.lwjgl.glfw;

import android.content.ClipData;
import android.content.ClipDescription;
import android.content.ClipboardManager;
import android.content.Context;
import android.os.Handler;
import android.os.Looper;
import android.util.Log;

import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.FloatBuffer;
import java.util.ArrayList;

/**
 * Android（Dalvik/ART）侧的输入桥桥接类：负责把触屏/按键事件写入 libpojavexec 的输入队列，
 * 并接收 JVM 侧 GLFW 桩回调（抓取状态变化、剪贴板、DPI）。
 * 类名/包名/方法签名必须与 pojavexec 的 JNI 期望一致（org.lwjgl.glfw.CallbackBridge）。
 * JVM 侧同名的类来自 Assets/lwjgl3 的定制 LWJGL jar，两者分属不同虚拟机，互不冲突。
 */
public class CallbackBridge {
    public static final int CLIPBOARD_COPY = 2000;
    public static final int CLIPBOARD_PASTE = 2001;
    public static final int CLIPBOARD_OPEN = 2002;

    public static final int GLFW_MOUSE_BUTTON_LEFT = 0;
    public static final int GLFW_MOUSE_BUTTON_RIGHT = 1;
    public static final int GLFW_MOUSE_BUTTON_MIDDLE = 2;

    public static final int GLFW_MOD_SHIFT = 0x0001;
    public static final int GLFW_MOD_CONTROL = 0x0002;
    public static final int GLFW_MOD_ALT = 0x0004;
    public static final int GLFW_MOD_SUPER = 0x0008;
    public static final int GLFW_MOD_CAPS_LOCK = 0x0010;
    public static final int GLFW_MOD_NUM_LOCK = 0x0020;

    public static final int GLFW_KEY_CAPS_LOCK = 280;
    public static final int GLFW_KEY_NUM_LOCK = 282;
    public static final int GLFW_KEY_LEFT_SHIFT = 340;
    public static final int GLFW_KEY_LEFT_CONTROL = 341;
    public static final int GLFW_KEY_LEFT_ALT = 342;

    /** 抓取状态变化监听（用于在 GUI 指针模式与第一人称视角模式间切换触控处理）。 */
    public interface GrabListener {
        void onGrabState(boolean grabbing);
    }

    public static volatile int windowWidth, windowHeight;
    public static volatile float mouseX, mouseY, deltaX, deltaY;
    public static volatile boolean holdingAlt, holdingCapslock, holdingCtrl, holdingNumlock, holdingShift;

    public static final ByteBuffer sGamepadButtonBuffer;
    public static final FloatBuffer sGamepadAxisBuffer;

    private static final ArrayList<GrabListener> sGrabListeners = new ArrayList<GrabListener>();
    private static final Handler sMainHandler = new Handler(Looper.getMainLooper());
    private static volatile boolean sGrabbing = false;
    private static Context sContext;

    /** 由 GameActivity 在加载 libpojavexec 之后调用。 */
    public static void init(Context context) {
        sContext = context.getApplicationContext();
    }

    public static void putMouseEventWithCoords(int button, float x, float y) {
        putMouseEventWithCoords(button, true, x, y);
        sMainHandler.postDelayed(new Runnable() {
            @Override
            public void run() {
                // 只松按键，不再调用 sendCursorPos：否则延迟抬起会把光标拉回上一处点击位置，
                // 连续快速点击两个按钮时第二次按下会被旧抬起事件抢位置。
                sendMouseKeycode(button, getCurrentMods(), false);
            }
        }, 220);
    }

    public static void putMouseEventWithCoords(int button, boolean isDown, float x, float y) {
        sendCursorPos(x, y);
        sendMouseKeycode(button, getCurrentMods(), isDown);
    }

    public static void sendCursorPos(float x, float y) {
        mouseX = x;
        mouseY = y;
        nativeSendCursorPos(x, y);
    }

    public static void sendKeycode(int keycode, char keychar, int scancode, int modifiers, boolean isDown) {
        if (keycode != 0) {
            nativeSendKey(keycode, scancode, isDown ? 1 : 0, modifiers);
        }
        if (isDown && !Character.isISOControl(keychar)) {
            nativeSendCharMods(keychar, modifiers);
            nativeSendChar(keychar);
        }
    }

    public static void sendChar(char keychar, int modifiers) {
        nativeSendCharMods(keychar, modifiers);
        nativeSendChar(keychar);
    }

    public static void sendKeyPress(int keyCode, int modifiers, boolean status) {
        sendKeycode(keyCode, '\u0000', 0, modifiers, status);
    }

    public static void sendKeyPress(int keyCode, boolean status) {
        sendKeycode(keyCode, '\u0000', 0, getCurrentMods(), status);
    }

    public static void sendKeyPress(int keyCode) {
        sendKeyPress(keyCode, getCurrentMods(), true);
        sendKeyPress(keyCode, getCurrentMods(), false);
    }

    public static void sendMouseButton(int button, boolean status) {
        sendMouseKeycode(button, getCurrentMods(), status);
    }

    public static void sendMouseKeycode(int button, int modifiers, boolean isDown) {
        nativeSendMouseButton(button, isDown ? 1 : 0, modifiers);
    }

    public static void sendMouseKeycode(int button) {
        sendMouseKeycode(button, getCurrentMods(), true);
        sendMouseKeycode(button, getCurrentMods(), false);
    }

    public static void sendScroll(float xoffset, float yoffset) {
        nativeSendScroll(xoffset, yoffset);
    }

    public static void sendUpdateWindowSize(int w, int h) {
        nativeSendScreenSize(w, h);
    }

    public static boolean isGrabbing() {
        return sGrabbing;
    }

    public static void addGrabListener(GrabListener listener) {
        synchronized (sGrabListeners) {
            listener.onGrabState(sGrabbing);
            sGrabListeners.add(listener);
        }
    }

    public static void removeGrabListener(GrabListener listener) {
        synchronized (sGrabListeners) {
            sGrabListeners.remove(listener);
        }
    }

    public static int getCurrentMods() {
        int mods = 0;
        if (holdingAlt) mods |= GLFW_MOD_ALT;
        if (holdingCapslock) mods |= GLFW_MOD_CAPS_LOCK;
        if (holdingCtrl) mods |= GLFW_MOD_CONTROL;
        if (holdingNumlock) mods |= GLFW_MOD_NUM_LOCK;
        if (holdingShift) mods |= GLFW_MOD_SHIFT;
        return mods;
    }

    public static void setModifiers(int keyCode, boolean isDown) {
        switch (keyCode) {
            case GLFW_KEY_LEFT_SHIFT: holdingShift = isDown; break;
            case GLFW_KEY_LEFT_CONTROL: holdingCtrl = isDown; break;
            case GLFW_KEY_LEFT_ALT: holdingAlt = isDown; break;
            case GLFW_KEY_CAPS_LOCK: holdingCapslock = isDown; break;
            case GLFW_KEY_NUM_LOCK: holdingNumlock = isDown; break;
            default: break;
        }
    }

    // ---- 以下方法由 JVM 侧通过 JNI 调用（方法名/签名需与 pojavexec 保持一致） ----

    @SuppressWarnings("unused")
    public static String accessAndroidClipboard(int type, String copy) {
        Context ctx = sContext;
        if (ctx == null) {
            return null;
        }
        ClipboardManager cm = (ClipboardManager) ctx.getSystemService(Context.CLIPBOARD_SERVICE);
        if (cm == null) {
            return null;
        }
        try {
            switch (type) {
                case CLIPBOARD_COPY:
                    cm.setPrimaryClip(ClipData.newPlainText("ObsMCLauncher", copy == null ? "" : copy));
                    return null;
                case CLIPBOARD_PASTE:
                    if (cm.hasPrimaryClip() && cm.getPrimaryClipDescription() != null
                            && cm.getPrimaryClipDescription().hasMimeType(ClipDescription.MIMETYPE_TEXT_PLAIN)) {
                        ClipData clip = cm.getPrimaryClip();
                        if (clip != null && clip.getItemCount() > 0 && clip.getItemAt(0).getText() != null) {
                            return clip.getItemAt(0).getText().toString();
                        }
                    }
                    return "";
                default:
                    return null;
            }
        } catch (Throwable t) {
            Log.w("CallbackBridge", "clipboard failed", t);
            return null;
        }
    }

    @SuppressWarnings("unused")
    public static boolean notifyLauncher(int type, int... action) {
        return false;
    }

    @SuppressWarnings("unused")
    private static void onDirectInputEnable() {
        Log.i("CallbackBridge", "onDirectInputEnable()");
    }

    @SuppressWarnings("unused")
    private static void onGrabStateChanged(final boolean grabbing) {
        sGrabbing = grabbing;
        sMainHandler.post(new Runnable() {
            @Override
            public void run() {
                synchronized (sGrabListeners) {
                    for (GrabListener listener : sGrabListeners) {
                        listener.onGrabState(grabbing);
                    }
                }
            }
        });
    }

    @SuppressWarnings("unused")
    private static float getAndroidDPI() {
        Context ctx = sContext;
        if (ctx == null) {
            return 1.0f;
        }
        return ctx.getResources().getDisplayMetrics().density;
    }

    // ---- libpojavexec 导出/注册的 native 方法 ----

    public static native void nativeSetUseInputStackQueue(boolean useInputStackQueue);

    private static native boolean nativeSendChar(char codepoint);

    private static native boolean nativeSendCharMods(char codepoint, int mods);

    private static native void nativeSendKey(int key, int scancode, int action, int mods);

    private static native void nativeSendCursorPos(float x, float y);

    private static native void nativeSendMouseButton(int button, int action, int mods);

    private static native void nativeSendScroll(double xoffset, double yoffset);

    private static native void nativeSendScreenSize(int width, int height);

    private static native ByteBuffer nativeCreateGamepadButtonBuffer();

    private static native ByteBuffer nativeCreateGamepadAxisBuffer();

    static {
        System.loadLibrary("pojavexec");
        sGamepadButtonBuffer = nativeCreateGamepadButtonBuffer();
        ByteBuffer axis = nativeCreateGamepadAxisBuffer();
        sGamepadAxisBuffer = axis == null ? null : axis.order(ByteOrder.LITTLE_ENDIAN).asFloatBuffer();
    }
}
