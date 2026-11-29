#pragma once
#include "inspector.h"

// 每筆為 pixel x/y 與同一實體平面的 world x/y (mm)，double 保留次像素。
struct VpPlanarPair { double pixel_x, pixel_y, world_x, world_y; };
struct VpPlanarFit {
    double matrix[9]; // row-major homogeneous pixel -> world mm
    double rms_mm, maximum_error_mm;
};
VP_API int vp_planar_solve(int width, int height, const VpPlanarPair* points, int count, VpPlanarFit* output);
