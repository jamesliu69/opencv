#pragma once
#include "inspector.h"

struct VpTemplateLocation {
    int x, y, width, height;
    double score, runner_up_score;
    int has_runner_up;
};
struct VpCaliper {
    double first_position, first_gradient, second_position, second_gradient, distance;
    int has_second;
};
struct VpPoint { float x, y; };
struct VpLineFit { double x, y, dx, dy, rms; };
struct VpCircleFit { double x, y, radius, rms; };

VP_API int vp_template_locate(const void* candidate, const void* reference, const VpRect* search_roi,
    const VpRect* reference_roi, double minimum_score, double minimum_peak_gap, VpTemplateLocation* output);
VP_API int vp_caliper_measure(const void* image, const VpRect* roi, int axis, int first_polarity,
    double minimum_gradient, int measure_pair, VpCaliper* output);
VP_API int vp_sample_radial_edges(const void* image, double center_x, double center_y,
    double minimum_radius, double maximum_radius, int ray_count, int polarity, double minimum_gradient,
    VpPoint* output, int capacity, int* output_count);
VP_API int vp_sample_band_edges(const void* image, const VpRect* roi, int axis, int polarity,
    double minimum_gradient, int stride, VpPoint* output, int capacity, int* output_count);
VP_API int vp_fit_line(const VpPoint* points, int count, VpLineFit* output);
VP_API int vp_fit_circle(const VpPoint* points, int count, VpCircleFit* output);
