package cn.mcobs.obsmclauncher.game;

import android.app.Activity;
import android.content.Intent;
import android.os.Bundle;
import android.os.Process;
import android.system.Os;
import android.util.Log;
import android.view.Surface;
import android.view.SurfaceHolder;
import android.view.SurfaceView;
import android.view.View;
import android.view.Window;
import android.view.WindowManager;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.nio.charset.StandardCharsets;

/**
 * 运行在独立 :game 进程中的游戏宿主 Activity。
 * 阶段 2.0：读取启动规格 -> 启动 JVM 跑主类 -> 回传日志与状态文件。
 * 阶段 2.1：新增 SurfaceView + EGL 渲染自检（spec.mode == "egl-test"），
 * 为后续 GLFW 桩 / GL4ES 渲染闭环打底。
 */
public class GameActivity extends Activity {
    private static final String TAG = "ObsGame";
    public static final String EXTRA_SPEC_PATH = "spec";

    static {
        System.loadLibrary("jre_launcher");
    }

    private volatile boolean mFinished = false;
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

        // 阶段 2.1 渲染自检：只验证 SurfaceView + EGL + GLES 在 :game 进程里能出画面
        if ("egl-test".equals(spec.optString("mode", ""))) {
            startEglTest();
            return;
        }

        final String jreHome = spec.optString("jreHome", "");
        final String workDir = spec.optString("workDir", "");
        final JSONArray argsArray = spec.optJSONArray("args");
        if (jreHome.isEmpty() || workDir.isEmpty() || argsArray == null || argsArray.length() == 0) {
            fail("invalid spec: jreHome/workDir/args required", null);
            return;
        }

        final String[] args = new String[argsArray.length()];
        for (int i = 0; i < args.length; i++) {
            args[i] = argsArray.optString(i, "");
        }

        final String version = VMLauncher.readReleaseVersion(new File(jreHome));
        writeStatus("running", -1, null);

        final JSONObject env = spec.optJSONObject("env");
        Thread worker = new Thread(new Runnable() {
            @Override
            public void run() {
                int exitCode = -1;
                String error = null;
                try {
                    if (env != null) {
                        JSONArray names = env.names();
                        if (names != null) {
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
                    }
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
        // 阶段 2.0：没有游戏内暂停菜单，返回即终止游戏进程。
        writeStatus("cancelled", -1, "back pressed");
        super.onBackPressed();
        Process.killProcess(Process.myPid());
    }

    @Override
    protected void onDestroy() {
        super.onDestroy();
        if (!mFinished && !isFinishing()) {
            // 被系统回收（极少见）：记录一下便于排查
            writeStatus("destroyed", -1, "activity destroyed");
        }
    }

    private static String readTextFile(File file) throws IOException {
        byte[] data = new byte[(int) file.length()];
        try (java.io.FileInputStream in = new java.io.FileInputStream(file)) {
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
