#pragma once
#include "inspector.h"

// 保持原始影像尺寸、座標與位元深度；每次回傳新影像，由 vp_image_release 釋放。
// ROI 外原樣保留，灰階／通道轉換限全圖。各參數語意見 VpPreprocessingKind。
enum class VpPreprocessingKind : int {
    Gray = 0, Blue = 1, Green = 2, Red = 3, BrightnessContrast = 4, Gamma = 5,
    Normalize = 6, GaussianBlur = 7, MedianBlur = 8, BilateralFilter = 9,
    Sharpen = 10, FixedThreshold = 11, Otsu = 12, AdaptiveMean = 13,
    AdaptiveGaussian = 14, Erode = 15, Dilate = 16, Open = 17, Close = 18,
    TopHat = 19, BlackHat = 20, Sobel = 21, Scharr = 22, Laplacian = 23, Canny = 24,
    HsvHue = 25, HsvSaturation = 26, HsvValue = 27,
    HlsHue = 28, HlsLightness = 29, HlsSaturation = 30,
    LabLightness = 31, LabA = 32, LabB = 33, LuvLightness = 34, LuvU = 35, LuvV = 36
};
VP_API int vp_preprocess(const void* image, const VpRect* roi, int kind, double parameter1,
    double parameter2, int kernel_size, void** output);

// Histogram channel: 0=gray/native mono, 1=B, 2=G, 3=R.
// Uniform bins cover [0,2^depth), bins power-of-two <= 2^depth.
// Exact integer counts; caller provides exactly bins int64 slots.
VP_API int vp_image_histogram(const void* image, const VpRect* roi, int channel,
    int bins, int64_t* counts, int capacity);
