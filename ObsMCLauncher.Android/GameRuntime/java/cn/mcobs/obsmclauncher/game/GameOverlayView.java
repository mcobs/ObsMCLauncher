package cn.mcobs.obsmclauncher.game;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.graphics.RectF;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.text.InputType;
import android.util.Log;
import android.view.Gravity;
import android.view.KeyEvent;
import android.view.MotionEvent;
import android.view.View;
import android.view.ViewGroup;
import android.view.inputmethod.BaseInputConnection;
import android.view.inputmethod.EditorInfo;
import android.view.inputmethod.InputConnection;
import android.view.inputmethod.InputMethodManager;
import android.widget.EditText;

import org.json.JSONObject;
import org.lwjgl.glfw.CallbackBridge;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.Iterator;
import java.util.List;
import java.util.Map;

/**
 * 触控叠层（阶段 2.2-B 完整版）：
 * 抓取（第一人称）模式：左侧虚拟摇杆（WASD 八向）、右侧相对滑动视角、跳跃/攻击/放置/潜行切换/疾跑切换、
 * ESC/背包/丢弃/聊天/F3/F5 顶栏与 1-9 快捷栏、软键盘开关。
 * GUI（未抓取）模式：单指点按=左键、拖动=左键拖拽、长按或双指轻点=右键、双指上下滑=滚轮，顶部右键/滚轮/ESC/键盘工具条。
 * 软键盘通过 1x1 的 EditText + 自定义 InputConnection 将 commitText/合成文本差量送入 GLFW 字符回调，
 * 退格/回车映射为 GLFW 按键；同时支持外接键盘与鼠标滚轮。
 * 配置从内部目录 files/OMCL/android/touch-layout.json 读取（不存在则写入默认配置），支持灵敏度、按钮缩放、透明度与按键位置覆盖。
 */
public class GameOverlayView extends View implements CallbackBridge.GrabListener {
    private static final String TAG = "ObsOverlay";
    private static final String DEFAULT_CONFIG_DIR = "OMCL/android";
    private static final String DEFAULT_CONFIG_FILE = "touch-layout.json";

    private static final int ROLE_NONE = 0;
    private static final int ROLE_JOYSTICK = 1;
    private static final int ROLE_LOOK = 2;
    private static final int ROLE_BUTTON = 3;
    private static final int ROLE_GUI = 4;

    private static final int KIND_KEY = 1;       // 按住保持、松开抬起（带最小按住时长）
    private static final int KIND_MOUSE = 2;     // 鼠标键按住/松开（抬起最小间隔 220ms）
    private static final int KIND_ACTION = 3;    // 点按动作（在抬起时触发）

    // GLFW 按键常量
    private static final int KEY_SPACE = 32;
    private static final int KEY_SLASH = 47;
    private static final int KEY_A = 65;
    private static final int KEY_D = 68;
    private static final int KEY_E = 69;
    private static final int KEY_Q = 81;
    private static final int KEY_S = 83;
    private static final int KEY_T = 84;
    private static final int KEY_W = 87;
    private static final int KEY_ESCAPE = 256;
    private static final int KEY_ENTER = 257;
    private static final int KEY_TAB = 258;
    private static final int KEY_BACKSPACE = 259;
    private static final int KEY_DELETE = 261;
    private static final int KEY_RIGHT = 262;
    private static final int KEY_LEFT = 263;
    private static final int KEY_DOWN = 264;
    private static final int KEY_UP = 265;
    private static final int KEY_F1 = 290;
    private static final int KEY_F3 = 292;
    private static final int KEY_F5 = 294;
    private static final int KEY_LEFT_SHIFT = 340;
    private static final int KEY_LEFT_CONTROL = 341;

    private final Handler mHandler = new Handler(Looper.getMainLooper());
    private final float mTouchSlop;

    private TouchConfig mConfig;
    private final List<Btn> mGameButtons = new ArrayList<Btn>();
    private final List<Btn> mGuiButtons = new ArrayList<Btn>();
    private final Map<String, Btn> mButtonsById = new HashMap<String, Btn>();

    private final Paint mFillPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint mStrokePaint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint mTextPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final RectF mRectTmp = new RectF();

    // 多指追踪
    private static final class TouchState {
        int role = ROLE_NONE;
        Btn btn;
        float downX, downY, lastX, lastY;
        boolean draggingLeft;
        boolean consumed;
    }
    private final Map<Integer, TouchState> mPointers = new HashMap<Integer, TouchState>();

    // 摇杆
    private int mJoyPointer = -1;
    private float mJoyKnobX, mJoyKnobY, mJoyRadiusPx;
    private final boolean[] mJoyHeld = new boolean[4]; // W, A, S, D

    // 切换态按钮
    private boolean mSneakToggled;
    private boolean mSprintToggled;

    // GUI 指针与手势状态
    private float mGuiViewX, mGuiViewY;
    private int mGuiPrimaryId = -1;
    private long mTwoFingerDownTime = -1;
    private float mTwoFingerLastAvgY;
    private float mTwoFingerAccumY;
    private boolean mTwoFingerScrolled;
    private Runnable mLongPressRunnable;

    // 延迟松键队列：按 key/mouse token 去重，防止快速连点旧定时器松开新按下的键
    private final Map<String, Runnable> mPendingReleases = new HashMap<String, Runnable>();

    // 软键盘辅助输入框（自绘 2x2px 透明 View，不占可见区域）
    private ImeEditText mImeEdit;
    private boolean mSoftKeyboardOpen;

    public GameOverlayView(Context context) {
        super(context);
        mTouchSlop = 8f * context.getResources().getDisplayMetrics().density;
        setFocusable(true);
        setClickable(true);
        setFocusableInTouchMode(true);
        mStrokePaint.setStyle(Paint.Style.STROKE);
        mStrokePaint.setStrokeWidth(2f);
        mTextPaint.setTextAlign(Paint.Align.CENTER);
        mTextPaint.setColor(Color.argb(240, 245, 247, 250));
        mTextPaint.setFakeBoldText(true);

        mConfig = TouchConfig.load(context);
        buildButtons();
    }

