#include "preprocessing.h"
#include "bridge_support.h"
#include <algorithm>
#include <cmath>
#include <memory>

namespace {
using Kind = VpPreprocessingKind;
constexpr int border = cv::BORDER_REPLICATE;
bool extracts_mono(Kind kind) {
    return kind <= Kind::Red || (kind >= Kind::HsvHue && kind <= Kind::LuvV);
}

void require(bool condition, const char* message) {
    if (!condition) throw std::invalid_argument(message);
}

bool odd_kernel(int kernel, int maximum = 99) {
    return kernel >= 3 && kernel <= maximum && kernel % 2 == 1;
}

cv::Rect checked_roi(const VpRect* roi, cv::Size size) {
    const auto r = roi ? *roi : VpRect{0, 0, size.width, size.height};
    require(r.x >= 0 && r.y >= 0 && r.width > 0 && r.height > 0 &&
        static_cast<int64_t>(r.x) + r.width <= size.width &&
        static_cast<int64_t>(r.y) + r.height <= size.height, "ROI must be completely inside the image.");
    return {r.x, r.y, r.width, r.height};
}

void require_mono(const cv::Mat& image) {
    require(image.channels() == 1, "This operation requires a monochrome image; apply Gray first.");
}

template<typename T>
void fill_gamma(cv::Mat& lut, int maximum, double exponent) {
    auto* values = lut.ptr<T>();
    for (int i = 0; i <= maximum; ++i)
        values[i] = cv::saturate_cast<T>(maximum * std::pow(static_cast<double>(i) / maximum, exponent));
}

cv::Mat gamma(const cv::Mat& source, int maximum, double exponent) {
    cv::Mat lut(1, maximum + 1, CV_MAKETYPE(source.depth(), 1)), output;
    if (source.depth() == CV_16U) fill_gamma<uint16_t>(lut, maximum, exponent);
    else fill_gamma<unsigned char>(lut, maximum, exponent);
    cv::LUT(source, lut, output);
    return output;
}

cv::Mat apply(const cv::Mat& source, Kind kind, double p1, double p2, int k) {
    const int maximum = source.depth() == CV_16U ? 65535 : 255;
    require(std::isfinite(p1) && std::isfinite(p2), "Nonfinite preprocessing parameter.");
    const cv::Size kernel(k, k);
    cv::Mat output, temporary;
    switch (kind) {
    case Kind::Gray:
        require(p1 == 0 && p2 == 0 && k == 0, "Gray accepts no parameters.");
        return vw::gray(source).clone();
    case Kind::Blue: case Kind::Green: case Kind::Red:
        require(p1 == 0 && p2 == 0 && k == 0 && source.channels() == 3,
            "Channel extraction requires BGR and no parameters.");
        cv::extractChannel(source, output, static_cast<int>(kind) - static_cast<int>(Kind::Blue));
        break;
    case Kind::HsvHue: case Kind::HsvSaturation: case Kind::HsvValue:
    case Kind::HlsHue: case Kind::HlsLightness: case Kind::HlsSaturation:
    case Kind::LabLightness: case Kind::LabA: case Kind::LabB:
    case Kind::LuvLightness: case Kind::LuvU: case Kind::LuvV: {
        require(p1 == 0 && p2 == 0 && k == 0 && source.type() == CV_8UC3,
            "HSV/HLS/Lab/Luv channel extraction requires BGR8 and no parameters.");
        // OpenCV nonlinear conversions accept 8U or 32F, not 16U.
        // Never expose the converted three-channel matrix as a BGR VisionImage.
        constexpr int codes[] = {cv::COLOR_BGR2HSV, cv::COLOR_BGR2HLS, cv::COLOR_BGR2Lab, cv::COLOR_BGR2Luv};
        const int index = static_cast<int>(kind) - static_cast<int>(Kind::HsvHue);
        cv::cvtColor(source, temporary, codes[index / 3]);
        cv::extractChannel(temporary, output, index % 3);
        break;
    }
    case Kind::BrightnessContrast:
        require(p1 >= 0 && p1 <= 100 && std::abs(p2) <= maximum && k == 0,
            "Brightness/contrast requires gain [0,100], DN offset within native range and no kernel.");
        source.convertTo(output, source.type(), p1, p2);
        break;
    case Kind::Gamma:
        require(p1 > 0 && p1 <= 100 && p2 == 0 && k == 0, "Gamma exponent must be in (0,100].");
        return gamma(source, maximum, p1);
    case Kind::Normalize: {
        require(p1 >= 0 && p2 <= maximum && p1 < p2 && k == 0,
            "Normalize requires ordered output DN limits and no kernel.");
        // 所有通道使用相同極值，保留通道間的比例。
        cv::normalize(source.reshape(1), temporary, p1, p2, cv::NORM_MINMAX, source.depth());
        output = temporary.reshape(source.channels());
        break;
    }
    case Kind::GaussianBlur:
        require(p1 >= 0 && p1 <= 100 && p2 == 0 && odd_kernel(k),
            "Gaussian requires sigma [0,100] and odd kernel [3,99].");
        cv::GaussianBlur(source, output, kernel, p1, p1, border);
        break;
    case Kind::MedianBlur:
        require(p1 == 0 && p2 == 0 && (k == 3 || k == 5), "Median requires kernel 3 or 5.");
        cv::medianBlur(source, output, k);
        break;
    case Kind::BilateralFilter:
        require(p1 > 0 && p1 <= maximum && p2 > 0 && p2 <= 100 && odd_kernel(k, 31),
            "Bilateral requires positive sigmaColor DN, sigmaSpace [0,100] and odd kernel [3,31].");
        // OpenCV bilateral 支援 8U 與 32F；16U 轉 float 保留每個整數 DN。
        if (source.depth() == CV_16U) {
            source.convertTo(temporary, CV_32F);
            cv::Mat filtered;
            cv::bilateralFilter(temporary, filtered, k, p1, p2, border);
            filtered.convertTo(output, source.type());
        } else cv::bilateralFilter(source, output, k, p1, p2, border);
        break;
    case Kind::Sharpen:
        require(p1 >= 0 && p1 <= 10 && p2 == 0 && odd_kernel(k),
            "Sharpen requires amount [0,10] and odd kernel [3,99].");
        cv::GaussianBlur(source, temporary, kernel, 0, 0, border);
        cv::addWeighted(source, 1 + p1, temporary, -p1, 0, output);
        break;
    case Kind::FixedThreshold: case Kind::Otsu:
        require_mono(source);
        require((p2 == 0 || p2 == 1) && k == 0 &&
            (kind == Kind::Otsu ? p1 == 0 : p1 >= 0 && p1 <= maximum),
            "Threshold requires a native DN threshold (zero for Otsu), inverse 0/1 and no kernel.");
        cv::threshold(source, output, p1, maximum,
            (p2 == 0 ? cv::THRESH_BINARY : cv::THRESH_BINARY_INV) |
            (kind == Kind::Otsu ? cv::THRESH_OTSU : 0));
        break;
    case Kind::AdaptiveMean: case Kind::AdaptiveGaussian: {
        require_mono(source);
        require(std::abs(p1) <= maximum && (p2 == 0 || p2 == 1) && odd_kernel(k),
            "Adaptive threshold requires C in native DN, inverse 0/1 and odd kernel [3,99].");
        // 使用原始 DN 的浮點局部平均，不經 adaptiveThreshold 的 8-bit 限制。
        cv::Mat values, local, mask;
        source.convertTo(values, CV_32F);
        if (kind == Kind::AdaptiveMean)
            cv::boxFilter(values, local, CV_32F, kernel, cv::Point(-1,-1), true, border);
        else cv::GaussianBlur(values, local, kernel, 0, 0, border);
        local -= p1;
        cv::compare(values, local, mask, p2 == 0 ? cv::CMP_GT : cv::CMP_LE);
        mask.convertTo(output, source.depth(), static_cast<double>(maximum) / 255.0);
        break;
    }
    case Kind::Erode: case Kind::Dilate: case Kind::Open: case Kind::Close:
    case Kind::TopHat: case Kind::BlackHat: {
        require(p1 == 0 && p2 == 0 && odd_kernel(k), "Morphology requires odd kernel [3,99].");
        const auto element = cv::getStructuringElement(cv::MORPH_RECT, kernel);
        const int operation = kind == Kind::Erode ? cv::MORPH_ERODE :
            kind == Kind::Dilate ? cv::MORPH_DILATE : kind == Kind::Open ? cv::MORPH_OPEN :
            kind == Kind::Close ? cv::MORPH_CLOSE : kind == Kind::TopHat ? cv::MORPH_TOPHAT : cv::MORPH_BLACKHAT;
        cv::morphologyEx(source, output, operation, element, cv::Point(-1,-1), 1, border);
        break;
    }
    case Kind::Sobel: case Kind::Scharr: case Kind::Laplacian: {
        require_mono(source);
        require(p1 == 0 && p2 == 0 && (kind == Kind::Scharr ? k == 0 :
            k == 1 || k == 3 || k == 5 || k == 7), "Gradient kernel is invalid (Scharr requires zero).");
        cv::Mat dx, dy, magnitude;
        if (kind == Kind::Laplacian) {
            cv::Laplacian(source, dx, CV_32F, k, 1, 0, border);
            cv::absdiff(dx, cv::Scalar(0), magnitude);
        } else {
            const int aperture = kind == Kind::Scharr ? cv::FILTER_SCHARR : k;
            cv::Sobel(source, dx, CV_32F, 1, 0, aperture, 1, 0, border);
            cv::Sobel(source, dy, CV_32F, 0, 1, aperture, 1, 0, border);
            cv::magnitude(dx, dy, magnitude);
        }
        // 絕對梯度 DN/px；原生 unsigned 型別飽和，而非 normalize 或轉 8-bit。
        magnitude.convertTo(output, source.depth());
        break;
    }
    case Kind::Canny: {
        require_mono(source);
        require(p1 >= 0 && p1 < p2 && p2 <= 4.0 * maximum && k == 3,
            "Canny requires ordered raw Sobel thresholds [0,4*maxDN] and kernel 3.");
        // 使用原始影像的梯度，16U 梯度固定縮放 1/8 後量化為 OpenCV Canny 的 signed 16-bit 輸入。
        const double scale = source.depth() == CV_16U ? 1.0 / 8 : 1.0;
        cv::Mat gx, gy, dx, dy, mask;
        cv::Sobel(source, gx, CV_32F, 1, 0, 3, scale, 0, border);
        cv::Sobel(source, gy, CV_32F, 0, 1, 3, scale, 0, border);
        gx.convertTo(dx, CV_16S);
        gy.convertTo(dy, CV_16S);
        cv::Canny(dx, dy, mask, p1 * scale, p2 * scale, true);
        mask.convertTo(output, source.depth(), static_cast<double>(maximum) / 255.0);
        break;
    }
    default: throw std::invalid_argument("Unsupported preprocessing kind.");
    }
    return output;
}
}

