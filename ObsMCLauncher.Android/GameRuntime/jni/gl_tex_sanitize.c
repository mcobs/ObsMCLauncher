// ObsMCLauncher Android 游戏运行时 —— 桌面 GL -> GLES 驱动调用的安全封装层。
// 作为 -Dorg.lwjgl.opengl.libname 指向的库被 LWJGL 加载（DT_NEEDED 挂 libmobileglues.so，
// 未在本文件导出的 gl* 符号由动态链接器经依赖项自动转发给 MobileGlues）。
//
// 解决的问题：MobileGlues 拦截 MC 的 GL_UNPACK_ROW_LENGTH / SKIP_ROWS / SKIP_PIXELS 到自身镜像，
// 在 PBO 纹理转换结束后又把镜像里的非零值写回底层 GLES；随后 MC 的 TextureUtil.prepareImage
// 调用 glTexImage2D(..., pixels=NULL) 分配空纹理存储，MobileGlues 对“无像素数据”的调用不做
// pixelStore 清理直接透传。部分 GLES 驱动/模拟器编码器（GL2Encoder::s_glTexImage2D）会把
// NULL + skipByteSize 当作源指针 memmove，造成 Render thread SIGSEGV。
//
// 本封装在 pixels == NULL 且真实 GLES 驱动未绑定 PBO 时，先把驱动侧 UNPACK 偏移/行宽清零再
// 调用 MobileGlues 的原始入口；不影响 MG 自身的 unpack 镜像，也不改变后续 PBO/子块上传语义。

#include <dlfcn.h>
#include <stdint.h>
#include <stdio.h>
#include <android/log.h>

#define LOG_TAG "ObsGLBridge"
#define LOGI(...) __android_log_print(ANDROID_LOG_INFO, LOG_TAG, __VA_ARGS__)
#define LOGE(...) __android_log_print(ANDROID_LOG_ERROR, LOG_TAG, __VA_ARGS__)

#define GL_TEXTURE_2D 0x0DE1
#define GL_PIXEL_UNPACK_BUFFER_BINDING 0x88EF
#define GL_UNPACK_ROW_LENGTH 0x0CF2
#define GL_UNPACK_SKIP_PIXELS 0x0CF3
#define GL_UNPACK_SKIP_ROWS 0x0CF4
#define GL_UNPACK_IMAGE_HEIGHT 0x806E
#define GL_UNPACK_SKIP_IMAGES 0x806D

typedef void (*TexImage2DFn)(unsigned int target, int level, int internalformat,
                             int width, int height, int border, unsigned int format,
                             unsigned int type, const void* pixels);
typedef void (*TexImage3DFn)(unsigned int target, int level, int internalformat,
                             int width, int height, int depth, int border, unsigned int format,
                             unsigned int type, const void* pixels);
typedef void (*GlGetIntegervFn)(unsigned int pname, int* data);
typedef void (*GlPixelStoreiFn)(unsigned int pname, int param);

static TexImage2DFn s_mg_glTexImage2D = NULL;
static TexImage3DFn s_mg_glTexImage3D = NULL;
static GlGetIntegervFn s_driver_glGetIntegerv = NULL;
static GlPixelStoreiFn s_driver_glPixelStorei = NULL;

static void reset_driver_unpack_state_if_unbound(void) {
    if (s_driver_glGetIntegerv == NULL || s_driver_glPixelStorei == NULL) {
        return;
    }
    int unpack_pbo = 0;
    s_driver_glGetIntegerv(GL_PIXEL_UNPACK_BUFFER_BINDING, &unpack_pbo);
    if (unpack_pbo != 0) {
        return; // 驱动层确实绑着 PBO 时，NULL 代表 PBO 内偏移 0，交由 MobileGlues 正常处理
    }
    s_driver_glPixelStorei(GL_UNPACK_ROW_LENGTH, 0);
    s_driver_glPixelStorei(GL_UNPACK_SKIP_PIXELS, 0);
    s_driver_glPixelStorei(GL_UNPACK_SKIP_ROWS, 0);
    s_driver_glPixelStorei(GL_UNPACK_IMAGE_HEIGHT, 0);
    s_driver_glPixelStorei(GL_UNPACK_SKIP_IMAGES, 0);
}

__attribute__((visibility("default")))
void glTexImage2D(unsigned int target, int level, int internalformat,
                  int width, int height, int border, unsigned int format,
                  unsigned int type, const void* pixels) {
    if (pixels == NULL) {
        reset_driver_unpack_state_if_unbound();
    }
    s_mg_glTexImage2D(target, level, internalformat, width, height, border, format, type, pixels);
}

__attribute__((visibility("default")))
void glTexImage3D(unsigned int target, int level, int internalformat,
                  int width, int height, int depth, int border, unsigned int format,
                  unsigned int type, const void* pixels) {
    if (pixels == NULL) {
        reset_driver_unpack_state_if_unbound();
    }
    s_mg_glTexImage3D(target, level, internalformat, width, height, depth, border, format, type, pixels);
}

__attribute__((constructor))
static void init_gl_bridge(void) {
    void* mg = dlopen("libmobileglues.so", RTLD_NOW | RTLD_LOCAL);
    if (mg == NULL) {
        LOGE("failed to dlopen libmobileglues.so: %s", dlerror());
        return;
    }
    s_mg_glTexImage2D = (TexImage2DFn) dlsym(mg, "glTexImage2D");
    s_mg_glTexImage3D = (TexImage3DFn) dlsym(mg, "glTexImage3D");

    // 从系统 libGLESv2.so 直接 dlsym 拿到的是驱动分发表入口，而不是 MobileGlues 导出的同名函数
    void* sys_gles = dlopen("libGLESv2.so", RTLD_NOW | RTLD_LOCAL);
    if (sys_gles != NULL) {
        s_driver_glGetIntegerv = (GlGetIntegervFn) dlsym(sys_gles, "glGetIntegerv");
        s_driver_glPixelStorei = (GlPixelStoreiFn) dlsym(sys_gles, "glPixelStorei");
    }
    if (s_mg_glTexImage2D == NULL || s_mg_glTexImage3D == NULL || s_driver_glPixelStorei == NULL) {
        LOGE("GL bridge symbol resolution incomplete: mgTex2D=%p mgTex3D=%p drvGetInt=%p drvPixelStore=%p",
             (void*) s_mg_glTexImage2D, (void*) s_mg_glTexImage3D,
             (void*) s_driver_glGetIntegerv, (void*) s_driver_glPixelStorei);
    } else {
        LOGI("OpenGL texture upload bridge ready (MobileGlues behind libobs_gl_bridge)");
    }
}