    @Override
    protected void onAttachedToWindow() {
        super.onAttachedToWindow();
        CallbackBridge.addGrabListener(this);
        // 延后到 addView 遍历结束之后挂载 IME EditText，避免在父容器 attach 回调里重入 addView
        new Handler(Looper.getMainLooper()).post(new Runnable() {
            @Override
            public void run() {
                if (mImeEdit == null && getParent() instanceof ViewGroup) {
                    try {
                        mImeEdit = new ImeEditText(getContext(), GameOverlayView.this);
                        ViewGroup parent = (ViewGroup) getParent();
                        android.widget.FrameLayout.LayoutParams lp = new android.widget.FrameLayout.LayoutParams(2, 2, Gravity.TOP | Gravity.LEFT);
                        parent.addView(mImeEdit, lp);
                    } catch (Throwable t) {
                        Log.w(TAG, "attach IME input view failed", t);
                    }
                }
            }
        });
    }

    @Override
    protected void onDetachedFromWindow() {
        CallbackBridge.removeGrabListener(this);
        hideSoftKeyboard();
        releaseAllHeldInputs();
        mHandler.removeCallbacksAndMessages(null);
        mPendingReleases.clear();
        final ImeEditText edit = mImeEdit;
        mImeEdit = null;
        new Handler(Looper.getMainLooper()).post(new Runnable() {
            @Override
            public void run() {
                try {
                    if (edit != null && edit.getParent() instanceof ViewGroup) {
                        ((ViewGroup) edit.getParent()).removeView(edit);
                    }
                } catch (Throwable ignored) {
                }
            }
        });
        super.onDetachedFromWindow();
    }

    @Override
    public void onGrabState(boolean grabbing) {
        Log.i(TAG, "grab state -> " + grabbing);
        post(new Runnable() {
            @Override
            public void run() {
                releaseAllHeldInputs();
                if (CallbackBridge.isGrabbing() && isSoftKeyboardShowing()) {
                    hideSoftKeyboard();
                }
                invalidate();
            }
        });
    }

    public boolean isSoftKeyboardShowing() {
        if (!mSoftKeyboardOpen || mImeEdit == null) {
            return false;
        }
        // 结合真实窗口底部 inset 判断，避免 mSoftKeyboardOpen 标志为真但输入法面板实际没显示时卡在错误 toggle 分支
        android.view.WindowInsets insets = getRootWindowInsets();
        if (insets != null) {
            return insets.getSystemWindowInsetBottom() > getHeight() * 0.12f;
        }
        return mImeEdit.hasFocus();
    }

    public void hideSoftKeyboard() {
        mSoftKeyboardOpen = false;
        try {
            if (mImeEdit != null) {
                InputMethodManager imm = (InputMethodManager) getContext().getSystemService(Context.INPUT_METHOD_SERVICE);
                if (imm != null) {
                    imm.hideSoftInputFromWindow(mImeEdit.getWindowToken(), 0);
                }
                mImeEdit.clearFocus();
            }
            requestFocus();
        } catch (Throwable t) {
            Log.w(TAG, "hideSoftKeyboard failed", t);
        }
    }

    public void toggleSoftKeyboard() {
        if (isSoftKeyboardShowing()) {
            hideSoftKeyboard();
        } else {
            showSoftKeyboard();
        }
    }

    private void showSoftKeyboard() {
        if (mImeEdit == null) {
            return;
        }
        try {
            mImeEdit.setText("");
            mImeEdit.mComposing = "";
            mImeEdit.setVisibility(VISIBLE);
            mImeEdit.requestFocus();
            mSoftKeyboardOpen = true;
            InputMethodManager imm = (InputMethodManager) getContext().getSystemService(Context.INPUT_METHOD_SERVICE);
            if (imm != null) {
                // 用户显式点击「聊天/键盘」按钮触发，用 SHOW_FORCED 保证外接/虚拟硬键盘环境下也能弹出软键盘
                imm.showSoftInput(mImeEdit, InputMethodManager.SHOW_FORCED);
            }
        } catch (Throwable t) {
            Log.w(TAG, "showSoftKeyboard failed", t);
        }
    }

    // ======================= 坐标与绘制 =======================

    private float scaleX() {
        return CallbackBridge.windowWidth > 0 ? (float) CallbackBridge.windowWidth / Math.max(1, getWidth()) : 1f;
    }

    private float scaleY() {
        return CallbackBridge.windowHeight > 0 ? (float) CallbackBridge.windowHeight / Math.max(1, getHeight()) : 1f;
    }

    private void buttonRect(Btn b, RectF out) {
        int w = Math.max(1, getWidth());
        int h = Math.max(1, getHeight());
        float cx = b.cx * w;
        float cy = b.cy * h;
        float hw = b.hx * w * mConfig.buttonScale * b.extraScale;
        float hh = b.hy * h * mConfig.buttonScale * b.extraScale;
        out.set(cx - hw, cy - hh, cx + hw, cy + hh);
    }

    private Btn findButtonAt(List<Btn> list, float x, float y) {
        for (int i = list.size() - 1; i >= 0; i--) {
            Btn b = list.get(i);
            buttonRect(b, mRectTmp);
            // 稍微放大触摸热区，降低小屏误触
            float padX = mRectTmp.width() * 0.12f;
            float padY = mRectTmp.height() * 0.12f;
            if (x >= mRectTmp.left - padX && x <= mRectTmp.right + padX
                    && y >= mRectTmp.top - padY && y <= mRectTmp.bottom + padY) {
                return b;
            }
        }
        return null;
    }

    private float joyCenterX() {
        return getWidth() * (mConfig.preset.equals("tablet") ? 0.16f : 0.135f);
    }

    private float joyCenterY() {
        return getHeight() * 0.72f;
    }

    private float joyBaseRadius() {
        return Math.min(getWidth(), getHeight()) * (mConfig.preset.equals("tablet") ? 0.145f : 0.155f) * mConfig.buttonScale;
    }

    @Override
    protected void onDraw(Canvas canvas) {
        super.onDraw(canvas);
        int minDim = Math.max(1, Math.min(getWidth(), getHeight()));
        int baseAlpha = (int) (Math.max(0.2f, Math.min(0.85f, mConfig.opacity)) * 255f);
        mTextPaint.setTextSize(Math.max(14f, minDim * 0.024f * mConfig.buttonScale));

        if (CallbackBridge.isGrabbing()) {
            drawJoystick(canvas);
            for (Btn b : mGameButtons) {
                drawButton(canvas, b);
            }
        } else {
            for (Btn b : mGuiButtons) {
                drawButton(canvas, b);
            }
        }
    }

