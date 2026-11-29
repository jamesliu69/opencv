#pragma once
#include "inspector.h"

// Gray values are raw unsigned digital numbers (DN). The focus metric is
// population variance of the 4-neighbor Laplacian (DN², unit pixel spacing).
struct VpQuality {
    double mean, standard_deviation, minimum, maximum, laplacian_variance;
    int bit_depth;
};

struct VpQrItem {
    float x0, y0, x1, y1, x2, y2, x3, y3;
    int text_length;
};

VP_API int vp_quality_measure(const void* image, const VpRect* roi, VpQuality* output);
VP_API int vp_qr_detect(const void* image, const VpRect* roi, void** output);
VP_API int vp_qr_count(const void* result, int* count);
VP_API int vp_qr_item(const void* result, int index, VpQrItem* output);
VP_API int vp_qr_text(const void* result, int index, unsigned char* buffer, int capacity);
VP_API void vp_qr_release(void* result);
