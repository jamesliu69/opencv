#pragma once
#include "inspector.h"

// 面積為前景像素數；其餘特徵描述最大物件的外輪廓。
struct VpBlobAnalysis {
    int count, total_area_px, largest_area_px, x, y, width, height, hole_count;
    double centroid_x, centroid_y, perimeter_px, circularity, rectangularity, solidity, aspect_ratio;
};
struct VpShapeMeasurement {
    double center_x, center_y, major_px, minor_px, angle_degrees, rms_error_px;
};
struct VpColorDifference { double mean_delta_e, maximum_delta_e; };
// Hierarchy describes all qualifying foreground components. Geometry describes the largest one.
// Invalid/clipped geometry and non-unique box orientation have explicit validity flags.
struct VpContourDetails {
    int contour_count, hierarchy_depth, geometry_valid, angle_valid;
    int hull_vertices, approximation_vertices, defect_count, reserved;
    double hull_area_px, hull_perimeter_px, rotated_center_x, rotated_center_y;
    double rotated_major_px, rotated_minor_px, rotated_angle_degrees, maximum_defect_depth_px;
};

// threshold 為原始灰階 DN；dark=0: > threshold；dark=1: <= threshold。
// stage: 0=二值遮罩、1=面積篩選遮罩、2=篩選後輪廓；輸出由 vp_image_release 釋放。
// detected_roi 可為空，否則回傳候選聯集加 1 px 邊距且受搜尋 ROI 限制的外框。
VP_API int vp_segmentation_preview(const void* image, const VpRect* roi, double threshold,
    int dark, int minimum_area, int maximum_area, int stage, VpRect* detected_roi, void** output);
VP_API int vp_analyze_blobs(const void* image, const VpRect* roi, double threshold,
    int dark, int minimum_area, VpBlobAnalysis* output);
VP_API int vp_analyze_contour_details(const void* image, const VpRect* roi, double threshold,
    int dark, int minimum_area, VpContourDetails* output);
// kind: 0=Line, 1=Circle, 2=Ellipse; 所有幾何座標為原始影像像素。
VP_API int vp_measure_shape(const void* image, const VpRect* roi, double threshold,
    int dark, int minimum_area, int kind, VpShapeMeasurement* output);
// 相同尺寸與深度的 BGR 影像，依 ROI 逐像素比較 sRGB D65 CIE76。
VP_API int vp_color_difference(const void* candidate, const void* reference,
    const VpRect* roi, VpColorDifference* output);
