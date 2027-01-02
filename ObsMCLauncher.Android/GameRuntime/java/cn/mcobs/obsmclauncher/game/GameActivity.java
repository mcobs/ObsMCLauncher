package cn.mcobs.obsmclauncher.game;

import android.app.Activity;
import android.content.res.AssetManager;
import android.os.Bundle;
import android.os.Process;
import android.system.Os;
import android.util.Log;
import android.view.Surface;
import android.view.SurfaceHolder;
import android.view.SurfaceView;
import android.view.View;
import android.view.ViewGroup;
import android.view.Window;
import android.view.WindowManager;
import android.widget.FrameLayout;

import net.kdt.pojavlaunch.utils.JREUtils;

import org.lwjgl.glfw.CallbackBridge;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.List;

/**
 * 运行在独立 :game 进程中的游戏宿主 Activity。
 * 模式（spec.mode）：
 *   - 空 / 其它：无 Surface 的 JVM 冒烟（2.0）
 *   - "egl-test"：SurfaceView + EGL/GLES2 清屏自检（2.1-A）
 *   - "game"：SurfaceView + libpojavexec 桥接 + JVM 启动 Minecraft（2.1-B）
 */
public class GameActivity extends Activity {
    private static final String TAG = "ObsGame";
    private static final String LWJGL_ASSET_DIR = "lwjgl3/3.3.3";
    private static final String LWJGL_VERSION = "3.3.3";
    public static final String EXTRA_SPEC_PATH = "spec";

    static {
        System.loadLibrary("jre_launcher");
    }

    private volatile boolean mFinished = false;
    private boolean mGameStarted = false;
    private FrameLayout mRootLayout;
    private GameOverlayView mOverlay;
    private long mLastBackPressMillis;
    private int mLastSurfaceWidth;
    private int mLastSurfaceHeight;
    private String mStatusPath;
    private String mLogPath;
    private long mStartMillis;
    private String mDisplayName = "";

    private native void nativeEglAttach(Surface surface, int width, int height);
    private native void nativeEglDetach();

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        keepScreenOnAndFullscreen();

        mStatusPath = null;
        mLogPath = null;
        mStartMillis = System.currentTimeMillis();

        final String specPath = getIntent() != null ? getIntent().getStringExtra(EXTRA_SPEC_PATH) : null;
        if (specPath == null || specPath.isEmpty()) {
            fail("missing spec path", null);
            return;
        }

        final JSONObject spec;
        try {
            spec = new JSONObject(readTextFile(new File(specPath)));
        } catch (Throwable t) {
            fail("failed to read spec: " + specPath + " (" + t + ")", null);
            return;
        }

        mStatusPath = spec.optString("statusFile", "");
        mLogPath = spec.optString("logFile", "");
        mDisplayName = spec.optString("displayName", "");

        final String mode = spec.optString("mode", "");
        if ("egl-test".equals(mode)) {
            startEglTest();
            return;
        }
        if ("game".equals(mode)) {
            startGame(spec);
            return;
        }

        final String jreHome = spec.optString("jreHome", "");
        final String workDir = spec.optString("workDir", "");
        final JSONArray argsArray = spec.optJSONArray("args");
        if (jreHome.isEmpty() || workDir.isEmpty() || argsArray == null || argsArray.length() == 0) {
            fail("invalid spec: jreHome/workDir/args required", null);
            return;
        }

