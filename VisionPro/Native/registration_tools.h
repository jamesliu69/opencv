#pragma once
#include "inspector.h"

// All coordinates are original image coordinates, mapping reference to candidate.
// Maximum shift limits each component at every ROI corner. Confidence is the
// final independently measured normalized grayscale correlation on a valid core.
struct VpRegistrationResult {
    double m00, m01, m02, m10, m11, m12;
    double center_offset_x, center_offset_y, correlation, phase_response, peak_gap;
};

// mode: 0 = phase correlation, 1 = ECC translation, 2 = ECC affine.
// Same-sized images, same bit depth; ROI is shared. Failure leaves output zero.
VP_API int vp_register_images(const void* candidate, const void* reference, const VpRect* roi,
    int mode, int maximum_shift_px, double minimum_correlation, double minimum_peak_gap,
    double minimum_phase_response, VpRegistrationResult* output);