    private void drawJoystick(Canvas canvas) {
        float cx = joyCenterX();
        float cy = joyCenterY();
        float r = joyBaseRadius();
        mJoyRadiusPx = r;
        if (mJoyPointer == -1) {
            mJoyKnobX = cx;
            mJoyKnobY = cy;
        }
        mFillPaint.setColor(Color.argb(55, 20, 26, 32));
        canvas.drawCircle(cx, cy, r, mFillPaint);
        mStrokePaint.setColor(Color.argb(120, 200, 220, 210));
        mStrokePaint.setStrokeWidth(2.5f);
        canvas.drawCircle(cx, cy, r, mStrokePaint);

        mTextPaint.setTextSize(Math.max(13f, r * 0.2f));
        mTextPaint.setColor(Color.argb(170, 220, 230, 225));
        canvas.drawText("W", cx, cy - r * 0.58f, mTextPaint);
        canvas.drawText("S", cx, cy + r * 0.72f, mTextPaint);
        canvas.drawText("A", cx - r * 0.66f, cy + mTextPaint.getTextSize() * 0.35f, mTextPaint);
        canvas.drawText("D", cx + r * 0.66f, cy + mTextPaint.getTextSize() * 0.35f, mTextPaint);

        mFillPaint.setColor(Color.argb(165, 31, 163, 107));
        canvas.drawCircle(mJoyKnobX, mJoyKnobY, r * 0.38f, mFillPaint);
        mStrokePaint.setColor(Color.argb(210, 180, 245, 210));
        canvas.drawCircle(mJoyKnobX, mJoyKnobY, r * 0.38f, mStrokePaint);
        mTextPaint.setTextSize(Math.max(14f, Math.min(getWidth(), getHeight()) * 0.024f * mConfig.buttonScale));
        mTextPaint.setColor(Color.argb(240, 245, 247, 250));
    }

    private void drawButton(Canvas canvas, Btn b) {
        buttonRect(b, mRectTmp);
        boolean active = b.pressed || b.toggledOn;
        int baseAlpha = (int) (Math.max(0.2f, Math.min(0.85f, mConfig.opacity)) * 255f);
        if (active) {
            mFillPaint.setColor(Color.argb(190, 31, 163, 107));
        } else {
            mFillPaint.setColor(Color.argb(baseAlpha, 22, 28, 36));
        }
        float radius = Math.min(mRectTmp.width(), mRectTmp.height()) * 0.26f;
        canvas.drawRoundRect(mRectTmp, radius, radius, mFillPaint);
        mStrokePaint.setColor(active ? Color.argb(230, 150, 240, 190) : Color.argb(135, 210, 220, 230));
        mStrokePaint.setStrokeWidth(2f);
        canvas.drawRoundRect(mRectTmp, radius, radius, mStrokePaint);

        Paint paint = mTextPaint;
        float savedSize = paint.getTextSize();
        // 紧凑标签在较小按钮上自动缩字号，避免超出边框
        float targetW = mRectTmp.width() * 0.86f;
        paint.setTextSize(savedSize * Math.min(1f, targetW / Math.max(1f, paint.measureText(b.label))));
        float baseline = mRectTmp.centerY() - (paint.ascent() + paint.descent()) * 0.5f;
        paint.setColor(Color.argb(240, 245, 247, 250));
        canvas.drawText(b.label, mRectTmp.centerX(), baseline, paint);
        paint.setTextSize(savedSize);
    }

    // ======================= 按钮定义与配置 =======================

    private static final class Btn {
        final String id;
        final String label;
        final int kind;
        final int code;
        float cx, cy, hx, hy;
        float extraScale = 1f;
        boolean pressed;
        boolean toggledOn;
        int activePointers;
        long lastPressTime;

        Btn(String id, String label, int kind, int code, float cx, float cy, float hx, float hy) {
            this.id = id;
            this.label = label;
            this.kind = kind;
            this.code = code;
            this.cx = cx;
            this.cy = cy;
            this.hx = hx;
            this.hy = hy;
        }
    }

    private static final class TouchConfig {
        float sensitivity = 1.5f;
        float buttonScale = 1.0f;
        float opacity = 0.52f;
        boolean invertY = false;
        String preset = "phone";
        final Map<String, float[]> overrides = new HashMap<String, float[]>();

        static TouchConfig load(Context context) {
            TouchConfig cfg = new TouchConfig();
            File dir = new File(context.getFilesDir(), DEFAULT_CONFIG_DIR);
            File file = new File(dir, DEFAULT_CONFIG_FILE);
            try {
                if (file.isFile()) {
                    byte[] data = new byte[(int) file.length()];
                    FileInputStream in = new FileInputStream(file);
                    int off = 0, n;
                    while (off < data.length && (n = in.read(data, off, data.length - off)) > 0) off += n;
                    in.close();
                    JSONObject obj = new JSONObject(new String(data, StandardCharsets.UTF_8));
                    cfg.preset = obj.optString("preset", "phone");
                    if (!cfg.preset.equals("tablet")) cfg.preset = "phone";
                    cfg.sensitivity = (float) obj.optDouble("sensitivity", cfg.sensitivity);
                    cfg.buttonScale = (float) obj.optDouble("buttonScale", cfg.preset.equals("tablet") ? 1.18f : 1.0f);
                    cfg.opacity = (float) obj.optDouble("opacity", cfg.opacity);
                    cfg.invertY = obj.optBoolean("invertY", false);
                    JSONObject buttons = obj.optJSONObject("buttons");
                    if (buttons != null) {
                        Iterator<String> keys = buttons.keys();
                        while (keys.hasNext()) {
                            String key = keys.next();
                            org.json.JSONArray arr = buttons.optJSONArray(key);
                            if (arr != null && arr.length() >= 2) {
                                float x = (float) arr.optDouble(0, -1);
                                float y = (float) arr.optDouble(1, -1);
                                float s = arr.length() >= 3 ? (float) arr.optDouble(2, 1.0) : 1.0f;
                                if (x >= 0.02 && x <= 0.98 && y >= 0.02 && y <= 0.98 && s > 0.4 && s < 2.5) {
                                    cfg.overrides.put(key, new float[]{x, y, s});
                                }
                            }
                        }
                    }
                } else {
                    dir.mkdirs();
                    JSONObject def = new JSONObject();
                    def.put("preset", "phone");
                    def.put("sensitivity", cfg.sensitivity);
                    def.put("buttonScale", cfg.buttonScale);
                    def.put("opacity", cfg.opacity);
                    def.put("invertY", false);
                    def.put("buttons", new JSONObject());
                    FileOutputStream out = new FileOutputStream(file);
                    out.write(def.toString(2).getBytes(StandardCharsets.UTF_8));
                    out.close();
                }
            } catch (Throwable t) {
                Log.w(TAG, "load touch config failed, using defaults", t);
            }
            return cfg;
        }
    }

