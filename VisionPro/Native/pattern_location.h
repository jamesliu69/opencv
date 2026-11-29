#pragma once
#include "inspector.h"

struct VpPatternOptions {
    double minimum_angle, maximum_angle, angle_step;
    double minimum_scale, maximum_scale, scale_step;
    double minimum_score, minimum_peak_gap;
};
struct VpPatternLocation {
    double center_x, center_y, angle_degrees, scale, score, runner_up_score;
    double x0, y0, x1, y1, x2, y2, x3, y3;
    double m00, m01, m02, m10, m11, m12;
    int has_runner_up;
};

// Coordinates are original image pixel centers; corners describe the outer pixel edges.
// Positive angle is counterclockwise in the image (OpenCV convention).
VP_API int vp_pattern_locate(const void* candidate, const void* reference,
    const VpRect* search_roi, const VpRect* reference_roi,
    const VpPatternOptions* options, VpPatternLocation* output);
