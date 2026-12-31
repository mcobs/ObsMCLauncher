// 在 :game 进程内加载 OpenJDK 移动版 JRE 并调用 JLI_Launch 启动 JVM。
// 背景：Android 上不能像桌面那样把 java 当子进程执行；官方/社区做法是 dlopen libjvm/libjli，
// 由 JLI_Launch 完成模块路径、classpath、javaagent 等全部启动语义（参考 PojavLauncher/Amethyst）。
#include <jni.h>
#include <android/log.h>
#include <dirent.h>
#include <dlfcn.h>
#include <errno.h>
#include <fcntl.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <sys/types.h>
#include <unistd.h>

#define TAG "ObsJreLauncher"
#define LOGI(...) __android_log_print(ANDROID_LOG_INFO, TAG, __VA_ARGS__)
#define LOGW(...) __android_log_print(ANDROID_LOG_WARN, TAG, __VA_ARGS__)
#define LOGE(...) __android_log_print(ANDROID_LOG_ERROR, TAG, __VA_ARGS__)

typedef jint JLI_Launch_func(int argc, char **argv,
                             int jargc, const char **jargv,
                             int appclassc, const char **appclassv,
                             const char *fullversion, const char *dotversion,
                             const char *pname, const char *lname,
                             jboolean javaargs, jboolean cpwildcard,
                             jboolean javaw, jint ergo);

static int file_exists(const char *path) {
    struct stat st;
    return path != NULL && stat(path, &st) == 0 && S_ISREG(st.st_mode);
}

static int dir_exists(const char *path) {
    struct stat st;
    return path != NULL && stat(path, &st) == 0 && S_ISDIR(st.st_mode);
}

static int has_jvm_lib(const char *dir) {
    char p[4600];
    snprintf(p, sizeof(p), "%s/server/libjvm.so", dir);
    if (file_exists(p)) return 1;
    snprintf(p, sizeof(p), "%s/client/libjvm.so", dir);
    return file_exists(p);
}

// 在 <jreHome>/lib 下找到含 server/libjvm.so（或 client/libjvm.so）的架构目录，
// 返回类似 "<jreHome>/lib" 或 "<jreHome>/lib/aarch64" 的路径；优先带 jli/libjli.so 的目录。
static int find_arch_lib_dir(const char *jreHome, char *out, size_t outSize) {
    char libRoot[4096];
    snprintf(libRoot, sizeof(libRoot), "%s/lib", jreHome);
    if (!dir_exists(libRoot)) {
        return 0;
    }
    DIR *dir = opendir(libRoot);
    if (!dir) {
        return 0;
    }
    // 扁平布局（当前 angelauramc 构建）：<jreHome>/lib/server/libjvm.so
    if (has_jvm_lib(libRoot)) {
        snprintf(out, outSize, "%s", libRoot);
        closedir(dir);
        return 1;
    }
    char best[4096] = {0};
    int bestHasJli = 0;
    struct dirent *entry;
    while ((entry = readdir(dir)) != NULL) {
        if (entry->d_name[0] == '.') continue;
        char candidate[4096];
        snprintf(candidate, sizeof(candidate), "%s/%s", libRoot, entry->d_name);
        if (!dir_exists(candidate)) continue;
        if (!has_jvm_lib(candidate)) continue;
        char jli[4200];
        int hasJli = file_exists(jli);
        if (best[0] == 0 || (hasJli && !bestHasJli)) {
            snprintf(best, sizeof(best), "%s", candidate);
            bestHasJli = hasJli;
            if (hasJli) break;
        }
    }
    closedir(dir);
    if (best[0] == 0) {
        return 0;
    }
    snprintf(out, outSize, "%s", best);
    return 1;
}

static void preload_so(const char *path) {
    if (!file_exists(path)) {
        LOGW("preload skipped (missing): %s", path);
        return;
    }
    /* unreachable when the file exists */
    void *handle = dlopen(path, RTLD_LAZY | RTLD_GLOBAL);
    if (handle == NULL) {
        LOGW("preload failed: %s -> %s", path, dlerror());
    } else {
        LOGI("preloaded: %s", path);
    }
}

