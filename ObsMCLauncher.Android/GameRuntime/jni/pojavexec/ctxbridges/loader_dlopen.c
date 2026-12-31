#include <dlfcn.h>
#include <stdio.h>

// Simplified from Amethyst's loader_dlopen.c: no androidnsbypass dependency.
void* loader_dlopen(char* primaryName, char* secondaryName, int flags) {
    void* h = NULL;
    if (primaryName != NULL) h = dlopen(primaryName, flags);
    if (h == NULL && secondaryName != NULL) h = dlopen(secondaryName, flags);
    if (h == NULL) printf("%s\n", dlerror());
    return h;
}
