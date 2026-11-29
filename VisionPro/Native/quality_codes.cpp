#include "quality_codes.h"
#include "bridge_support.h"
#include <opencv2/objdetect.hpp>
#include <algorithm>
#include <array>
#include <cmath>
#include <cstring>
#include <limits>
#include <memory>
#include <vector>

namespace {
void require(bool condition, const char* message) {
    if (!condition) throw std::invalid_argument(message);
}

cv::Rect checked_region(const VpRect* roi, const cv::Size& size) {
    if (!roi) return {0, 0, size.width, size.height};
    require(roi->x >= 0 && roi->y >= 0 && roi->width > 0 && roi->height > 0 &&
        static_cast<int64_t>(roi->x) + roi->width <= size.width &&
        static_cast<int64_t>(roi->y) + roi->height <= size.height,
        "ROI must be completely inside the image.");
    return {roi->x, roi->y, roi->width, roi->height};
}

struct QrItem {
    std::array<cv::Point2f, 4> corners;
    std::string text;
};
struct QrResult {
    std::vector<QrItem> codes;
};

const QrResult& checked_result(const void* handle) {
    require(handle != nullptr, "Invalid QR result handle.");
    return *static_cast<const QrResult*>(handle);
}

const QrItem& checked_item(const void* handle, int index) {
    const auto& codes = checked_result(handle).codes;
    require(index >= 0 && static_cast<size_t>(index) < codes.size(), "QR index outside result.");
    return codes[static_cast<size_t>(index)];
}
}

int vp_quality_measure(const void* handle, const VpRect* roi, VpQuality* output) {
    return vw::guard([&] {
        require(output != nullptr, "Missing image quality output.");
        *output = {};
        const auto& source = vw::matrix(handle);
        require((source.depth() == CV_8U || source.depth() == CV_16U) &&
            (source.channels() == 1 || source.channels() == 3),
            "Quality requires unsigned 8/16-bit grayscale or BGR images.");
        const cv::Mat gray = vw::gray(source(checked_region(roi, source.size())));
        cv::Scalar mean, deviation;
        cv::meanStdDev(gray, mean, deviation);
        double minimum = 0, maximum = 0;
        cv::minMaxLoc(gray, &minimum, &maximum);
        // Isolate the ROI so neighboring pixels outside it do not affect focus.
        cv::Mat laplacian;
        cv::Laplacian(gray, laplacian, CV_64F, 1, 1, 0, cv::BORDER_REFLECT_101 | cv::BORDER_ISOLATED);
        cv::Scalar lap_mean, lap_deviation;
        cv::meanStdDev(laplacian, lap_mean, lap_deviation);
        const double variance = lap_deviation[0] * lap_deviation[0];
        require(std::isfinite(mean[0]) && std::isfinite(deviation[0]) &&
            std::isfinite(variance), "Image quality calculation returned nonfinite data.");
        *output = {mean[0], deviation[0], minimum, maximum, variance, source.depth() == CV_16U ? 16 : 8};
    });
}

int vp_qr_detect(const void* handle, const VpRect* roi, void** output) {
    return vw::guard([&] {
        require(output != nullptr, "Missing QR result output.");
        *output = nullptr;
        const auto& source = vw::image(handle); // Explicitly 8-bit grayscale or BGR.
        const cv::Rect zone = checked_region(roi, source.size());
        require(zone.width > 20 && zone.height > 20, "QR inspection requires an ROI larger than 20x20 pixels.");
        const cv::Mat gray = vw::gray(source(zone));
        auto result = std::make_unique<QrResult>();
        cv::QRCodeDetector detector;
        cv::Mat points;
        bool multiple = detector.detectMulti(gray, points);
        if (!multiple) {
            points.release();
            if (!detector.detect(gray, points)) {
                *output = result.release();
                return;
            }
        }
        require(!points.empty() && points.type() == CV_32FC2 &&
            points.total() % 4 == 0 && points.total() / 4 <= static_cast<size_t>(std::numeric_limits<int>::max()),
            "QR detector returned malformed corners.");
        cv::Mat flat = points.clone().reshape(2, 1);
        const auto* corners = flat.ptr<cv::Point2f>();
        const size_t count = flat.total() / 4;
        // Validate before passing corners back to the decoder.
        for (size_t i = 0; i < count * 4; ++i)
            require(std::isfinite(corners[i].x) && std::isfinite(corners[i].y) &&
                corners[i].x >= 0 && corners[i].y >= 0 &&
                corners[i].x < zone.width && corners[i].y < zone.height,
                "QR detector returned corners outside the inspection ROI.");
        std::vector<std::string> decoded;
        if (multiple) detector.decodeMulti(gray, points, decoded);
        else decoded.push_back(detector.decode(gray, points));
        // Empty vector is the documented no-decode result; partial vectors cannot be
        // mapped reliably to the detected polygons and must be treated as an error.
        require(decoded.empty() || decoded.size() == count, "QR decoder returned mismatched result count.");
        result->codes.reserve(count);
        for (size_t i = 0; i < count; ++i) {
            QrItem item{};
            for (size_t p = 0; p < 4; ++p)
                item.corners[p] = corners[i * 4 + p] + cv::Point2f(static_cast<float>(zone.x), static_cast<float>(zone.y));
            if (!decoded.empty()) item.text = std::move(decoded[i]);
            require(item.text.size() <= static_cast<size_t>(std::numeric_limits<int>::max()), "QR text is too large.");
            result->codes.push_back(std::move(item));
        }
        *output = result.release();
    });
}

int vp_qr_count(const void* handle, int* count) {
    return vw::guard([&] {
        require(count != nullptr, "Missing QR count output.");
        *count = static_cast<int>(checked_result(handle).codes.size());
    });
}

int vp_qr_item(const void* handle, int index, VpQrItem* output) {
    return vw::guard([&] {
        require(output != nullptr, "Missing QR item output.");
        const auto& item = checked_item(handle, index);
        const auto& p = item.corners;
        *output = {p[0].x, p[0].y, p[1].x, p[1].y, p[2].x, p[2].y, p[3].x, p[3].y,
            static_cast<int>(item.text.size())};
    });
}

int vp_qr_text(const void* handle, int index, unsigned char* buffer, int capacity) {
    return vw::guard([&] {
        const auto& text = checked_item(handle, index).text;
        require(capacity >= 0 && static_cast<size_t>(capacity) >= text.size() &&
            (text.empty() || buffer), "Insufficient QR text buffer.");
        if (!text.empty()) std::memcpy(buffer, text.data(), text.size());
    });
}

void vp_qr_release(void* handle) {
    delete static_cast<QrResult*>(handle);
}
