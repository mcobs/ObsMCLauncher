package cn.mcobs.obsmclauncher.game;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.nio.charset.StandardCharsets;

/** 通过 JNI 在游戏进程内启动 OpenJDK 移动版 JVM（dlopen libjli -> JLI_Launch）。 */
public final class VMLauncher {
    static {
        System.loadLibrary("jre_launcher");
    }

    private VMLauncher() {
    }

    /*
     * 在当前线程启动 JVM 并运行指定主类，直到主类返回（或 JVM 自行退出）。
     * args: 完整命令行参数，args[0] 为程序名（通常 "java"）
     * jreHome: JRE 解压目录
     * nativeLibDir: APK 的 native 库目录（用于定位 libopenal 等本应用自带的 .so）
     * workDir: 工作目录（Minecraft 运行目录）
     * logFile: stdout/stderr 重定向目标文件
     * version: 打印用版本号（来自 JRE release 文件，可为空）
     * 返回 JLI_Launch 的返回值（进程退出码）。
     */
    public static native int launch(String[] args, String jreHome, String nativeLibDir,
                                    String workDir, String logFile, String version);

    /** 读取 JRE 根目录 release 文件里的 JAVA_VERSION（没有则返回空串）。 */
    static String readReleaseVersion(File jreHome) {
        File release = new File(jreHome, "release");
        if (!release.isFile()) {
            return "";
        }
        try (FileInputStream in = new FileInputStream(release)) {
            byte[] buf = new byte[(int) Math.min(release.length(), 64 * 1024)];
            int n = in.read(buf);
            if (n <= 0) {
                return "";
            }
            String text = new String(buf, 0, n, StandardCharsets.UTF_8);
            for (String line : text.split("\n")) {
                line = line.trim();
                if (line.startsWith("JAVA_VERSION=")) {
                    String v = line.substring("JAVA_VERSION=".length()).trim();
                    if (v.length() >= 2 && v.startsWith("\"") && v.endsWith("\"")) {
                        v = v.substring(1, v.length() - 1);
                    }
                    return v;
                }
            }
        } catch (IOException ignored) {
        }
        return "";
    }

    /** 原子写出状态文件（先写临时文件再重命名）。 */
    static void writeTextFile(File target, String text) {
        File parent = target.getParentFile();
        if (parent != null && !parent.exists()) {
            parent.mkdirs();
        }
        File tmp = new File(target.getPath() + ".tmp");
        try (FileOutputStream out = new FileOutputStream(tmp)) {
            out.write(text.getBytes(StandardCharsets.UTF_8));
            out.getFD().sync();
        } catch (IOException e) {
            return;
        }
        if (!tmp.renameTo(target)) {
            // 某些文件系统不支持覆盖式重命名，退回直接写
            try (FileOutputStream out = new FileOutputStream(target)) {
                out.write(text.getBytes(StandardCharsets.UTF_8));
            } catch (IOException ignored) {
            }
            tmp.delete();
        }
    }
}