    private void buildButtons() {
        mGameButtons.clear();
        mGuiButtons.clear();
        mButtonsById.clear();

        // 第一人称顶栏
        addGame("esc", "ESC", KIND_KEY, KEY_ESCAPE, 0.036f, 0.052f, 0.027f, 0.031f);
        addGame("inv", "背包", KIND_KEY, KEY_E, 0.103f, 0.052f, 0.031f, 0.031f);
        addGame("drop", "丢弃", KIND_KEY, KEY_Q, 0.17f, 0.052f, 0.031f, 0.031f);
        addGame("chat", "聊天", KIND_ACTION, 0, 0.24f, 0.052f, 0.036f, 0.031f);
        addGame("f5", "F5", KIND_KEY, KEY_F5, 0.31f, 0.052f, 0.026f, 0.031f);
        addGame("f3", "F3", KIND_KEY, KEY_F3, 0.37f, 0.052f, 0.026f, 0.031f);
        addGame("kbd", "键盘", KIND_ACTION, 0, 0.954f, 0.052f, 0.035f, 0.031f);

        // 快捷栏 1-9 小键：放在 MC 原生快捷栏正上方一排，避开右上角教程气泡与左侧 F3 文本
        for (int i = 1; i <= 9; i++) {
            float cx = 0.34f + (i - 1) * 0.04f;
            addGame("hotbar" + i, String.valueOf(i), KIND_KEY, 48 + i, cx, 0.885f, 0.0155f, 0.026f);
        }

        // 右侧动作键
        addGame("attack", "攻击", KIND_MOUSE, CallbackBridge.GLFW_MOUSE_BUTTON_LEFT, 0.69f, 0.73f, 0.044f, 0.07f);
        addGame("use", "放置", KIND_MOUSE, CallbackBridge.GLFW_MOUSE_BUTTON_RIGHT, 0.83f, 0.67f, 0.044f, 0.07f);
        addGame("jump", "跳", KIND_KEY, KEY_SPACE, 0.92f, 0.80f, 0.046f, 0.075f);
        addGame("sneak", "潜行", KIND_ACTION, KEY_LEFT_SHIFT, 0.80f, 0.86f, 0.036f, 0.052f);
        addGame("sprint", "疾跑", KIND_ACTION, KEY_LEFT_CONTROL, 0.91f, 0.935f, 0.036f, 0.048f);

        // GUI 顶部偏下工具条（y=0.15H，避开顶部标签页与右上角 MC 教程气泡）
        mGuiButtons.add(new Btn("gui_rclick", "右键", KIND_ACTION, 0, 0.70f, 0.15f, 0.031f, 0.029f));
        mGuiButtons.add(new Btn("gui_scroll_up", "滚+", KIND_ACTION, 1, 0.76f, 0.15f, 0.026f, 0.029f));
        mGuiButtons.add(new Btn("gui_scroll_down", "滚-", KIND_ACTION, -1, 0.82f, 0.15f, 0.026f, 0.029f));
        mGuiButtons.add(new Btn("gui_esc", "ESC", KIND_KEY, KEY_ESCAPE, 0.885f, 0.15f, 0.028f, 0.029f));
        mGuiButtons.add(new Btn("gui_kbd", "键盘", KIND_ACTION, 0, 0.953f, 0.15f, 0.036f, 0.029f));

        for (Btn b : mGameButtons) mButtonsById.put(b.id, b);
        for (Btn b : mGuiButtons) mButtonsById.put(b.id, b);

        for (Map.Entry<String, float[]> entry : mConfig.overrides.entrySet()) {
            Btn b = mButtonsById.get(entry.getKey());
            if (b != null) {
                b.cx = entry.getValue()[0];
                b.cy = entry.getValue()[1];
                b.extraScale = entry.getValue()[2];
            }
        }
    }

    private void addGame(String id, String label, int kind, int code, float cx, float cy, float hx, float hy) {
        mGameButtons.add(new Btn(id, label, kind, code, cx, cy, hx, hy));
    }

    // ======================= 按键/鼠标发送与最小按住控制 =======================

    private void cancelPendingRelease(String token) {
        Runnable r = mPendingReleases.remove(token);
        if (r != null) {
            mHandler.removeCallbacks(r);
        }
    }

    private void scheduleRelease(String token, long delayMs, final Runnable releaseAction) {
        cancelPendingRelease(token);
        if (delayMs <= 0) {
            releaseAction.run();
            return;
        }
        Runnable task = new Runnable() {
            @Override
            public void run() {
                if (mPendingReleases.get(token) == this) {
                    mPendingReleases.remove(token);
                    releaseAction.run();
                }
            }
        };
        mPendingReleases.put(token, task);
        mHandler.postDelayed(task, delayMs);
    }

    private void pressButton(Btn b) {
        b.activePointers++;
        b.pressed = true;
        b.lastPressTime = SystemClock.uptimeMillis();
        if (b.activePointers > 1) {
            return;
        }
        if (b.kind == KIND_KEY) {
            cancelPendingRelease("k" + b.code);
            CallbackBridge.sendKeyPress(b.code, true);
        } else if (b.kind == KIND_MOUSE) {
            cancelPendingRelease("m" + b.code);
            CallbackBridge.sendMouseButton(b.code, true);
        }
    }

    private void releaseButton(Btn b) {
        if (b.activePointers <= 0) {
            b.pressed = false;
            return;
        }
        b.activePointers--;
        if (b.activePointers > 0) {
            return;
        }
        b.pressed = false;
        if (b.kind == KIND_KEY) {
            long delay = Math.max(0L, 135L - (SystemClock.uptimeMillis() - b.lastPressTime));
            scheduleRelease("k" + b.code, delay, new KeyReleaseRunnable(b.code));
        } else if (b.kind == KIND_MOUSE) {
            long delay = Math.max(0L, 225L - (SystemClock.uptimeMillis() - b.lastPressTime));
            scheduleRelease("m" + b.code, delay, new MouseReleaseRunnable(b.code));
        }
    }

    private static final class KeyReleaseRunnable implements Runnable {
        private final int key;
        KeyReleaseRunnable(int key) { this.key = key; }
        @Override public void run() { CallbackBridge.sendKeyPress(key, false); }
    }

    private static final class MouseReleaseRunnable implements Runnable {
        private final int button;
        MouseReleaseRunnable(int button) { this.button = button; }
        @Override public void run() { CallbackBridge.sendMouseButton(button, false); }
    }

