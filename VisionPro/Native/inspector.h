#pragma once
#include <cstdint>

#ifdef _WIN32
#ifdef WorkbenchVision_EXPORTS
#define VP_API extern "C" __declspec(dllexport)
#else
#define VP_API extern "C" __declspec(dllimport)
#endif
#else
#define VP_API extern "C" __attribute__((visibility("default")))
#endif

struct VpRect { int x, y, width, height; };
struct VpOptions {
    int kind, threshold, min_area, min_count, max_count, max_item_area, alignment, morphology, kernel_size;
};
struct VpFinding { int x, y, width, height, area; };

VP_API int vp_abi_version();
VP_API const char* vp_error();
VP_API int vp_open(const unsigned char* bytes, int length, void** output);
VP_API int vp_samples(const unsigned char* bytes, int length, int width, int height,
    int stride, int format, void** output);
VP_API void vp_image_release(void* image);
VP_API int vp_image_info(const void* image, int* width, int* height, int* depth, int* channels, int* stride);
VP_API int vp_preview(const void* image, unsigned char* output, int length, int stride);
VP_API int vp_inspect(const void* candidate, const void* reference, const VpOptions* options,
    const VpRect* roi, int render, void** output);
VP_API int vp_result_info(const void* result, int* passed, int* count);
VP_API const char* vp_result_note(const void* result);
VP_API int vp_result_findings(const void* result, VpFinding* output, int capacity);
VP_API int vp_result_overlay(const void* result, void** output);
VP_API void vp_result_release(void* result);