int vp_preprocess(const void* image, const VpRect* roi, int kind, double parameter1,
    double parameter2, int kernel_size, void** output) {
    return vw::guard([&] {
        require(output != nullptr, "Missing preprocessing output.");
        *output = nullptr;
        const auto& source = vw::matrix(image);
        require((source.depth() == CV_8U || source.depth() == CV_16U) &&
            (source.channels() == 1 || source.channels() == 3) && source.cols <= 16384 &&
            source.rows <= 16384 && source.total() <= 40000000, "Unsupported preprocessing image.");
        require(kind >= 0 && kind <= static_cast<int>(Kind::LuvV), "Unsupported preprocessing kind.");
        const auto zone = checked_roi(roi, source.size());
        const bool whole = zone == cv::Rect(0,0,source.cols,source.rows);
        const bool mono = extracts_mono(static_cast<Kind>(kind));
        require(whole || !mono,
            "Gray and channel extraction must process the entire image.");
        // clone 將 ROI 隔離，避免濾波讀到 ROI 外側像素。
        auto processed = apply(whole ? source : source(zone).clone(),
            static_cast<Kind>(kind), parameter1, parameter2, kernel_size);
        require(!processed.empty() && processed.size() == zone.size() &&
            processed.depth() == source.depth() &&
            processed.channels() == (mono ? 1 : source.channels()),
            "Unexpected preprocessing result format.");
        if (whole) {
            *output = new cv::Mat(std::move(processed));
        } else {
            auto result = std::make_unique<cv::Mat>(source.clone());
            processed.copyTo((*result)(zone));
            *output = result.release();
        }
    });
}