    private void tapKey(final int key) {
        cancelPendingRelease("k" + key);
        CallbackBridge.sendKeyPress(key, true);
        scheduleRelease("k" + key, 145, new KeyReleaseRunnable(key));
    }

    private void performAction(Btn b) {
        switch (b.id) {
            case "keyboard":
            case "gui_kbd":
                toggleSoftKeyboard();
                break;
            case "chat":
                hideSoftKeyboard();
                tapKey(KEY_T);
                mHandler.postDelayed(new Runnable() {
                    @Override
                    public void run() {
                        showSoftKeyboard();
                    }
                }, 420);
                break;
            case "sneak":
                mSneakToggled = !mSneakToggled;
                b.toggledOn = mSneakToggled;
                sendToggleKey(KEY_LEFT_SHIFT, mSneakToggled);
                break;
            case "sprint":
                mSprintToggled = !mSprintToggled;
                b.toggledOn = mSprintToggled;
                sendToggleKey(KEY_LEFT_CONTROL, mSprintToggled);
                break;
            case "gui_rclick":
                rightClickAtGuiCursor();
                break;
            case "gui_scroll_up":
                CallbackBridge.sendScroll(0, 1);
                break;
            case "gui_scroll_down":
                CallbackBridge.sendScroll(0, -1);
                break;
            default:
                break;
        }
        invalidate();
    }

    private void sendToggleKey(int key, boolean on) {
        cancelPendingRelease("k" + key);
        CallbackBridge.sendKeyPress(key, on);
    }

    private void rightClickAtGuiCursor() {
        float sx = scaleX();
        float sy = scaleY();
        CallbackBridge.putMouseEventWithCoords(CallbackBridge.GLFW_MOUSE_BUTTON_RIGHT,
                mGuiViewX * sx, mGuiViewY * sy);
    }

    private void releaseAllHeldInputs() {
        mPointers.clear();
        mGuiPrimaryId = -1;
        cancelTouchLongPress();
        for (Btn b : mGameButtons) {
            if (b.kind == KIND_KEY || b.kind == KIND_MOUSE) {
                cancelPendingRelease((b.kind == KIND_KEY ? "k" : "m") + b.code);
                // 无条件补发一次抬起：tapKey 等短按可能 activePointers 已为 0 但松键仍在延迟队列里
                if (b.kind == KIND_KEY) CallbackBridge.sendKeyPress(b.code, false);
                else CallbackBridge.sendMouseButton(b.code, false);
            }
            b.activePointers = 0;
            b.pressed = false;
        }
        for (Btn b : mGuiButtons) {
            if (b.kind == KIND_KEY) {
                cancelPendingRelease("k" + b.code);
                CallbackBridge.sendKeyPress(b.code, false);
            }
            b.activePointers = 0;
            b.pressed = false;
        }
        resetJoystick();
        mSneakToggled = false;
        mSprintToggled = false;
        sendToggleKey(KEY_LEFT_SHIFT, false);
        sendToggleKey(KEY_LEFT_CONTROL, false);
        CallbackBridge.sendMouseButton(CallbackBridge.GLFW_MOUSE_BUTTON_LEFT, false);
        invalidate();
    }

    // ======================= 触摸事件主入口 =======================

    @Override
    public boolean onTouchEvent(MotionEvent event) {
        int action = event.getActionMasked();
        if (CallbackBridge.isGrabbing()) {
            handleGameTouch(event, action);
        } else {
            handleGuiTouch(event, action);
        }
        return true;
    }

    private void startGamePointer(int pointerId, float x, float y) {
        TouchState st = new TouchState();
        float joyDx = x - joyCenterX();
        float joyDy = y - joyCenterY();
        float joyDist = (float) Math.hypot(joyDx, joyDy);
        if (joyDist <= joyBaseRadius() * 1.35f && mJoyPointer == -1) {
            st.role = ROLE_JOYSTICK;
            mJoyPointer = pointerId;
            mPointers.put(pointerId, st);
            updateJoystick(x, y);
            return;
        }
        Btn b = findButtonAt(mGameButtons, x, y);
        if (b != null) {
            st.role = ROLE_BUTTON;
            st.btn = b;
            mPointers.put(pointerId, st);
            if (b.kind == KIND_ACTION) {
                b.pressed = true;
            } else {
                pressButton(b);
            }
            invalidate();
            return;
        }
        st.role = ROLE_LOOK;
        st.lastX = x;
        st.lastY = y;
        mPointers.put(pointerId, st);
    }

    private void handleGameTouch(MotionEvent event, int action) {
        switch (action) {
            case MotionEvent.ACTION_DOWN:
            case MotionEvent.ACTION_POINTER_DOWN: {
                int idx = event.getActionIndex();
                startGamePointer(event.getPointerId(idx), event.getX(idx), event.getY(idx));
                break;
            }
            case MotionEvent.ACTION_MOVE: {
                float sx = scaleX();
                float sy = scaleY();
                for (int i = 0; i < event.getPointerCount(); i++) {
                    int pid = event.getPointerId(i);
                    TouchState st = mPointers.get(pid);
                    if (st == null) continue;
                    float x = event.getX(i);
                    float y = event.getY(i);
                    if (st.role == ROLE_JOYSTICK && pid == mJoyPointer) {
                        updateJoystick(x, y);
                    } else if (st.role == ROLE_LOOK) {
                        float dx = (x - st.lastX) * sx * mConfig.sensitivity;
                        float dy = (y - st.lastY) * sy * mConfig.sensitivity * (mConfig.invertY ? -1f : 1f);
                        st.lastX = x;
                        st.lastY = y;
                        if (dx != 0 || dy != 0) {
                            CallbackBridge.deltaX = dx;
                            CallbackBridge.deltaY = dy;
                            CallbackBridge.mouseX += dx;
                            CallbackBridge.mouseY += dy;
                            CallbackBridge.sendCursorPos(CallbackBridge.mouseX, CallbackBridge.mouseY);
                        }
                    }
                }
                break;
            }
            case MotionEvent.ACTION_UP:
            case MotionEvent.ACTION_POINTER_UP: {
                int idx = event.getActionIndex();
                endGamePointer(event.getPointerId(idx));
                if (action == MotionEvent.ACTION_UP) {
                    mPointers.clear();
                }
                break;
            }
            case MotionEvent.ACTION_CANCEL:
                releaseAllHeldInputs();
                break;
            default:
                break;
        }
    }

