#pragma once
#include "inspector.h"

// Additive ABI 2 exports. Retain an independent cv::Mat header for immutable shared samples.
VP_API int vp_image_retain(const void* image, void** output);
VP_API int vp_read_pixel(const void* image, int x, int y, int* depth, int* channels,
    uint16_t* b, uint16_t* g, uint16_t* r);
