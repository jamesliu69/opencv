#pragma once
#include "inspector.h"

struct VpRoiVertex { double x, y; };
struct VpRoiShape {
    int kind, exclude, point_offset, point_count;
    double x, y, width, height, angle_degrees;
};

// Pixel centers are integers. Rectangle/ellipse are centered, dimensions are full sizes.
// Circle width is diameter; annulus width/height are outer/inner diameters.
// Line is a capsule of full stroke width; point is one integer pixel center.
// All boundaries are included; every geometry must fit the image's outer pixel edges.
VP_API int vp_roi_rasterize(int width, int height, const VpRoiShape* shapes, int shape_count,
    const VpRoiVertex* points, int point_count, void** output);
VP_API int vp_roi_validate(const VpRoiShape* shapes, int shape_count,
    const VpRoiVertex* points, int point_count);

// Fixed-coordinate Bright/Dark/GoldenDifference. Mask must be binary Mono8 and same size.
VP_API int vp_inspect_masked(const void* candidate, const void* reference, const VpOptions* options,
    const void* mask, int render, void** output);
