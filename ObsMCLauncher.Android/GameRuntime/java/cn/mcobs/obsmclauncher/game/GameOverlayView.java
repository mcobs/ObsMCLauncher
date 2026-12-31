package cn.mcobs.obsmclauncher.game;

import android.content.Context;
import android.util.Log;
import android.view.MotionEvent;
import android.view.View;

import org.lwjgl.glfw.CallbackBridge;

/**
 * 最简触控叠层（阶段 2.2 的第一版）：
 * - 未抓取（GUI / 菜单）模式：点按 = 左键单击，按住拖动 = 左键拖拽（滑动条/列表）。
 * - 抓取（第一人称）模式：滑动 = 相对鼠标移动（转动视角）。
 * 坐标会从 SurfaceView 像素缩放到 GLFW 窗口坐标（glfwstub.windowWidth/Height）。
 */
public class GameOverlayView extends View implements CallbackBridge.GrabListener {
    private static final String TAG = "ObsOverlay";
    private static final float LOOK_SENSITIVITY = 1.6f;

    private final float mTouchSlop;
    private float mDownX, mDownY;
    private float mLastX, mLastY;
    private boolean mLeftDown = false;

    public GameOverlayView(Context context) {
        super(context);
        mTouchSlop = 8f * context.getResources().getDisplayMetrics().density;
        setFocusable(true);
        setClickable(true);
    }

    @Override
    protected void onAttachedToWindow() {
        super.onAttachedToWindow();
        CallbackBridge.addGrabListener(this);
    }

    @Override
    protected void onDetachedFromWindow() {
        CallbackBridge.removeGrabListener(this);
        super.onDetachedFromWindow();
    }

    @Override
    public void onGrabState(boolean grabbing) {
        Log.i(TAG, "grab state -> " + grabbing);
        if (mLeftDown) {
            CallbackBridge.sendMouseButton(CallbackBridge.GLFW_MOUSE_BUTTON_LEFT, false);
            mLeftDown = false;
        }
    }

    private float scaleX() {
        return CallbackBridge.windowWidth > 0 ? (float) CallbackBridge.windowWidth / Math.max(1, getWidth()) : 1f;
    }

    private float scaleY() {
        return CallbackBridge.windowHeight > 0 ? (float) CallbackBridge.windowHeight / Math.max(1, getHeight()) : 1f;
    }

    @Override
    public boolean onTouchEvent(MotionEvent event) {
        final int action = event.getActionMasked();
        final float x = event.getX();
        final float y = event.getY();
        final float sx = scaleX();
        final float sy = scaleY();

        if (CallbackBridge.isGrabbing()) {
            switch (action) {
                case MotionEvent.ACTION_DOWN:
                    mLastX = x;
                    mLastY = y;
                    return true;
                case MotionEvent.ACTION_MOVE: {
                    float dx = (x - mLastX) * sx * LOOK_SENSITIVITY;
                    float dy = (y - mLastY) * sy * LOOK_SENSITIVITY;
                    mLastX = x;
                    mLastY = y;
                    CallbackBridge.deltaX = dx;
                    CallbackBridge.deltaY = dy;
                    CallbackBridge.mouseX += dx;
                    CallbackBridge.mouseY += dy;
                    CallbackBridge.sendCursorPos(CallbackBridge.mouseX, CallbackBridge.mouseY);
                    return true;
                }
                default:
                    return true;
            }
        }

        switch (action) {
            case MotionEvent.ACTION_DOWN:
                mDownX = x;
                mDownY = y;
                mLeftDown = false;
                CallbackBridge.sendCursorPos(x * sx, y * sy);
                return true;
            case MotionEvent.ACTION_MOVE:
                CallbackBridge.sendCursorPos(x * sx, y * sy);
                if (!mLeftDown) {
                    float ddx = x - mDownX;
                    float ddy = y - mDownY;
                    if (Math.hypot(ddx, ddy) > mTouchSlop) {
                        CallbackBridge.sendMouseButton(CallbackBridge.GLFW_MOUSE_BUTTON_LEFT, true);
                        mLeftDown = true;
                    }
                }
                return true;
            case MotionEvent.ACTION_UP:
                CallbackBridge.sendCursorPos(x * sx, y * sy);
                if (mLeftDown) {
                    CallbackBridge.sendMouseButton(CallbackBridge.GLFW_MOUSE_BUTTON_LEFT, false);
                    mLeftDown = false;
                } else {
                    CallbackBridge.putMouseEventWithCoords(CallbackBridge.GLFW_MOUSE_BUTTON_LEFT, x * sx, y * sy);
                }
                return true;
            case MotionEvent.ACTION_CANCEL:
                if (mLeftDown) {
                    CallbackBridge.sendMouseButton(CallbackBridge.GLFW_MOUSE_BUTTON_LEFT, false);
                    mLeftDown = false;
                }
                return true;
            default:
                return super.onTouchEvent(event);
        }
    }
}