    private void endGamePointer(int pointerId) {
        TouchState st = mPointers.remove(pointerId);
        if (st == null) return;
        if (st.role == ROLE_JOYSTICK && mJoyPointer == pointerId) {
            resetJoystick();
        } else if (st.role == ROLE_BUTTON && st.btn != null) {
            if (st.btn.kind == KIND_ACTION) {
                st.btn.pressed = false;
                performAction(st.btn);
            } else {
                releaseButton(st.btn);
            }
        }
        invalidate();
    }

    private void updateJoystick(float x, float y) {
        float cx = joyCenterX();
        float cy = joyCenterY();
        float r = joyBaseRadius();
        float dx = x - cx;
        float dy = y - cy;
        float dist = (float) Math.hypot(dx, dy);
        float clamped = Math.min(dist, r);
        mJoyRadiusPx = r;
        mJoyKnobX = dist > 0.001f ? cx + dx / dist * clamped : cx;
        mJoyKnobY = dist > 0.001f ? cy + dy / dist * clamped : cy;

        float normX = r > 0 ? dx / r : 0;
        float normY = r > 0 ? dy / r : 0;
        float dead = 0.24f;
        boolean w = normY < -dead;
        boolean s = normY > dead;
        boolean a = normX < -dead;
        boolean d = normX > dead;
        applyJoyKey(0, KEY_W, w);
        applyJoyKey(1, KEY_A, a);
        applyJoyKey(2, KEY_S, s);
        applyJoyKey(3, KEY_D, d);
        invalidate();
    }

    private void applyJoyKey(int index, int key, boolean want) {
        if (mJoyHeld[index] == want) return;
        mJoyHeld[index] = want;
        if (want) {
            cancelPendingRelease("k" + key);
            CallbackBridge.sendKeyPress(key, true);
        } else {
            scheduleRelease("k" + key, 60, new KeyReleaseRunnable(key));
        }
    }

    private void resetJoystick() {
        mJoyPointer = -1;
        for (int i = 0; i < 4; i++) {
            if (mJoyHeld[i]) {
                mJoyHeld[i] = false;
                scheduleRelease("k" + (i == 0 ? KEY_W : i == 1 ? KEY_A : i == 2 ? KEY_S : KEY_D), 0,
                        new KeyReleaseRunnable(i == 0 ? KEY_W : i == 1 ? KEY_A : i == 2 ? KEY_S : KEY_D));
            }
        }
        mJoyKnobX = joyCenterX();
        mJoyKnobY = joyCenterY();
        invalidate();
    }

    // ======================= GUI 模式触摸 =======================

    private float avgY(MotionEvent e) {
        float sum = 0;
        for (int i = 0; i < e.getPointerCount(); i++) sum += e.getY(i);
        return e.getPointerCount() > 0 ? sum / e.getPointerCount() : 0;
    }

    private void updateGuiCursor(float viewX, float viewY) {
        mGuiViewX = viewX;
        mGuiViewY = viewY;
        CallbackBridge.sendCursorPos(viewX * scaleX(), viewY * scaleY());
    }

    private void cancelTouchLongPress() {
        if (mLongPressRunnable != null) {
            mHandler.removeCallbacks(mLongPressRunnable);
            mLongPressRunnable = null;
        }
    }

    private void handleGuiTouch(MotionEvent event, int action) {
        switch (action) {
            case MotionEvent.ACTION_DOWN: {
                float x = event.getX();
                float y = event.getY();
                mGuiPrimaryId = event.getPointerId(0);
                mTwoFingerDownTime = -1;
                mTwoFingerScrolled = false;
                mTwoFingerAccumY = 0;
                Btn b = findButtonAt(mGuiButtons, x, y);
                if (b != null) {
                    TouchState st = new TouchState();
                    st.role = ROLE_BUTTON;
                    st.btn = b;
                    mPointers.put(mGuiPrimaryId, st);
                    if (b.kind == KIND_ACTION) b.pressed = true; else pressButton(b);
                    invalidate();
                    return;
                }
                TouchState st = new TouchState();
                st.role = ROLE_GUI;
                st.downX = x; st.downY = y; st.lastX = x; st.lastY = y;
                mPointers.put(mGuiPrimaryId, st);
                updateGuiCursor(x, y);
                scheduleLongPress(mGuiPrimaryId);
                break;
            }
            case MotionEvent.ACTION_POINTER_DOWN: {
                cancelTouchLongPress();
                // 若手指落在 GUI 工具条上，正常处理为工具条按钮
                int idx = event.getActionIndex();
                float px = event.getX(idx);
                float py = event.getY(idx);
                Btn b = findButtonAt(mGuiButtons, px, py);
                if (b != null && mPointers.get(event.getPointerId(idx)) == null
                        && mGuiPrimaryId != event.getPointerId(idx)) {
                    TouchState st = new TouchState();
                    st.role = ROLE_BUTTON; st.btn = b;
                    mPointers.put(event.getPointerId(idx), st);
                    if (b.kind == KIND_ACTION) b.pressed = true; else pressButton(b);
                    invalidate();
                    return;
                }
                // 第二根手指加入：开始两指手势（轻点=右键，上下滑=滚轮）
                if (mGuiPrimaryId >= 0) {
                    TouchState primary = mPointers.get(mGuiPrimaryId);
                    if (primary != null && !primary.draggingLeft) {
                        primary.consumed = true;
                    }
                    mTwoFingerDownTime = SystemClock.uptimeMillis();
                    mTwoFingerLastAvgY = avgY(event);
                    mTwoFingerAccumY = 0;
                    mTwoFingerScrolled = false;
                }
                break;
            }
            case MotionEvent.ACTION_MOVE: {
                if (event.getPointerCount() >= 2 && mTwoFingerDownTime > 0) {
                    float avgY = avgY(event);
                    float delta = avgY - mTwoFingerLastAvgY;
                    mTwoFingerLastAvgY = avgY;
                    mTwoFingerAccumY += delta;
                    if (Math.abs(mTwoFingerAccumY) > mTouchSlop) {
                        mTwoFingerScrolled = true;
                    }
                    while (mTwoFingerAccumY <= -32f) {
                        CallbackBridge.sendScroll(0, -1);
                        mTwoFingerAccumY += 32f;
                    }
                    while (mTwoFingerAccumY >= 32f) {
                        CallbackBridge.sendScroll(0, 1);
                        mTwoFingerAccumY -= 32f;
                    }
                    invalidate();
                    return;
                }
                for (int i = 0; i < event.getPointerCount(); i++) {
                    int pid = event.getPointerId(i);
                    TouchState st = mPointers.get(pid);
                    if (st == null || st.role != ROLE_GUI || pid != mGuiPrimaryId) continue;
                    float x = event.getX(i);
                    float y = event.getY(i);
                    updateGuiCursor(x, y);
                    if (!st.draggingLeft && !st.consumed
                            && Math.hypot(x - st.downX, y - st.downY) > mTouchSlop) {
                        st.draggingLeft = true;
                        cancelTouchLongPress();
                        CallbackBridge.sendMouseButton(CallbackBridge.GLFW_MOUSE_BUTTON_LEFT, true);
                    }
                }
                break;
            }
            case MotionEvent.ACTION_POINTER_UP: {
                int idx = event.getActionIndex();
                int pid = event.getPointerId(idx);
                TouchState st = mPointers.get(pid);
                if (st != null && st.role == ROLE_BUTTON) {
                    mPointers.remove(pid);
                    if (st.btn.kind == KIND_ACTION) {
                        st.btn.pressed = false;
                        performAction(st.btn);
                    } else {
                        releaseButton(st.btn);
                    }
                }
                if (event.getPointerCount() == 2) {
                    if (mTwoFingerDownTime > 0 && !mTwoFingerScrolled
                            && SystemClock.uptimeMillis() - mTwoFingerDownTime < 420) {
                        rightClickAtGuiCursor();
                    }
                    mTwoFingerDownTime = -1;
                    // 余下手指抬起时不再补发左键，避免双指手势后多点一下
                    if (mGuiPrimaryId >= 0) {
                        TouchState primary = mPointers.get(mGuiPrimaryId);
                        if (primary != null) {
                            primary.consumed = true;
                            primary.draggingLeft = false;
                        }
                    }
                }
                invalidate();
                break;
            }
            case MotionEvent.ACTION_UP: {
                int pid = event.getPointerId(0);
                TouchState st = mPointers.remove(pid);
                cancelTouchLongPress();
                if (st != null && st.role == ROLE_BUTTON && st.btn != null) {
                    if (st.btn.kind == KIND_ACTION) {
                        st.btn.pressed = false;
                        performAction(st.btn);
                    } else {
                        releaseButton(st.btn);
                    }
                } else if (st != null && st.role == ROLE_GUI) {
                    float x = event.getX();
                    float y = event.getY();
                    updateGuiCursor(x, y);
                    if (st.draggingLeft) {
                        CallbackBridge.sendMouseButton(CallbackBridge.GLFW_MOUSE_BUTTON_LEFT, false);
                    } else if (!st.consumed) {
                        CallbackBridge.putMouseEventWithCoords(CallbackBridge.GLFW_MOUSE_BUTTON_LEFT,
                                x * scaleX(), y * scaleY());
                    }
                }
                mGuiPrimaryId = -1;
                mTwoFingerDownTime = -1;
                mPointers.clear();
                invalidate();
                break;
            }
            case MotionEvent.ACTION_CANCEL:
                releaseAllHeldInputs();
                break;
            default:
                break;
        }
    }

