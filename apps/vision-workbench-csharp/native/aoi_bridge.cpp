#include "bridge_support.h"
#include <opencv2/video/tracking.hpp>
#include <algorithm>
#include <cmath>
#include <cstring>
#include <iomanip>
#include <memory>
#include <sstream>
#include <tuple>
#include <vector>

namespace {
// 以固定大小整數傳遞原圖 ROI、分割配方及連通元件，供 C# P/Invoke 使用。
struct AoiRect { int x, y, width, height; };
struct AoiOptions {
    int mode, alignment, threshold, min_area, min_count, max_count;
    int max_item_area, morphology, kernel_size;
};
struct AoiFinding { int roi, x, y, width, height, area; };
struct AoiResult {
    cv::Mat overlay;
    std::vector<AoiFinding> items;
    bool passed = true;
    int dx = 0, dy = 0;
    double response = 0;
    std::string note;
};
struct Alignment {
    cv::Mat image, valid;
    int dx = 0, dy = 0;
    double response = 0;
    std::string note;
};

// 在運算邊界拒絕不合法的輸入，讓 guard 將錯誤交回介面。
void require(bool condition, const std::string& message) {
    if (!condition) throw std::invalid_argument(message);
}

// 確認灰階樣本含紋理，避免相位相關或正規化相關對常數影像產生假成功。
bool textured(const cv::Mat& image) {
    cv::Scalar average, deviation;
    cv::meanStdDev(image, average, deviation);
    return deviation[0] > 0;
}

// 保留 Python 的整數平移、有效重疊、相位與相關性門檻。
Alignment translate(const cv::Mat& reference, const cv::Mat& candidate) {
    require(reference.size() == candidate.size(), "reference and candidate must have the same image size");
    require(std::min(reference.cols, reference.rows) >= 16, "images must be at least 16 pixels wide and high");
    cv::Mat first_gray = vw::gray(reference), second_gray = vw::gray(candidate);
    require(textured(first_gray) && textured(second_gray), "alignment requires textured images");
    cv::Mat first, second, window;
    first_gray.convertTo(first, CV_32F);
    second_gray.convertTo(second, CV_32F);
    first -= cv::mean(first)[0];
    second -= cv::mean(second)[0];
    cv::createHanningWindow(window, reference.size(), CV_32F);
    Alignment result;
    cv::Point2d shift = cv::phaseCorrelate(first, second, window, &result.response);
    require(std::isfinite(shift.x) && std::isfinite(shift.y) && std::isfinite(result.response) && result.response >= .5,
        "alignment confidence is too weak for a reliable translation");
    result.dx = static_cast<int>(std::nearbyint(shift.x));
    result.dy = static_cast<int>(std::nearbyint(shift.y));
    require(std::abs(result.dx) <= reference.cols / 4 && std::abs(result.dy) <= reference.rows / 4,
        "alignment exceeds the supported translation range (one quarter of each dimension)");
    const int left = std::max(0, -result.dx), top = std::max(0, -result.dy);
    const int right = std::min(reference.cols, reference.cols - result.dx);
    const int bottom = std::min(reference.rows, reference.rows - result.dy);
    cv::Rect bounds(left, top, right - left, bottom - top);
    cv::Rect moving(left + result.dx, top + result.dy, bounds.width, bounds.height);
    require(textured(first_gray(bounds)) && textured(second_gray(moving)), "alignment has no textured matching overlap");
    cv::Mat correlation;
    cv::matchTemplate(first_gray(bounds), second_gray(moving), correlation, cv::TM_CCOEFF_NORMED);
    const double confidence = correlation.at<float>(0, 0);
    require(std::isfinite(confidence) && confidence >= .8, "alignment is unsupported or has insufficient matching overlap");
    result.image = reference.clone();
    candidate(moving).copyTo(result.image(bounds));
    result.valid = cv::Mat::zeros(reference.size(), CV_8U);
    result.valid(bounds).setTo(255);
    result.response = std::min(1.0, result.response);
    std::ostringstream note;
    note << u8"平移 (" << std::showpos << result.dx << ", " << result.dy << std::noshowpos
         << u8") px，配準回應 " << std::fixed << std::setprecision(2) << result.response;
    result.note = note.str();
    return result;
}

// 以 ECC 補償小角度剛體變換，僅接受完全有效的插值像素。
Alignment rigid(const cv::Mat& reference, const cv::Mat& candidate) {
    cv::Mat first = vw::gray(reference), second = vw::gray(candidate);
    require(std::min(reference.cols, reference.rows) >= 16 && textured(first) && textured(second),
        u8"旋轉配準需要至少 16×16 且具有紋理的圖片。");
    cv::Mat matrix = cv::Mat::eye(2, 3, CV_32F);
    double confidence;
    try {
        confidence = cv::findTransformECC(first, second, matrix, cv::MOTION_EUCLIDEAN,
            cv::TermCriteria(cv::TermCriteria::EPS | cv::TermCriteria::COUNT, 150, 1e-5));
    } catch (const cv::Exception&) {
        throw std::invalid_argument(u8"旋轉配準無法收斂，請檢查基準圖與視角。");
    }
    require(std::isfinite(confidence) && confidence >= .8 && cv::checkRange(matrix), u8"旋轉配準相似度不足。");
    const double angle = std::atan2(matrix.at<float>(1, 0), matrix.at<float>(0, 0)) * 180 / CV_PI;
    const double cx = reference.cols / 2.0, cy = reference.rows / 2.0;
    const double dx = matrix.at<float>(0, 0) * cx + matrix.at<float>(0, 1) * cy + matrix.at<float>(0, 2) - cx;
    const double dy = matrix.at<float>(1, 0) * cx + matrix.at<float>(1, 1) * cy + matrix.at<float>(1, 2) - cy;
    require(std::abs(angle) <= 10 && std::abs(dx) <= reference.cols / 4.0 && std::abs(dy) <= reference.rows / 4.0,
        u8"旋轉配準超出 10° 或單軸四分之一圖幅。");
    Alignment result;
    const int flags = cv::INTER_LINEAR | cv::WARP_INVERSE_MAP;
    cv::warpAffine(candidate, result.image, matrix, reference.size(), flags);
    cv::Mat full(reference.size(), CV_32F, cv::Scalar(1)), warped;
    cv::warpAffine(full, warped, matrix, reference.size(), flags);
    cv::compare(warped, 1.0, result.valid, cv::CMP_EQ);
    cv::Mat invalid;
    cv::bitwise_not(result.valid, invalid);
    reference.copyTo(result.image, invalid);
    std::ostringstream note;
    note << u8"旋轉 " << std::showpos << std::fixed << std::setprecision(2) << angle << std::noshowpos
         << u8"°，ECC " << std::setprecision(3) << confidence;
    result.response = confidence;
    result.note = note.str();
    return result;
}

// 使用各色彩通道的最大差值，以免灰階轉換抵銷色彩缺陷。
cv::Mat difference(const cv::Mat& reference, const cv::Mat& candidate) {
    cv::Mat delta, values;
    cv::absdiff(reference, candidate, delta);
    std::vector<cv::Mat> channels;
    cv::split(delta, channels);
    cv::max(channels[0], channels[1], values);
    cv::max(values, channels[2], values);
    return values;
}

// 檢查 ROI 的原圖界線，使用 64 位元加法避免外部座標溢位。
cv::Rect checked_rect(const AoiRect& roi, const cv::Size& size) {
    require(roi.x >= 0 && roi.y >= 0 && roi.width > 0 && roi.height > 0 &&
        static_cast<int64_t>(roi.x) + roi.width <= size.width &&
        static_cast<int64_t>(roi.y) + roi.height <= size.height,
        u8"檢區須為正尺寸且完整位於影像範圍。");
    return cv::Rect(roi.x, roi.y, roi.width, roi.height);
}

// 量測局部遮罩的八連通像素並將結果轉回參考圖座標。
void findings(AoiResult& result, const cv::Mat& mask, const cv::Rect& zone, int number, int min_area, cv::Scalar color) {
    cv::Mat labels, stats, centers;
    const int count = cv::connectedComponentsWithStats(mask, labels, stats, centers, 8);
    for (int i = 1; i < count; ++i) {
        const int area = stats.at<int>(i, cv::CC_STAT_AREA);
        if (area < min_area) continue;
        AoiFinding item{number, zone.x + stats.at<int>(i, cv::CC_STAT_LEFT), zone.y + stats.at<int>(i, cv::CC_STAT_TOP),
            stats.at<int>(i, cv::CC_STAT_WIDTH), stats.at<int>(i, cv::CC_STAT_HEIGHT), area};
        result.items.push_back(item);
        cv::rectangle(result.overlay, cv::Rect(item.x, item.y, item.width, item.height), color, 1);
    }
}

// 驗證原生配方範圍；C# JSON 驗證外仍保留 P/Invoke 邊界防護。
void validate(const AoiOptions& p) {
    require(p.mode >= 0 && p.mode <= 2 && p.alignment >= 0 && p.alignment <= 2 &&
        p.threshold >= 0 && p.threshold <= 255 && p.min_area >= 1 && p.min_count >= 0 &&
        (p.max_count == -1 || p.max_count >= p.min_count) &&
        (p.max_item_area == -1 || p.max_item_area >= p.min_area) && p.morphology >= 0 && p.morphology <= 2 &&
        p.kernel_size >= 3 && p.kernel_size <= 31 && p.kernel_size % 2 == 1, u8"配方欄位無效。");
}
}

