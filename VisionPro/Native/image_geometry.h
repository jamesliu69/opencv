#pragma once
#include "inspector.h"

// Independent engineering transforms; never used in production inspection.
enum class VpGeometryKind : int { Resize=0, Rotate=1, Flip=2, Crop=3, Affine=4, Perspective=5 };
enum class VpGeometryInterpolation : int { Nearest=0, Linear=1 };
enum class VpGeometryFlip : int { Horizontal=0, Vertical=1, Both=2 };
struct VpGeometryOptions {
    int kind, width, height, x, y, interpolation, flip;
    double degrees;
};
// Matrix is row-major source pixel center -> destination pixel center, 6 or 9 values.
// Other operations require matrix_count=0. Constant border is zero in the source DN range.
VP_API int vp_geometry_transform(const void* image, const VpGeometryOptions* options,
    const double* matrix, int matrix_count, void** output);

// Owned PNG buffer; preserves 8/16-bit Mono/BGR. Release using vp_geometry_png_release.
VP_API int vp_geometry_png(const void* image, void** output, int* length);
VP_API int vp_geometry_png_copy(const void* encoded, unsigned char* bytes, int capacity);
VP_API void vp_geometry_png_release(void* encoded);