        final String[] args = toStringArray(argsArray);
        final String version = VMLauncher.readReleaseVersion(new File(jreHome));
        writeStatus("running", -1, null);
        final JSONObject env = spec.optJSONObject("env");
        Thread worker = new Thread(new Runnable() {
            @Override
            public void run() {
                int exitCode = -1;
                String error = null;
                try {
                    applyEnv(env);
                    Log.i(TAG, "launching JVM, jre=" + jreHome + " version=" + version + " argCount=" + args.length);
                    exitCode = VMLauncher.launch(args, jreHome, getApplicationInfo().nativeLibraryDir,
                            workDir, mLogPath, version);
                } catch (Throwable t) {
                    error = Log.getStackTraceString(t);
                    Log.e(TAG, "JVM launch failed", t);
                }
                finishWithResult(exitCode, error);
            }
        }, "obs-jvm-launcher");
        worker.start();
    }

    /**
     * 2.1-B：SurfaceView 就绪 -> setupBridgeWindow -> 启动 JVM（GLFW 桩会通过 pojavexec 接管 EGL）。
     */
    private void startGame(final JSONObject spec) {
        final String jreHome = spec.optString("jreHome", "");
        final String workDir = spec.optString("workDir", "");
        final JSONArray argsArray = spec.optJSONArray("args");
        if (jreHome.isEmpty() || workDir.isEmpty() || argsArray == null || argsArray.length() == 0) {
            fail("invalid game spec: jreHome/workDir/args required", null);
            return;
        }
        new File(workDir, "tmp").mkdirs();
        writeStatus("running", -1, null);
        final SurfaceView surfaceView = new SurfaceView(this);
        mRootLayout = new FrameLayout(this);
        mRootLayout.addView(surfaceView, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        setContentView(mRootLayout);
        surfaceView.getHolder().addCallback(new SurfaceHolder.Callback() {
            @Override
            public void surfaceCreated(SurfaceHolder holder) {
                if (mGameStarted) {
                    return;
                }
                mGameStarted = true;
                try {
                    JREUtils.setupBridgeWindow(holder.getSurface());
                } catch (Throwable t) {
                    fail("setupBridgeWindow failed: " + Log.getStackTraceString(t), null);
                    return;
                }
                final int width = surfaceView.getWidth() > 0 ? surfaceView.getWidth() : holder.getSurfaceFrame().width();
                final int height = surfaceView.getHeight() > 0 ? surfaceView.getHeight() : holder.getSurfaceFrame().height();
                // 注意：pojavInit() 会用 ANativeWindow 的真实尺寸覆盖 GLFW 桩的窗口尺寸，
                // 所以触控坐标要按 Surface 像素尺寸（而非 glfwstub.windowWidth/Height）映射。
                CallbackBridge.init(getApplicationContext());
                CallbackBridge.windowWidth = width;
                CallbackBridge.windowHeight = height;
                // 必须把窗口真实尺寸推给 GLFW 桩/MC：glfwCreateWindow 时 MC 的 Window 只知道默认窗口大小
                // （854x480），要靠 screen size 更新触发 internalWindowSizeChanged -> 刷新帧缓冲尺寸，
                // 否则鼠标坐标会被按错误的比例缩放（画面与输入对不上）。对应 Amethyst 的 sendUpdateWindowSize。
                CallbackBridge.sendUpdateWindowSize(width, height);
                // MC 1.13+（版本 JSON 带 arguments）使用输入事件队列：事件先入队、由渲染线程 glfwPollEvents 派发。
                // 直接回调路径在 Android UI 线程调用 JVM 回调不可靠（Amethyst 的 MainActivity 也按此开关设置）。
                CallbackBridge.nativeSetUseInputStackQueue(true);
                mLastSurfaceWidth = width;
                mLastSurfaceHeight = height;
                mOverlay = new GameOverlayView(GameActivity.this);
                mRootLayout.addView(mOverlay, new FrameLayout.LayoutParams(
                        ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
                Log.i(TAG, "surface ready " + width + "x" + height + ", starting JVM");
                startGameJvm(spec, jreHome, workDir, toStringArray(argsArray), width, height);
            }

            @Override
            public void surfaceChanged(SurfaceHolder holder, int format, int width, int height) {
                Log.i(TAG, "surfaceChanged " + width + "x" + height);
                if (mGameStarted && width > 0 && height > 0
                        && (width != mLastSurfaceWidth || height != mLastSurfaceHeight)) {
                    mLastSurfaceWidth = width;
                    mLastSurfaceHeight = height;
                    CallbackBridge.windowWidth = width;
                    CallbackBridge.windowHeight = height;
                    CallbackBridge.sendUpdateWindowSize(width, height);
                }
            }

            @Override
            public void surfaceDestroyed(SurfaceHolder holder) {
                Log.i(TAG, "surfaceDestroyed");
                if (isFinishing()) {
                    try {
                        JREUtils.releaseBridgeWindow();
                    } catch (Throwable ignored) {
                    }
                }
            }
        });
    }

    private void startGameJvm(final JSONObject spec, final String jreHome, final String workDir,
                              final String[] baseArgs, final int surfaceWidth, final int surfaceHeight) {
        final String version = VMLauncher.readReleaseVersion(new File(jreHome));
        final JSONObject env = spec.optJSONObject("env");
        Thread worker = new Thread(new Runnable() {
            @Override
            public void run() {
                int exitCode = -1;
                String error = null;
                try {
                    applyGameEnv(workDir, env);
                    List<String> args = new ArrayList<String>(Arrays.asList(baseArgs));
                    injectRuntime(args, workDir, surfaceWidth, surfaceHeight);
                    String[] finalArgs = args.toArray(new String[0]);
                    Log.i(TAG, "launching Minecraft JVM, jre=" + jreHome + " version=" + version + " argCount=" + finalArgs.length);
                    exitCode = VMLauncher.launch(finalArgs, jreHome, getApplicationInfo().nativeLibraryDir,
                            workDir, mLogPath, version);
                } catch (Throwable t) {
                    error = Log.getStackTraceString(t);
                    Log.e(TAG, "game JVM launch failed", t);
                }
                finishWithResult(exitCode, error);
            }
        }, "obs-game-launcher");
        worker.start();
    }

    private void applyGameEnv(String workDir, JSONObject specEnv) throws Exception {
        String filesDir = getFilesDir().getAbsolutePath();
        String nativeDir = getApplicationInfo().nativeLibraryDir;
        File mgDir = new File(filesDir, "runtime/mobileglues");
        mgDir.mkdirs();
        setEnvIfAbsent("POJAV_NATIVEDIR", nativeDir);
        setEnvIfAbsent("AMETHYST_RENDERER", "opengles_mobileglues");
        setEnvIfAbsent("POJAVEXEC_EGL", "libmobileglues.so");
        setEnvIfAbsent("LIBGL_ES", "3");
        setEnvIfAbsent("FORCE_VSYNC", "false");
        setEnvIfAbsent("MG_DIR_PATH", mgDir.getAbsolutePath());
        setEnvIfAbsent("LIBGL_MIPMAP", "3");
        setEnvIfAbsent("LIBGL_NOERROR", "1");
        setEnvIfAbsent("LIBGL_NOINTOVLHACK", "1");
        setEnvIfAbsent("LIBGL_NORMALIZE", "1");
        setEnvIfAbsent("TMPDIR", getCacheDir().getAbsolutePath());
        applyEnv(specEnv);
    }

    private static void setEnvIfAbsent(String key, String value) {
        try {
            if (Os.getenv(key) == null) {
                Os.setenv(key, value, true);
            }
        } catch (Throwable t) {
            Log.w(TAG, "getenv/setenv failed: " + key, t);
        }
    }

    private void applyEnv(JSONObject env) throws Exception {
        if (env == null) {
            return;
        }
        JSONArray names = env.names();
        if (names == null) {
            return;
        }
        for (int i = 0; i < names.length(); i++) {
            String key = names.optString(i);
            String value = env.optString(key, null);
            if (key != null && value != null) {
                try {
                    Os.setenv(key, value, true);
                } catch (Throwable t) {
                    Log.w(TAG, "setenv failed: " + key, t);
                }
            }
        }
    }

    /** 把 LWJGL jar 与 Android 运行所需的系统属性注入 JVM 参数。 */
    private void injectRuntime(List<String> args, String workDir, int surfaceWidth, int surfaceHeight) throws IOException {
        String lwjglCp = extractLwjglJars();
        String nativeDir = getApplicationInfo().nativeLibraryDir;

        int cpIdx = args.indexOf("-cp");
        if (cpIdx < 0) {
            cpIdx = args.indexOf("--class-path");
        }

        // -D 属性必须放在 -cp / 主类之前，否则会被 Java 当成程序参数
        List<String> props = new ArrayList<String>();
        // JNA/JVM 需要从内部私有目录加载释放出来的本地库（外部存储 FUSE 上 dlopen 会被 linker 拒绝）
        String cacheDir = getCacheDir().getAbsolutePath();
        collectPropIfAbsent(args, props, "-Djava.io.tmpdir=", "-Djava.io.tmpdir=" + cacheDir);
        collectPropIfAbsent(args, props, "-Djna.tmpdir=", "-Djna.tmpdir=" + cacheDir);
        collectPropIfAbsent(args, props, "-Djna.boot.library.path=", "-Djna.boot.library.path=" + nativeDir);
        collectPropIfAbsent(args, props, "-Dorg.lwjgl.librarypath=", "-Dorg.lwjgl.librarypath=" + nativeDir);
        collectPropIfAbsent(args, props, "-Dorg.lwjgl.system.allocator=", "-Dorg.lwjgl.system.allocator=system");
        collectPropIfAbsent(args, props, "-Dglfwstub.initEgl=", "-Dglfwstub.initEgl=false");
        collectPropIfAbsent(args, props, "-Dglfwstub.windowWidth=", "-Dglfwstub.windowWidth=" + Math.max(1, surfaceWidth));
        collectPropIfAbsent(args, props, "-Dglfwstub.windowHeight=", "-Dglfwstub.windowHeight=" + Math.max(1, surfaceHeight));
        int insertAt = cpIdx >= 0 ? cpIdx : 1;
        args.addAll(insertAt, props);
        if (cpIdx >= 0) {
            cpIdx += props.size();
        }

        if (cpIdx >= 0 && cpIdx + 1 < args.size()) {
            String current = args.get(cpIdx + 1);
            args.set(cpIdx + 1, current.isEmpty() ? lwjglCp : current + ":" + lwjglCp);
        } else {
            // 没有 classpath：插到程序名之后
            args.add(1, lwjglCp);
            args.add(1, "-cp");
        }
    }

    private static void collectPropIfAbsent(List<String> args, List<String> props, String prefix, String value) {
        for (String arg : args) {
            if (arg != null && arg.startsWith(prefix)) {
                return;
            }
        }
        for (String arg : props) {
            if (arg != null && arg.startsWith(prefix)) {
                return;
            }
        }
        props.add(value);
    }

    /** 把 APK assets 里的 LWJGL 运行时 jar 释放到应用内部目录，返回 ':' 连接的绝对路径。 */
    private String extractLwjglJars() throws IOException {
        File dir = new File(new File(getFilesDir(), "runtime/lwjgl3"), LWJGL_VERSION);
        if (!dir.exists() && !dir.mkdirs()) {
            throw new IOException("cannot create " + dir);
        }
        AssetManager am = getAssets();
        String[] names = am.list(LWJGL_ASSET_DIR);
        if (names == null) {
            throw new IOException("missing asset dir " + LWJGL_ASSET_DIR);
        }
        Arrays.sort(names);
        StringBuilder sb = new StringBuilder();
        byte[] buf = new byte[64 * 1024];
        for (String name : names) {
            if (!name.endsWith(".jar")) {
                continue;
            }
            File out = new File(dir, name);
            // 每次启动都覆盖释放：确保旧版本残留的旧 LWJGL jar（含未修补回调闭包 bug 的版本）
            // 在应用升级后会被 APK 内最新运行时 jar 替换（2.7MB 本地拷贝仅十几毫秒，远小于 JVM 启动耗时）。
            try (InputStream in = am.open(LWJGL_ASSET_DIR + "/" + name);
                 OutputStream os = new FileOutputStream(out)) {
                int n;
                while ((n = in.read(buf)) > 0) {
                    os.write(buf, 0, n);
                }
            }
            if (sb.length() > 0) {
                sb.append(':');
            }
            sb.append(out.getAbsolutePath());
        }
        if (sb.length() == 0) {
            throw new IOException("no lwjgl jars found in assets/" + LWJGL_ASSET_DIR);
        }
        return sb.toString();
    }

    private static String[] toStringArray(JSONArray array) {
        String[] result = new String[array.length()];
        for (int i = 0; i < result.length; i++) {
            result[i] = array.optString(i, "");
        }
        return result;
    }

    /** SurfaceView + EGL 自检：原生线程不断清屏换色，用于验证 :game 进程的图形管线。 */
    private void startEglTest() {
        writeStatus("running", -1, null);
        final SurfaceView surfaceView = new SurfaceView(this);
        setContentView(surfaceView);
        surfaceView.getHolder().addCallback(new SurfaceHolder.Callback() {
            @Override
            public void surfaceCreated(SurfaceHolder holder) {
                int w = surfaceView.getWidth();
                int h = surfaceView.getHeight();
                if (w <= 0 || h <= 0) {
                    w = holder.getSurfaceFrame().width();
                    h = holder.getSurfaceFrame().height();
                }
                Log.i(TAG, "surfaceCreated " + w + "x" + h);
                nativeEglAttach(holder.getSurface(), w, h);
            }

            @Override
            public void surfaceChanged(SurfaceHolder holder, int format, int width, int height) {
                Log.i(TAG, "surfaceChanged " + width + "x" + height);
            }

            @Override
            public void surfaceDestroyed(SurfaceHolder holder) {
                Log.i(TAG, "surfaceDestroyed");
                nativeEglDetach();
            }
        });
    }

    private void finishWithResult(int exitCode, String error) {
        if (mFinished) {
            return;
        }
        mFinished = true;
        writeStatus("exited", exitCode, error);
        if (error != null && mLogPath != null) {
            appendLog(mLogPath, "\n[ObsGame] " + error + "\n");
        }
        final int resultCode = error == null ? exitCode : 1;
        runOnUiThread(new Runnable() {
            @Override
            public void run() {
                try {
                    setResult(resultCode);
                    finish();
                } catch (Throwable t) {
                    Log.w(TAG, "finish failed", t);
                }
            }
        });
    }

    private void fail(String message, String error) {
        Log.e(TAG, message);
        if (mLogPath != null && !mLogPath.isEmpty()) {
            appendLog(mLogPath, "\n[ObsGame] " + message + "\n");
        }
        if (mStatusPath != null && !mStatusPath.isEmpty()) {
            writeStatus("failed", -1, error != null ? error : message);
        } else if (mLogPath != null && !mLogPath.isEmpty()) {
            appendLog(mLogPath, "[ObsGame] " + message + "\n");
        }
        mFinished = true;
        runOnUiThread(new Runnable() {
            @Override
            public void run() {
                setResult(1);
                finish();
            }
        });
    }

    private void writeStatus(String state, int exitCode, String error) {
        if (mStatusPath == null || mStatusPath.isEmpty()) {
            return;
        }
        try {
            JSONObject obj = new JSONObject();
            obj.put("state", state);
            obj.put("displayName", mDisplayName);
            obj.put("exitCode", exitCode);
            obj.put("startedAt", mStartMillis);
            obj.put("updatedAt", System.currentTimeMillis());
            if (error != null) {
                obj.put("error", error);
            }
            String pidFile = mStatusPath + ".pid";
            if (!"running".equals(state) && new File(pidFile).isFile()) {
                new File(pidFile).delete();
            }
            VMLauncher.writeTextFile(new File(mStatusPath), obj.toString());
            if ("running".equals(state)) {
                VMLauncher.writeTextFile(new File(pidFile), Integer.toString(Process.myPid()));
            }
        } catch (Throwable t) {
            Log.w(TAG, "write status failed", t);
        }
    }

    private void keepScreenOnAndFullscreen() {
        Window window = getWindow();
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        window.setStatusBarColor(0xFF000000);
        window.setNavigationBarColor(0xFF000000);
        window.getDecorView().setSystemUiVisibility(
                View.SYSTEM_UI_FLAG_FULLSCREEN
                        | View.SYSTEM_UI_FLAG_HIDE_NAVIGATION
                        | View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY
                        | View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN
                        | View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION
                        | View.SYSTEM_UI_FLAG_LAYOUT_STABLE);
    }

    @Override
    public void onBackPressed() {
        if (mFinished) {
            super.onBackPressed();
            return;
        }
        if (mOverlay != null && mOverlay.isSoftKeyboardShowing()) {
            mOverlay.hideSoftKeyboard();
            return;
        }
        if (!mGameStarted || mOverlay == null) {
            writeStatus("cancelled", -1, "back pressed");
            mFinished = true;
            Process.killProcess(Process.myPid());
            return;
        }
        long now = System.currentTimeMillis();
        // 抓取（世界内）时把返回键交给游戏当 ESC（打开暂停菜单，MC 会自动释放鼠标进入 GUI 模式）；
        // GUI 模式下首次返回也发送 ESC（关背包/关聊天/回标题），2 秒内再次返回才正常退出游戏进程。
        if (CallbackBridge.isGrabbing() || now - mLastBackPressMillis > 2000) {
            boolean inGame = CallbackBridge.isGrabbing();
            mLastBackPressMillis = now;
            CallbackBridge.sendKeyPress(256, true);
            new android.os.Handler(android.os.Looper.getMainLooper()).postDelayed(new Runnable() {
                @Override
                public void run() {
                    CallbackBridge.sendKeyPress(256, false);
                }
            }, 150);
            if (!inGame) {
                android.widget.Toast.makeText(this, "再按一次返回退出游戏", android.widget.Toast.LENGTH_SHORT).show();
            }
            return;
        }

        // 正常退出：写 exited/0 状态与删除 pid 文件后终止 :game 进程，让启动器按正常退出码 0 结算
        mFinished = true;
        writeStatus("exited", 0, null);
        Process.killProcess(Process.myPid());
    }

    @Override
    public boolean dispatchKeyEvent(android.view.KeyEvent event) {
        if (mOverlay != null && mOverlay.handleHardwareKey(event)) {
            return true;
        }
        return super.dispatchKeyEvent(event);
    }

    @Override
    public boolean dispatchGenericMotionEvent(android.view.MotionEvent event) {
        if (mOverlay != null && mOverlay.handleGenericMotion(event)) {
            return true;
        }
        return super.dispatchGenericMotionEvent(event);
    }

    @Override
    protected void onDestroy() {
        super.onDestroy();
        if (!mFinished && !isFinishing()) {
            writeStatus("destroyed", -1, "activity destroyed");
        }
    }

    private static String readTextFile(File file) throws IOException {
        byte[] data = new byte[(int) file.length()];
        try (FileInputStream in = new FileInputStream(file)) {
            int off = 0;
            while (off < data.length) {
                int n = in.read(data, off, data.length - off);
                if (n < 0) {
                    break;
                }
                off += n;
            }
        }
        return new String(data, StandardCharsets.UTF_8);
    }

    private static void appendLog(String path, String text) {
        try {
            File f = new File(path);
            File parent = f.getParentFile();
            if (parent != null && !parent.exists()) {
                parent.mkdirs();
            }
            try (FileOutputStream out = new FileOutputStream(f, true)) {
                out.write(text.getBytes(StandardCharsets.UTF_8));
            }
        } catch (Throwable ignored) {
        }
    }
}