// 執行亮區、暗區或已配準差異檢測，回傳由呼叫端釋放的結果物件。
VW_API int vw_aoi_inspect(const void* candidate_handle, const void* reference_handle, const AoiOptions* options,
    const AoiRect* rois, int roi_count, void** output) {
    return vw::guard([&] {
        require(options && output && roi_count >= 0 && (roi_count == 0 || rois), u8"檢測參數無效。");
        *output = nullptr;
        const AoiOptions& p = *options;
        validate(p);
        cv::Mat candidate = vw::bgr(vw::image(candidate_handle)), values, valid;
        auto result = std::make_unique<AoiResult>();
        if (p.mode == 0) {
            cv::Mat reference = vw::bgr(vw::image(reference_handle));
            require(reference.size() == candidate.size(), u8"基準圖和待測圖的寬高須相同。");
            Alignment alignment;
            if (p.alignment == 1) alignment = translate(reference, candidate);
            else if (p.alignment == 2) alignment = rigid(reference, candidate);
            else {
                alignment.image = candidate.clone();
                alignment.valid = cv::Mat(candidate.size(), CV_8U, cv::Scalar(255));
                alignment.note = u8"固定位置比對";
            }
            result->overlay = alignment.image;
            result->dx = alignment.dx; result->dy = alignment.dy; result->response = alignment.response;
            result->note = alignment.note;
            valid = alignment.valid;
            values = difference(reference, result->overlay);
        } else {
            values = vw::gray(candidate);
            valid = cv::Mat(candidate.size(), CV_8U, cv::Scalar(255));
            result->overlay = candidate.clone();
            result->note = p.mode == 1 ? u8"亮區分割" : u8"暗區分割";
        }
        cv::Mat mask;
        cv::threshold(values, mask, p.threshold, 255, p.mode == 2 ? cv::THRESH_BINARY_INV : cv::THRESH_BINARY);
        std::vector<cv::Rect> zones;
        if (roi_count == 0) zones.emplace_back(0, 0, candidate.cols, candidate.rows);
        for (int i = 0; i < roi_count; ++i) {
            const auto zone = checked_rect(rois[i], candidate.size());
            for (const auto& previous : zones) require((zone & previous).area() == 0, u8"檢區彼此重疊，請移除重疊範圍以避免重複計數。");
            zones.push_back(zone);
        }
        for (size_t i = 0; i < zones.size(); ++i) {
            const auto zone = zones[i];
            require(roi_count == 0 || cv::countNonZero(valid(zone)) == zone.area(), u8"檢區落在配準無效邊界，請縮小檢區。");
            cv::Mat marked;
            cv::bitwise_and(mask(zone), valid(zone), marked);
            if (p.morphology != 0) {
                cv::morphologyEx(marked, marked, p.morphology == 1 ? cv::MORPH_OPEN : cv::MORPH_CLOSE,
                    cv::getStructuringElement(cv::MORPH_RECT, cv::Size(p.kernel_size, p.kernel_size)));
                cv::bitwise_and(marked, valid(zone), marked);
            }
            if (roi_count) cv::rectangle(result->overlay, zone, cv::Scalar(193, 192, 45), 1);
            findings(*result, marked, zone, static_cast<int>(i + 1), p.min_area, cv::Scalar(27, 62, 235));
        }
        std::sort(result->items.begin(), result->items.end(), [](const AoiFinding& a, const AoiFinding& b) {
            return std::tie(a.roi, a.y, a.x) < std::tie(b.roi, b.y, b.x);
        });
        const bool passes_count = result->items.size() >= static_cast<size_t>(p.min_count) &&
            (p.max_count == -1 || result->items.size() <= static_cast<size_t>(p.max_count));
        const bool passes_area = p.max_item_area == -1 || std::all_of(result->items.begin(), result->items.end(),
            [&](const AoiFinding& item) { return item.area <= p.max_item_area; });
        if (!passes_count) result->note += u8"，件數超出允收範圍";
        if (!passes_area) result->note += u8"，有區域超過面積上限";
        result->passed = passes_count && passes_area;
        *output = result.release();
    });
}

