// 阶段 2.1 渲染自检：在 :game 进程里把 SurfaceView 的 Surface 接到 EGL + GLES2，
// 原生线程循环清屏换色。验证 Surface/EGL 生命周期与 :game 进程的图形能力，
// 后续由 GLFW 桩 + GL4ES 替换这里的演示渲染。
#include <jni.h>
#include <android/log.h>
#include <android/native_window.h>
#include <android/native_window_jni.h>
#include <EGL/egl.h>
#include <GLES2/gl2.h>
#include <pthread.h>
#include <stdint.h>
#include <unistd.h>

#define TAG "ObsEglSurface"
#define LOGI(...) __android_log_print(ANDROID_LOG_INFO, TAG, __VA_ARGS__)
#define LOGW(...) __android_log_print(ANDROID_LOG_WARN, TAG, __VA_ARGS__)
#define LOGE(...) __android_log_print(ANDROID_LOG_ERROR, TAG, __VA_ARGS__)

static pthread_mutex_t g_lock = PTHREAD_MUTEX_INITIALIZER;
static pthread_t g_thread;
static int g_thread_valid = 0;
static volatile int g_running = 0;
static ANativeWindow *g_window = NULL;
static int g_width = 0;
static int g_height = 0;

static void *render_main(void *arg) {
    (void) arg;
    EGLDisplay display = eglGetDisplay(EGL_DEFAULT_DISPLAY);
    if (display == EGL_NO_DISPLAY) {
        LOGE("eglGetDisplay failed");
        return NULL;
    }
    EGLint major = 0, minor = 0;
    if (!eglInitialize(display, &major, &minor)) {
        LOGE("eglInitialize failed: 0x%x", eglGetError());
        return NULL;
    }
    LOGI("EGL %d.%d initialized", major, minor);

    const EGLint configAttribs[] = {
            EGL_RENDERABLE_TYPE, EGL_OPENGL_ES2_BIT,
            EGL_SURFACE_TYPE, EGL_WINDOW_BIT,
            EGL_RED_SIZE, 8,
            EGL_GREEN_SIZE, 8,
            EGL_BLUE_SIZE, 8,
            EGL_ALPHA_SIZE, 8,
            EGL_DEPTH_SIZE, 16,
            EGL_NONE
    };
    EGLConfig config = NULL;
    EGLint numConfigs = 0;
    if (!eglChooseConfig(display, configAttribs, &config, 1, &numConfigs) || numConfigs < 1) {
        LOGE("eglChooseConfig failed: 0x%x", eglGetError());
        eglTerminate(display);
        return NULL;
    }

    EGLint nativeFormat = 0;
    eglGetConfigAttrib(display, config, EGL_NATIVE_VISUAL_ID, &nativeFormat);
    ANativeWindow_setBuffersGeometry(g_window, 0, 0, nativeFormat);

    EGLSurface surface = eglCreateWindowSurface(display, config, g_window, NULL);
    if (surface == EGL_NO_SURFACE) {
        LOGE("eglCreateWindowSurface failed: 0x%x", eglGetError());
        eglTerminate(display);
        return NULL;
    }
    const EGLint ctxAttribs[] = {EGL_CONTEXT_CLIENT_VERSION, 2, EGL_NONE};
    EGLContext context = eglCreateContext(display, config, EGL_NO_CONTEXT, ctxAttribs);
    if (context == EGL_NO_CONTEXT) {
        LOGE("eglCreateContext failed: 0x%x", eglGetError());
        eglDestroySurface(display, surface);
        eglTerminate(display);
        return NULL;
    }
    if (!eglMakeCurrent(display, surface, surface, context)) {
        LOGE("eglMakeCurrent failed: 0x%x", eglGetError());
        eglDestroyContext(display, context);
        eglDestroySurface(display, surface);
        eglTerminate(display);
        return NULL;
    }

    LOGI("GL ready: vendor=%s renderer=%s version=%s size=%dx%d",
         glGetString(GL_VENDOR), glGetString(GL_RENDERER), glGetString(GL_VERSION),
         g_width, g_height);

    int frame = 0;
    while (g_running) {
        glViewport(0, 0, g_width, g_height);
        float t = (float) (frame % 120) / 120.0f;
        glClearColor(t, 0.9f - 0.7f * t, 0.25f + 0.3f * t, 1.0f);
        glClear(GL_COLOR_BUFFER_BIT);
        eglSwapBuffers(display, surface);
        frame++;
        if ((frame % 120) == 0) {
            LOGI("rendered %d frames", frame);
        }
        usleep(33000);
    }

    LOGI("render loop stopped after %d frames", frame);
    eglMakeCurrent(display, EGL_NO_SURFACE, EGL_NO_SURFACE, EGL_NO_CONTEXT);
    eglDestroySurface(display, surface);
    eglDestroyContext(display, context);
    eglTerminate(display);
    return NULL;
}

extern "C" {

JNIEXPORT void JNICALL
Java_cn_mcobs_obsmclauncher_game_GameActivity_nativeEglAttach(
        JNIEnv *env, jobject thiz, jobject surface, jint width, jint height) {
    (void) thiz;
    pthread_mutex_lock(&g_lock);
    if (g_thread_valid) {
        g_running = 0;
        pthread_join(g_thread, NULL);
        g_thread_valid = 0;
    }
    if (g_window != NULL) {
        ANativeWindow_release(g_window);
        g_window = NULL;
    }
    ANativeWindow *window = ANativeWindow_fromSurface(env, surface);
    if (window == NULL) {
        LOGE("ANativeWindow_fromSurface returned NULL");
        pthread_mutex_unlock(&g_lock);
        return;
    }
    g_window = window;
    g_width = width > 0 ? width : 1;
    g_height = height > 0 ? height : 1;
    g_running = 1;
    if (pthread_create(&g_thread, NULL, render_main, NULL) != 0) {
        LOGE("pthread_create failed");
        g_running = 0;
        ANativeWindow_release(g_window);
        g_window = NULL;
    } else {
        g_thread_valid = 1;
    }
    pthread_mutex_unlock(&g_lock);
}

JNIEXPORT void JNICALL
Java_cn_mcobs_obsmclauncher_game_GameActivity_nativeEglDetach(
        JNIEnv *env, jobject thiz) {
    (void) env;
    (void) thiz;
    pthread_mutex_lock(&g_lock);
    g_running = 0;
    if (g_thread_valid) {
        pthread_join(g_thread, NULL);
        g_thread_valid = 0;
    }
    if (g_window != NULL) {
        ANativeWindow_release(g_window);
        g_window = NULL;
    }
    pthread_mutex_unlock(&g_lock);
}

} // extern "C"