static void preload_if_exists(const char *dir, const char *name) {
    char path[4600];
    snprintf(path, sizeof(path), "%s/%s", dir, name);
    preload_so(path);
}

// 预加载架构目录下所有 .so（跳过 libjvm 与 libjsig），与 Pojav/Amethyst 的做法一致：
// 让 JVM 及其 native 库在 Android 链接器命名空间里可见。
static void preload_all_so(const char *dir) {
    DIR *d = opendir(dir);
    if (!d) return;
    struct dirent *entry;
    while ((entry = readdir(d)) != NULL) {
        const char *name = entry->d_name;
        size_t len = strlen(name);
        if (len < 4 || strcmp(name + len - 3, ".so") != 0) continue;
        if (strcmp(name, "libjvm.so") == 0 || strcmp(name, "libjsig.so") == 0) continue;
        preload_if_exists(dir, name);
    }
    closedir(d);
}

static void reset_signal_handlers(void) {
    // 给 JVM 一个干净的信号处理起点（ART 在进程启动时注册过自己的处理器）。
    struct sigaction sa;
    memset(&sa, 0, sizeof(sa));
    for (int sig = SIGHUP; sig < NSIG; sig++) {
        // Android 对 SIGSEGV=SIG_DFL 会打警告，Pojav 用 SIG_IGN 绕过；JVM 随后会替换它。
        sa.sa_handler = (sig == SIGSEGV) ? SIG_IGN : SIG_DFL;
        sigaction(sig, &sa, NULL);
    }
}

static void append_ld_path(char *dst, size_t dstSize, const char *path, int *first) {
    if (path == NULL || path[0] == 0) return;
    if (!*first) {
        strncat(dst, ":", dstSize - strlen(dst) - 1);
    }
    strncat(dst, path, dstSize - strlen(dst) - 1);
    *first = 0;
}

// 把敏感参数值打码（accessToken 等），避免写进日志文件。
static int is_secret_arg(const char *arg) {
    return arg != NULL &&
           (strcmp(arg, "--accessToken") == 0 ||
            strcmp(arg, "--clientId") == 0 ||
            strcmp(arg, "--xuid") == 0 ||
            strcmp(arg, "--auth_session") == 0 ||
            strcmp(arg, "--auth_player_name") == 0);
}

static char *copy_jstring(JNIEnv *env, jstring value) {
    if (value == NULL) {
        return NULL;
    }
    const char *utf = (*env)->GetStringUTFChars(env, value, NULL);
    if (utf == NULL) {
        return NULL;
    }
    char *copy = strdup(utf);
    (*env)->ReleaseStringUTFChars(env, value, utf);
    return copy;
}