// 差異頁沿用 Python 單 ROI 的裁切語意，接受與有效重疊相交的部分檢區。
VW_API int vw_aoi_compare(const void* reference_handle, const void* candidate_handle, const AoiRect* roi,
    int threshold, int min_area, void** output) {
    return vw::guard([&] {
        require(output && threshold >= 0 && threshold <= 255 && min_area >= 1, u8"差異檢測參數無效。");
        *output = nullptr;
        cv::Mat reference = vw::bgr(vw::image(reference_handle)), candidate = vw::bgr(vw::image(candidate_handle));
        Alignment alignment = translate(reference, candidate);
        cv::Rect zone = roi ? checked_rect(*roi, reference.size()) : cv::Rect(0, 0, reference.cols, reference.rows);
        const int left = std::max(0, -alignment.dx), top = std::max(0, -alignment.dy);
        const cv::Rect bounds(left, top, std::min(reference.cols, reference.cols - alignment.dx) - left,
            std::min(reference.rows, reference.rows - alignment.dy) - top);
        zone &= bounds;
        require(zone.area() > 0, "ROI does not intersect the valid matching overlap");
        auto result = std::make_unique<AoiResult>();
        result->overlay = alignment.image;
        result->dx = alignment.dx; result->dy = alignment.dy; result->response = alignment.response;
        result->note = alignment.note;
        cv::Mat mask;
        cv::threshold(difference(reference(zone), result->overlay(zone)), mask, threshold, 255, cv::THRESH_BINARY);
        findings(*result, mask, zone, 1, min_area, cv::Scalar(0, 0, 255));
        result->passed = result->items.empty();
        *output = result.release();
    });
}

