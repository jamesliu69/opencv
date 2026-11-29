#pragma once
#include "inspector.h"
struct VpFeatureOptions {
    int detector, matcher, maximum_features, minimum_inliers;
    double ratio_threshold, minimum_inlier_ratio, maximum_reprojection_error;
};
struct VpFeatureLocation {
    int reference_features, candidate_features, matches, inliers;
    double inlier_ratio, rms_error_px, reference_coverage, candidate_coverage;
    double center_x, center_y, x0,y0,x1,y1,x2,y2,x3,y3;
    double h00,h01,h02,h10,h11,h12,h20,h21,h22;
};
// Global reference -> candidate pixel centers; corners are projected outer pixel edges.
VP_API int vp_feature_locate(const void* candidate,const void* reference,
    const VpRect* search_roi,const VpRect* reference_roi,const VpFeatureOptions* options,VpFeatureLocation* output);