int vp_image_histogram(const void* image, const VpRect* roi, int channel,
    int bins, int64_t* counts, int capacity) {
    return vw::guard([&] {
        const auto& source = vw::matrix(image);
        require((source.depth() == CV_8U || source.depth() == CV_16U) &&
            (source.channels() == 1 || source.channels() == 3) && source.cols <= 16384 &&
            source.rows <= 16384 && source.total() <= 40000000, "Unsupported histogram image.");
        const int levels = source.depth() == CV_16U ? 65536 : 256;
        require(counts && bins >= 1 && bins <= levels && (bins & (bins - 1)) == 0 &&
            capacity == bins, "Invalid histogram bin count or output capacity.");
        require(channel >= 0 && channel <= 3 && (channel == 0 || source.channels() == 3),
            "Invalid histogram channel; B/G/R require BGR image.");
        const auto zone = checked_roi(roi, source.size());
        std::fill_n(counts, bins, int64_t{0});
        // calcHist uses float32 output. Limit each tile to <= 2^20 pixels so every
        // count is exactly representable, then accumulate into int64 counts.
        const int rows = std::max(1, (1 << 20) / zone.width);
        const float range[] = {0.0f, static_cast<float>(levels)};
        const float* ranges[] = {range};
        int64_t total = 0;
        for (int y = 0; y < zone.height; y += rows) {
            const cv::Mat tile = source(cv::Rect(zone.x, zone.y + y, zone.width, std::min(rows, zone.height-y)));
            const cv::Mat samples = channel == 0 ? vw::gray(tile) : tile;
            const int index = channel == 0 ? 0 : channel - 1;
            cv::Mat hist;
            cv::calcHist(&samples, 1, &index, cv::noArray(), hist, 1, &bins, ranges, true, false);
            for (int i = 0; i < bins; ++i) {
                const float count = hist.at<float>(i);
                require(std::isfinite(count) && count >= 0 && count <= (1 << 20) &&
                    std::floor(count) == count, "Invalid histogram count.");
                counts[i] += static_cast<int64_t>(count);
                total += static_cast<int64_t>(count);
            }
        }
        require(total == static_cast<int64_t>(zone.width) * zone.height, "Histogram count does not match ROI.");
    });
}