    private void scheduleLongPress(final int pointerId) {
        cancelTouchLongPress();
        mLongPressRunnable = new Runnable() {
            @Override
            public void run() {
                TouchState st = mPointers.get(pointerId);
                if (st != null && st.role == ROLE_GUI && !st.draggingLeft && !st.consumed && !CallbackBridge.isGrabbing()) {
                    st.consumed = true;
                    rightClickAtGuiCursor();
                }
            }
        };
        mHandler.postDelayed(mLongPressRunnable, 480);
    }

    // ======================= 外接键鼠 =======================

    public boolean handleHardwareKey(KeyEvent event) {
        if (event == null) return false;
        int androidKey = event.getKeyCode();
        // 音量键交给系统
        if (androidKey == KeyEvent.KEYCODE_VOLUME_UP || androidKey == KeyEvent.KEYCODE_VOLUME_DOWN) return false;
        if (androidKey == KeyEvent.KEYCODE_BACK) return false;

        int glfwKey = mapAndroidKeyToGlfw(androidKey);
        if (glfwKey <= 0) return false;

        boolean down = event.getAction() == KeyEvent.ACTION_DOWN;
        if (event.getAction() == KeyEvent.ACTION_MULTIPLE) {
            char c = (char) event.getUnicodeChar();
            if (c != 0) CallbackBridge.sendChar(c, 0);
            return true;
        }
        CallbackBridge.setModifiers(glfwKey, down);
        char keyChar = 0;
        if (down && event.isPrintingKey()) {
            keyChar = (char) event.getUnicodeChar();
        }
        CallbackBridge.sendKeycode(glfwKey, keyChar, event.getScanCode(), CallbackBridge.getCurrentMods(), down);
        return true;
    }

    public boolean handleGenericMotion(MotionEvent event) {
        if (event == null) return false;
        if (event.getAction() == MotionEvent.ACTION_SCROLL) {
            float v = event.getAxisValue(MotionEvent.AXIS_VSCROLL);
            if (v != 0) {
                CallbackBridge.sendScroll(0, v > 0 ? -1 : 1);
                return true;
            }
        }
        return false;
    }

