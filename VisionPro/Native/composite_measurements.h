#pragma once
#include "inspector.h"
#include "measurement_tools.h"

struct VpRingMeasurement {
    VpCircleFit outer, inner;
    double concentricity_px, minimum_wall_px, maximum_wall_px;
};

// Exactly one qualifying, unclipped connected component with one enclosed hole.
// Fits the outer and hole contour sample centers, not a subpixel material boundary.
VP_API int vp_measure_ring(const void* image, const VpRect* roi, double threshold, int dark,
    int minimum_area, double maximum_rms_px, VpRingMeasurement* output);

// Contour 0 = exterior, remaining contours = holes. Original pixel coordinates.
// Polygon area uses contour pixel centers, not foreground pixel count.
VP_API int vp_composite_contours(const void* image, const VpRect* roi, double threshold, int dark,
    int minimum_area, void** output, int* contour_count);
VP_API int vp_composite_contour_info(const void* contours, int index, int* point_count, double* area_px2);
VP_API int vp_composite_contour_copy(const void* contours, int index, VpPoint* points, int capacity);
VP_API void vp_composite_contours_release(void* contours);
