#pragma once
#include "inspector.h"

struct VpCalibrationBoard {
    int kind, columns, rows, dictionary;
    double square, marker;
};

// 1 symmetric circle grid, 2 asymmetric circle grid, 3 ChArUco.
// ChArUco dimensions count inner corners (squares = columns+1, rows+1).
// All detections require the full grid; ChArUco corners are ordered by corner ID.
VP_API int vp_calibration_board_detect(const void* image, const VpCalibrationBoard* board,
    float* xy, int capacity, int* found);
VP_API int vp_calibration_board_solve(const VpCalibrationBoard* board,
    const float* xy, int xy_count, int views, int width, int height,
    double* matrix, double* distortion, double* rms, double* errors);