    private static int mapAndroidKeyToGlfw(int androidKey) {
        if (androidKey >= 29 && androidKey <= 54) return androidKey + 36; // A-Z
        if (androidKey >= 7 && androidKey <= 16) return androidKey + 41;  // 0-9
        if (androidKey >= 144 && androidKey <= 153) return androidKey + 176; // 小键盘 0-9
        if (androidKey >= 131 && androidKey <= 142) return androidKey + 159; // F1-F12
        switch (androidKey) {
            case KeyEvent.KEYCODE_SPACE: return KEY_SPACE;
            case KeyEvent.KEYCODE_ENTER: return KEY_ENTER;
            case KeyEvent.KEYCODE_NUMPAD_ENTER: return KEY_ENTER;
            case KeyEvent.KEYCODE_DEL: return KEY_BACKSPACE;
            case KeyEvent.KEYCODE_FORWARD_DEL: return KEY_DELETE;
            case KeyEvent.KEYCODE_TAB: return KEY_TAB;
            case KeyEvent.KEYCODE_ESCAPE: return KEY_ESCAPE;
            case KeyEvent.KEYCODE_DPAD_UP: return KEY_UP;
            case KeyEvent.KEYCODE_DPAD_DOWN: return KEY_DOWN;
            case KeyEvent.KEYCODE_DPAD_LEFT: return KEY_LEFT;
            case KeyEvent.KEYCODE_DPAD_RIGHT: return KEY_RIGHT;
            case KeyEvent.KEYCODE_SHIFT_LEFT: return 340;
            case KeyEvent.KEYCODE_SHIFT_RIGHT: return 344;
            case KeyEvent.KEYCODE_CTRL_LEFT: return KEY_LEFT_CONTROL;
            case KeyEvent.KEYCODE_CTRL_RIGHT: return 345;
            case KeyEvent.KEYCODE_ALT_LEFT: return 342;
            case KeyEvent.KEYCODE_ALT_RIGHT: return 346;
            case KeyEvent.KEYCODE_CAPS_LOCK: return 280;
            case KeyEvent.KEYCODE_GRAVE: return 96;
            case KeyEvent.KEYCODE_MINUS: return 45;
            case KeyEvent.KEYCODE_EQUALS: return 61;
            case KeyEvent.KEYCODE_LEFT_BRACKET: return 91;
            case KeyEvent.KEYCODE_RIGHT_BRACKET: return 93;
            case KeyEvent.KEYCODE_BACKSLASH: return 92;
            case KeyEvent.KEYCODE_SEMICOLON: return 59;
            case KeyEvent.KEYCODE_APOSTROPHE: return 39;
            case KeyEvent.KEYCODE_COMMA: return 44;
            case KeyEvent.KEYCODE_PERIOD: return 46;
            case KeyEvent.KEYCODE_SLASH: return KEY_SLASH;
            default: return -1;
        }
    }

    // ======================= 软键盘输入连接 =======================

    private static final class ImeEditText extends EditText {
        final GameOverlayView owner;
        String mComposing = "";

        ImeEditText(Context context, GameOverlayView owner) {
            super(context);
            this.owner = owner;
            setBackgroundColor(Color.TRANSPARENT);
            setTextSize(1f);
            setSingleLine(true);
            setFocusable(true);
            setFocusableInTouchMode(true);
        }

        @Override
        protected void onFocusChanged(boolean gainFocus, int direction, android.graphics.Rect previouslyFocusedRect) {
            super.onFocusChanged(gainFocus, direction, previouslyFocusedRect);
            if (!gainFocus) {
                owner.mSoftKeyboardOpen = false;
            }
        }

        @Override
        public InputConnection onCreateInputConnection(EditorInfo outAttrs) {
            outAttrs.inputType = InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS;
            outAttrs.imeOptions = EditorInfo.IME_ACTION_GO | EditorInfo.IME_FLAG_NO_EXTRACT_UI | EditorInfo.IME_FLAG_NO_FULLSCREEN;
            return new BaseInputConnection(this, false) {
                @Override
                public boolean commitText(CharSequence text, int newCursorPosition) {
                    String next = text == null ? "" : text.toString();
                    diffAndSend(owner, mComposing, next);
                    mComposing = "";
                    return super.commitText(text, newCursorPosition);
                }

                @Override
                public boolean setComposingText(CharSequence text, int newCursorPosition) {
                    String next = text == null ? "" : text.toString();
                    diffAndSend(owner, mComposing, next);
                    mComposing = next;
                    return super.setComposingText(text, newCursorPosition);
                }

                @Override
                public boolean finishComposingText() {
                    mComposing = "";
                    return super.finishComposingText();
                }

                @Override
                public boolean deleteSurroundingText(int beforeLength, int afterLength) {
                    int sendCount = Math.min(Math.max(beforeLength, 0), 32);
                    for (int i = 0; i < sendCount; i++) {
                        CallbackBridge.sendKeyPress(KEY_BACKSPACE, true);
                        CallbackBridge.sendKeyPress(KEY_BACKSPACE, false);
                    }
                    if (beforeLength >= mComposing.length()) mComposing = "";
                    else mComposing = mComposing.substring(0, mComposing.length() - beforeLength);
                    return true;
                }

                @Override
                public boolean performEditorAction(int actionCode) {
                    sendEnter();
                    return true;
                }

                @Override
                public boolean sendKeyEvent(KeyEvent event) {
                    if (event.getKeyCode() == KeyEvent.KEYCODE_DEL) {
                        if (event.getAction() == KeyEvent.ACTION_DOWN) {
                            CallbackBridge.sendKeyPress(KEY_BACKSPACE, true);
                            CallbackBridge.sendKeyPress(KEY_BACKSPACE, false);
                        }
                        return true;
                    }
                    if (event.getKeyCode() == KeyEvent.KEYCODE_ENTER) {
                        if (event.getAction() == KeyEvent.ACTION_DOWN) sendEnter();
                        return true;
                    }
                    return owner.handleHardwareKey(event);
                }
            };
        }

        private static void sendEnter() {
            CallbackBridge.sendKeyPress(KEY_ENTER, true);
            new Handler(Looper.getMainLooper()).postDelayed(new Runnable() {
                @Override
                public void run() {
                    CallbackBridge.sendKeyPress(KEY_ENTER, false);
                }
            }, 140);
        }

        private static void diffAndSend(GameOverlayView owner, String oldText, String newText) {
            TextDelta.compute(oldText, newText, new TextDelta.Sink() {
                @Override public void onChar(char c) { CallbackBridge.sendChar(c, 0); }
                @Override public void onBackspace() { owner.tapKey(KEY_BACKSPACE); }
                @Override public void onEnter() { sendEnter(); }
            });
        }
    }

    /** 合成文本前后缀差量算法（纯逻辑，便于离线单测中文拼音候选替换等场景）。 */
    private static final class TextDelta {
        interface Sink {
            void onChar(char c);
            void onBackspace();
            void onEnter();
        }

        static void compute(String oldText, String newText, Sink sink) {
            String o = oldText == null ? "" : oldText;
            String n = newText == null ? "" : newText;
            int prefix = 0;
            int minLen = Math.min(o.length(), n.length());
            while (prefix < minLen && o.charAt(prefix) == n.charAt(prefix)) {
                prefix++;
            }
            int removed = o.length() - prefix;
            for (int i = 0; i < removed && i < 32; i++) {
                sink.onBackspace();
            }
            String added = n.substring(prefix);
            for (int i = 0; i < added.length(); i++) {
                char ch = added.charAt(i);
                if (ch == '\n' || ch == '\r') {
                    sink.onEnter();
                } else if (!Character.isISOControl(ch) && !Character.isSurrogate(ch)) {
                    sink.onChar(ch);
                }
            }
        }
    }
}