// 取得結果摘要及固定長度量測列，避免跨 DLL 傳遞 STL 容器。
VW_API int vw_aoi_info(const void* handle, int* count, int* passed, int* dx, int* dy, double* response) {
    return vw::guard([&] {
        require(handle && count && passed && dx && dy && response, u8"結果參數無效。");
        const auto& result = *static_cast<const AoiResult*>(handle);
        *count = static_cast<int>(result.items.size()); *passed = result.passed ? 1 : 0;
        *dx = result.dx; *dy = result.dy; *response = result.response;
    });
}

// 複製量測陣列到受管端配置的緩衝區。
VW_API int vw_aoi_findings(const void* handle, AoiFinding* buffer, int capacity) {
    return vw::guard([&] {
        require(handle, u8"結果為空。");
        const auto& items = static_cast<const AoiResult*>(handle)->items;
        require(capacity >= static_cast<int>(items.size()) && (items.empty() || buffer), u8"量測緩衝區不足。");
        std::copy(items.begin(), items.end(), buffer);
    });
}

// 複製標註 Mat，讓影像與結果物件可獨立釋放。
VW_API int vw_aoi_overlay(const void* handle, void** output) {
    return vw::guard([&] {
        require(handle && output, u8"標註參數無效。");
        *output = new cv::Mat(static_cast<const AoiResult*>(handle)->overlay.clone());
    });
}

// 傳回結果生命週期內有效的 UTF-8 判定說明。
VW_API const char* vw_aoi_note(const void* handle) {
    return handle ? static_cast<const AoiResult*>(handle)->note.c_str() : "";
}

// 釋放 native 結果與其持有的標註像素。
VW_API void vw_aoi_release(void* handle) { delete static_cast<AoiResult*>(handle); }