JNIEXPORT jint JNICALL
Java_cn_mcobs_obsmclauncher_game_VMLauncher_launch(
        JNIEnv *env, jclass clazz,
        jobjectArray jargs, jstring jJreHome, jstring jNativeLibDir,
        jstring jWorkDir, jstring jLogFile, jstring jVersion) {
    if (jargs == NULL) {
        return -1;
    }
    jint result = -1;
    char **argv = NULL;
    void *libjli = NULL;
    JLI_Launch_func *pJLI_Launch = NULL;
    int argc = (*env)->GetArrayLength(env, jargs);
    if (argc <= 0) {
        return -1;
    }

    char *jreHome = copy_jstring(env, jJreHome);
    char *nativeLibDir = copy_jstring(env, jNativeLibDir);
    char *workDir = copy_jstring(env, jWorkDir);
    char *logFile = copy_jstring(env, jLogFile);
    char *version = copy_jstring(env, jVersion);
    if (!jreHome || !nativeLibDir || !workDir) {
        LOGE("missing required paths");
        goto cleanup_strings;
    }

    // 1. 工作目录与日志重定向（在 dlopen 之前，JVM 及 loader 的输出才能进文件）
    if (workDir[0] != 0 && chdir(workDir) != 0) {
        LOGE("chdir(%s) failed: %s", workDir, strerror(errno));
    }
    int logFd = -1;
    if (logFile != NULL && logFile[0] != 0) {
        logFd = open(logFile, O_WRONLY | O_CREAT | O_APPEND, 0644);
        if (logFd >= 0) {
            dup2(logFd, STDOUT_FILENO);
            dup2(logFd, STDERR_FILENO);
            if (logFd > STDERR_FILENO) {
                close(logFd);
            }
        } else {
            LOGE("open logFile(%s) failed: %s", logFile, strerror(errno));
        }
    }

    dprintf(STDOUT_FILENO, "\n===== ObsMCLauncher Android game runtime =====\n");
    dprintf(STDOUT_FILENO, "jreHome: %s\nversion: %s\nworkDir: %s\n",
            jreHome, version ? version : "", workDir);

    // 2. 找到 JRE 架构库目录
    char archLibDir[4096] = {0};
    if (!find_arch_lib_dir(jreHome, archLibDir, sizeof(archLibDir))) {
        LOGE("cannot locate JRE arch lib dir under %s/lib", jreHome);
        dprintf(STDOUT_FILENO, "[ObsGame] cannot locate JRE arch lib dir\n");
        goto cleanup_strings;
    }
    LOGI("arch lib dir: %s", archLibDir);
    dprintf(STDOUT_FILENO, "archLibDir: %s\n", archLibDir);

    // 3. 环境变量：LD_LIBRARY_PATH / JAVA_HOME 等
    // 注意：OpenJDK 的 libjli 在 CreateExecutionEnvironment 里检查 LD_LIBRARY_PATH 是否以
    // "<jre>/lib/server"（libjvm.so 所在目录）开头；不是的话会尝试 re-exec java 二进制，
    // 在 Android 上必然 Permission denied。因此 libjvm 目录必须排在最前面。
    char jvmDir[4200];
    snprintf(jvmDir, sizeof(jvmDir), "%s/server", archLibDir);
    if (!dir_exists(jvmDir)) {
        snprintf(jvmDir, sizeof(jvmDir), "%s/client", archLibDir);
    }
    char ldPath[16384] = {0};
    int first = 1;
    append_ld_path(ldPath, sizeof(ldPath), jvmDir, &first);
    char jliDir[4200];
    snprintf(jliDir, sizeof(jliDir), "%s/jli", archLibDir);
    if (dir_exists(jliDir)) {
        append_ld_path(ldPath, sizeof(ldPath), jliDir, &first);
    }
    append_ld_path(ldPath, sizeof(ldPath), archLibDir, &first);
    char jreLib[4200];
    snprintf(jreLib, sizeof(jreLib), "%s/lib", jreHome);
    append_ld_path(ldPath, sizeof(ldPath), jreLib, &first);
    append_ld_path(ldPath, sizeof(ldPath), nativeLibDir, &first);
    append_ld_path(ldPath, sizeof(ldPath), "/system/lib64", &first);
    append_ld_path(ldPath, sizeof(ldPath), "/vendor/lib64", &first);
    append_ld_path(ldPath, sizeof(ldPath), "/system/lib", &first);
    append_ld_path(ldPath, sizeof(ldPath), "/vendor/lib", &first);

    setenv("LD_LIBRARY_PATH", ldPath, 1);
    setenv("JAVA_HOME", jreHome, 1);
    if (getenv("HOME") == NULL) {
        setenv("HOME", workDir, 1);
    }
    if (getenv("TMPDIR") == NULL) {
        setenv("TMPDIR", workDir, 1);
    }
    LOGI("LD_LIBRARY_PATH=%s", ldPath);

    // 4. 打印参数（敏感值打码）
    dprintf(STDOUT_FILENO, "argv[%d]:\n", argc);
    int redactNext = 0;
    for (int i = 0; i < argc; i++) {
        jstring js = (jstring)(*env)->GetObjectArrayElement(env, jargs, i);
        const char *utf = js ? (*env)->GetStringUTFChars(env, js, NULL) : NULL;
        if (utf != NULL) {
            if (redactNext) {
                dprintf(STDOUT_FILENO, "  [%d] ***\n", i);
                redactNext = 0;
            } else {
                dprintf(STDOUT_FILENO, "  [%d] %s\n", i, utf);
                if (is_secret_arg(utf)) {
                    redactNext = 1;
                }
            }
            (*env)->ReleaseStringUTFChars(env, js, utf);
        }
        if (js) (*env)->DeleteLocalRef(env, js);
    }
    dprintf(STDOUT_FILENO, "-------------------------------------------\n");

    // 5. 准备 argv
    argv = (char **)calloc((size_t) argc + 1, sizeof(char *));
    if (argv == NULL) {
        LOGE("out of memory for argv");
        goto cleanup_strings;
    }
    for (int i = 0; i < argc; i++) {
        jstring js = (jstring)(*env)->GetObjectArrayElement(env, jargs, i);
        argv[i] = js ? copy_jstring(env, js) : NULL;
        if (js) (*env)->DeleteLocalRef(env, js);
        if (argv[i] == NULL) {
            argv[i] = strdup("");
        }
    }

    // 6. 重置信号处理
    reset_signal_handlers();

    // 7. 预加载 JVM 及相关库（先 libjvm，再其余）
    char tmp[4600];
    snprintf(tmp, sizeof(tmp), "%s/server/libjvm.so", archLibDir);
    if (!file_exists(tmp)) {
        snprintf(tmp, sizeof(tmp), "%s/client/libjvm.so", archLibDir);
    }
    preload_so(tmp);
    preload_all_so(archLibDir);
    preload_if_exists(archLibDir, "libjava.so");
    preload_if_exists(archLibDir, "libverify.so");
    preload_if_exists(archLibDir, "libnet.so");
    preload_if_exists(archLibDir, "libnio.so");
    preload_if_exists(archLibDir, "libawt.so");
    preload_if_exists(archLibDir, "libawt_headless.so");
    preload_if_exists(archLibDir, "libfreetype.so");
    preload_if_exists(archLibDir, "libfontmanager.so");

    // 8. 加载 libjli（绝对路径优先，其次靠 LD_LIBRARY_PATH 按名查找）
    char jliPath[4200];
    snprintf(jliPath, sizeof(jliPath), "%s/jli/libjli.so", archLibDir);
    if (!file_exists(jliPath)) {
        snprintf(jliPath, sizeof(jliPath), "%s/libjli.so", archLibDir);
    }
    if (file_exists(jliPath)) {
        libjli = dlopen(jliPath, RTLD_LAZY | RTLD_GLOBAL);
    }
    if (libjli == NULL) {
        LOGW("dlopen(%s) failed: %s, retry by name", jliPath, dlerror());
        libjli = dlopen("libjli.so", RTLD_LAZY | RTLD_GLOBAL);
    }
    if (libjli == NULL) {
        snprintf(jliPath, sizeof(jliPath), "%s/libjli.so", jreLib);
        if (file_exists(jliPath)) {
            libjli = dlopen(jliPath, RTLD_LAZY | RTLD_GLOBAL);
        }
    }
    if (libjli == NULL) {
        LOGE("libjli load failed: %s", dlerror());
        dprintf(STDOUT_FILENO, "[ObsGame] libjli load failed\n");
        goto cleanup_argv;
    }

    pJLI_Launch = (JLI_Launch_func *) dlsym(libjli, "JLI_Launch");
    if (pJLI_Launch == NULL) {
        LOGE("dlsym(JLI_Launch) failed: %s", dlerror());
        dprintf(STDOUT_FILENO, "[ObsGame] JLI_Launch symbol not found\n");
        goto cleanup_argv;
    }

    LOGI("calling JLI_Launch (argc=%d, version=%s)", argc, version ? version : "");
    const char *fullVersion = (version != NULL && version[0] != 0) ? version : "unknown";
    result = pJLI_Launch(argc, argv,
                         0, NULL,
                         0, NULL,
                         fullVersion, fullVersion,
                         argv[0], argv[0],
                         JNI_FALSE, JNI_TRUE, JNI_FALSE, 0);
    LOGI("JLI_Launch returned %d", (int) result);
    dprintf(STDOUT_FILENO, "\n[ObsGame] JLI_Launch returned %d\n", (int) result);

cleanup_argv:
    if (argv != NULL) {
        for (int i = 0; i < argc; i++) {
            free(argv[i]);
        }
        free(argv);
    }
cleanup_strings:
    free(jreHome);
    free(nativeLibDir);
    free(workDir);
    free(logFile);
    free(version);
    return result;
}
