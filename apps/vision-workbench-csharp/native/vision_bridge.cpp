#include "bridge_support.h"
#include <opencv2/imgcodecs.hpp>

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <iterator>
#include <limits>
#include <memory>

namespace
{
    /// 核對數值的有限範圍、整數與奇數限制，與 Python 處理器共用相同邊界。
    double number(double value, const char* name, double low, double high, bool integer = false, bool odd = false)
    {
        if (!std::isfinite(value) || value < low || value > high
            || (integer && std::trunc(value) != value)
            || (odd && static_cast<int>(value) % 2 != 1))
            throw std::invalid_argument(std::string(name) + " 參數超出範圍或格式不符。");
        return value;
    }

    /// 先驗證輸出大小，再以原尺寸或原比例交給 OpenCV，保留其取樣規則。
    cv::Mat resize_image(const cv::Mat& source, cv::Size size, double scale_x, double scale_y, int interpolation)
    {
        constexpr int side_limit = 16384;
        cv::Size target = size;
        if (size == cv::Size())
        {
            const double width = source.cols * scale_x;
            const double height = source.rows * scale_y;
            if (!std::isfinite(width) || !std::isfinite(height) || width < 0.5 || height < 0.5
                || width > side_limit + 0.5 || height > side_limit + 0.5)
                throw std::invalid_argument("縮放比例計算出的尺寸超出範圍。");
            target = cv::Size(cvRound(width), cvRound(height));
        }
        if (target.width <= 0 || target.width > side_limit || target.height <= 0 || target.height > side_limit)
            throw std::invalid_argument("縮放尺寸須介於 1 至 16384。");
        if (interpolation < cv::INTER_NEAREST || interpolation > cv::INTER_NEAREST_EXACT)
            throw std::invalid_argument("不支援指定的縮放插值方法。");
        if (target.area() > 40000000)
            throw std::invalid_argument("縮放後不可超過 4,000 萬像素。");
        const int int_limit = std::numeric_limits<int>::max();
        const auto sample_limit = static_cast<size_t>(int_limit) / source.elemSize();
        // 原生面積插值以 int 計算水平及垂直取樣表的合計長度。
        if (static_cast<std::int64_t>(source.cols) + source.rows > int_limit / 2
            || source.total() > sample_limit || static_cast<size_t>(target.area()) > sample_limit)
            throw std::invalid_argument("縮放來源或結果的樣本緩衝區過大。");
        if (interpolation == cv::INTER_AREA && size == cv::Size() && scale_x <= 1 && scale_y <= 1
            && 1 / (scale_x * scale_y) > int_limit - target.width * source.channels())
            throw std::invalid_argument("縮放比例產生的面積取樣範圍過大。");
        cv::Mat result;
        cv::resize(source, result, size, scale_x, scale_y, interpolation);
        return result;
    }

    /// 驗證 GDI 像素與有號列距，避免寬度乘法溢位及不完整的列。
    void pixels(const void* pointer, int width, int height, int stride)
    {
        const auto row_bytes = static_cast<std::int64_t>(width) * 3;
        if (!pointer || width <= 0 || height <= 0 || row_bytes > std::numeric_limits<int>::max()
            || std::abs(static_cast<std::int64_t>(stride)) < row_bytes)
            throw std::invalid_argument("BGR 像素、尺寸或列距不正確。");
    }

    /// 依固定編號執行單一處理；所有路徑均回傳獨立的像素儲存空間。
    cv::Mat process(const cv::Mat& source, int operation, double a, double b, double c, double d)
    {
        cv::Mat result;
        switch (operation)
        {
        case 0:
        {
            const int x = static_cast<int>(number(a, "x", 0, source.cols - 1, true));
            const int y = static_cast<int>(number(b, "y", 0, source.rows - 1, true));
            const int width = static_cast<int>(number(c, "width", 1, source.cols - x, true));
            const int height = static_cast<int>(number(d, "height", 1, source.rows - y, true));
            return source(cv::Rect(x, y, width, height)).clone();
        }
        case 1:
        case 25:
        {
            const int width = static_cast<int>(number(a, "width", 1, 16384, true));
            const int height = static_cast<int>(number(b, "height", 1, 16384, true));
            const int method = operation == 1
                ? (width < source.cols && height < source.rows ? cv::INTER_AREA : cv::INTER_LINEAR)
                : static_cast<int>(number(c, "interpolation", cv::INTER_NEAREST, cv::INTER_NEAREST_EXACT, true));
            result = resize_image(source, cv::Size(width, height), 0, 0, method);
            break;
        }
        case 26:
        {
            const int method = static_cast<int>(number(c, "interpolation", cv::INTER_NEAREST, cv::INTER_NEAREST_EXACT, true));
            result = resize_image(source, cv::Size(), a, b, method);
            break;
        }
        case 2: cv::rotate(source, result, cv::ROTATE_90_CLOCKWISE); break;
        case 3: cv::rotate(source, result, cv::ROTATE_90_COUNTERCLOCKWISE); break;
        case 4: cv::rotate(source, result, cv::ROTATE_180); break;
        case 5: cv::flip(source, result, 1); break;
        case 6: cv::flip(source, result, 0); break;
        case 7: return vw::gray(source).clone();
        case 8: cv::bitwise_not(source, result); break;
        case 9:
        {
            const float brightness = static_cast<float>(number(a, "brightness", -255, 255));
            const float contrast = static_cast<float>(number(b, "contrast", 0, 5));
            cv::Mat lookup(1, 256, CV_8U);
            for (int value = 0; value < 256; ++value)
                // Python 的 float32 → uint8 會截斷；convertTo 則四捨五入。
                lookup.at<uchar>(value) = static_cast<uchar>(std::clamp(value * contrast + brightness, 0.0f, 255.0f));
            cv::LUT(source, lookup, result);
            break;
        }
        case 10:
        {
            const double gamma = number(a, "gamma", 0.05, 10);
            cv::Mat lookup(1, 256, CV_8U);
            for (int value = 0; value < 256; ++value)
                lookup.at<uchar>(value) = static_cast<uchar>(std::nearbyint(std::pow(value / 255.0, 1.0 / gamma) * 255));
            cv::LUT(source, lookup, result);
            break;
        }
        case 11:
        case 12:
        {
            const int kernel = static_cast<int>(number(a, "kernel", 3, 99, true, true));
            if (operation == 11)
                cv::GaussianBlur(source, result, cv::Size(kernel, kernel), 0);
            else
                cv::medianBlur(source, result, kernel);
            break;
        }
        case 13:
            number(a, "low", 0, 255);
            number(b, "high", 0, 255);
            if (a > b)
                throw std::invalid_argument("Canny 低門檻不可大於高門檻。");
            cv::Canny(vw::gray(source), result, a, b);
            break;
        case 14:
        case 15:
        case 24:
        {
            const bool fixed = operation == 14;
            const double threshold = fixed ? number(a, "threshold", 0, 255) : 0;
            const int mode = static_cast<int>(number(fixed ? b : a, "threshold mode", cv::THRESH_BINARY, cv::THRESH_TOZERO_INV, true));
            const int method = fixed ? 0 : operation == 15 ? cv::THRESH_OTSU : cv::THRESH_TRIANGLE;
            const double maximum = number(fixed ? c : b, "maximum", 0, 255, true);
            // 既有橋接呼叫以 0 略過未指定的輸出亮度。
            cv::threshold(vw::gray(source), result, threshold, maximum == 0 ? 255 : maximum, mode | method);
            break;
        }
        case 16:
        {
            const int block = static_cast<int>(number(a, "block", 3, 99, true, true));
            const double offset = number(b, "offset", -255, 255);
            const int mode = static_cast<int>(number(c, "adaptive threshold mode", 0, 3, true));
            const double maximum = number(d, "maximum", 0, 255, true);
            cv::adaptiveThreshold(vw::gray(source), result, maximum == 0 ? 255 : maximum,
                (mode & 1) ? cv::ADAPTIVE_THRESH_MEAN_C : cv::ADAPTIVE_THRESH_GAUSSIAN_C,
                (mode & 2) ? cv::THRESH_BINARY_INV : cv::THRESH_BINARY, block, offset);
            break;
        }
        case 17:
        case 18:
        case 19:
        case 20:
        case 21:
        case 22:
        case 23:
        {
            const int kernel = static_cast<int>(number(a, "kernel", 1, 99, true, true));
            const int iterations = static_cast<int>(number(b, "iterations", 1, 20, true));
            const int shape = static_cast<int>(number(c, "kernel shape", cv::MORPH_RECT, cv::MORPH_DIAMOND, true));
            const int mode = cv::MORPH_ERODE + operation - 17;
            cv::morphologyEx(source, result, mode, cv::getStructuringElement(shape, cv::Size(kernel, kernel)),
                cv::Point(-1, -1), iterations);
            break;
        }
        default: throw std::invalid_argument("未知的影像處理編號。");
        }
        return result;
    }
}

/// 依目前離線建置支援的旗標解碼輸入，保留 OpenCV 傳回的像素型別。
VW_API int vw_image_decode_mode(unsigned char* bytes, int length, int mode, void** output) noexcept
{
    return vw::guard([&]
    {
        if (!output)
            throw std::invalid_argument("解碼輸出指標不可為空。");
        *output = nullptr;
        if (!bytes || length <= 0)
            throw std::invalid_argument("請使用含有有效像素的 PNG 或 JPEG。");

        constexpr int reductions = cv::IMREAD_REDUCED_GRAYSCALE_2 | cv::IMREAD_REDUCED_GRAYSCALE_4
            | cv::IMREAD_REDUCED_GRAYSCALE_8;
        constexpr int color_orders = cv::IMREAD_COLOR_BGR | cv::IMREAD_COLOR_RGB;
        constexpr int supported = reductions | color_orders | cv::IMREAD_ANYDEPTH | cv::IMREAD_ANYCOLOR
            | cv::IMREAD_IGNORE_ORIENTATION;
        const int scale = mode & reductions;
        if (mode != cv::IMREAD_UNCHANGED && ((mode & ~supported) != 0 || (mode & color_orders) == color_orders
            || (scale & (scale - 1)) != 0))
            throw std::invalid_argument("影像讀取旗標超出範圍或互相衝突。");

        const cv::Mat buffer(1, length, CV_8U, bytes);
        auto decoded = cv::imdecode(buffer, mode);
        if (decoded.empty())
            throw std::invalid_argument("無法解碼影像。");
        *output = new cv::Mat(std::move(decoded));
    });
}

/// 保留既有 PNG／JPEG 解碼的 BGR 輸出與 EXIF 方向設定。
VW_API int vw_image_decode(unsigned char* bytes, int length, void** output) noexcept
{
    return vw_image_decode_mode(bytes, length, cv::IMREAD_COLOR_BGR, output);
}

/// 回傳二維影像原生型別與排列所需的資訊，供呼叫者配置樣本緩衝區。
VW_API int vw_sample_layout(const void* input, int* width, int* height, int* depth, int* channels, int* sample_bytes) noexcept
{
    return vw::guard([&]
    {
        if (!width || !height || !depth || !channels || !sample_bytes)
            throw std::invalid_argument("樣本配置的輸出指標不可為空。");
        const auto& source = vw::matrix(input);
        *width = source.cols;
        *height = source.rows;
        *depth = source.depth();
        *channels = source.channels();
        *sample_bytes = static_cast<int>(source.elemSize1());
    });
}

/// 逐列複製交錯的原生樣本，跳過來源步距中的填補。
VW_API int vw_sample_copy(const void* input, unsigned char* destination, int length) noexcept
{
    return vw::guard([&]
    {
        const auto& source = vw::matrix(input);
        const auto row_bytes = source.cols * source.elemSize();
        if (!destination || length <= 0 || static_cast<size_t>(source.rows) > static_cast<size_t>(length) / row_bytes)
            throw std::invalid_argument("樣本緩衝區容量不足。");
        for (int row = 0; row < source.rows; ++row)
            std::memcpy(destination + row * row_bytes, source.ptr(row), row_bytes);
    });
}

/// 由緊密交錯的樣本建立獨立矩陣；成功後不再讀取呼叫端緩衝區。
VW_API int vw_image_from_samples(const unsigned char* samples, int length, int width, int height,
    int depth, int channels, void** output) noexcept
{
    return vw::guard([&]
    {
        if (!output)
            throw std::invalid_argument("影像輸出參數不可為空。");
        *output = nullptr;
        if (!samples || length <= 0 || width <= 0 || height <= 0 || channels < 1 || channels > CV_CN_MAX
            || depth < CV_8U || depth >= CV_DEPTH_CURR_MAX)
            throw std::invalid_argument("樣本資料、矩陣尺寸或型別不正確。");
        const int type = CV_MAKETYPE(depth, channels);
        const auto row_bytes = static_cast<size_t>(width) * CV_ELEM_SIZE(type);
        const auto bytes = static_cast<size_t>(length);
        if (bytes / row_bytes != static_cast<size_t>(height) || bytes % row_bytes != 0)
            throw std::invalid_argument("樣本緩衝區長度須符合矩陣的完整尺寸。");
        if (depth == CV_Bool && std::any_of(samples, samples + bytes, [](unsigned char sample) { return sample > 1; }))
            throw std::invalid_argument("布林樣本須為 0 或 1。");
        auto image = std::make_unique<cv::Mat>(height, width, type);
        std::memcpy(image->data, samples, bytes);
        *output = image.release();
    });
}

/// 套用原生門檻、保護遮罩外樣本，並在只量測時跳過結果配置。
static int threshold_raw(const void* input, const void* mask_input, const void* initial_destination,
    double cutoff, double maximum,
    int mode, int method, int dry_run, double* measured, void** output) noexcept
{
    return vw::guard([&]
    {
        if (!measured || !output)
            throw std::invalid_argument("門檻輸出參數不可為空。");
        *measured = 0;
        *output = nullptr;
        if (mode < cv::THRESH_BINARY || mode > cv::THRESH_TOZERO_INV
            || (method != 0 && method != cv::THRESH_OTSU && method != cv::THRESH_TRIANGLE)
            || (dry_run != 0 && dry_run != 1))
            throw std::invalid_argument("門檻模式或方法不正確。");
        if (initial_destination && !mask_input)
            throw std::invalid_argument("指定目的初值時須一併提供遮罩。");
        const auto& source = vw::matrix(input);
        const int depth = source.depth();
        if (depth != CV_8U && depth != CV_16U && depth != CV_16S && depth != CV_32F && depth != CV_64F)
            throw std::invalid_argument("門檻須使用 8U、16U、16S、32F 或 64F 影像。");
        if ((method == cv::THRESH_OTSU && source.type() != CV_8UC1 && source.type() != CV_16UC1)
            || (method == cv::THRESH_TRIANGLE && source.type() != CV_8UC1))
            throw std::invalid_argument("Otsu 須使用 8U 或 16U 灰階，Triangle 須使用 8U 灰階。");
        if (!std::isfinite(cutoff) || !std::isfinite(maximum)
            || (depth <= CV_16S && (cutoff < std::numeric_limits<int>::min() || cutoff > std::numeric_limits<int>::max()
                || maximum < std::numeric_limits<int>::min() || maximum > std::numeric_limits<int>::max()))
            || (depth == CV_32F && (std::abs(cutoff) > std::numeric_limits<float>::max()
                || std::abs(maximum) > std::numeric_limits<float>::max())))
            throw std::invalid_argument("門檻或最大值超出該影像型別的數值範圍。");
        int flags = mode | method;
        if (dry_run)
            flags |= cv::THRESH_DRYRUN;
        cv::Mat result;
        if (mask_input)
        {
            const auto& mask = vw::matrix(mask_input);
            if (mask.type() != CV_8UC1 || mask.size() != source.size())
                throw std::invalid_argument("遮罩須為同尺寸的 8 位元單通道影像。");
            const auto& initial = initial_destination ? vw::matrix(initial_destination) : source;
            if (initial.size() != source.size() || initial.type() != source.type())
                throw std::invalid_argument("目的初值須與來源的尺寸及型別相同。");
            // 即使只量測門檻，OpenCV 仍會檢查目的矩陣的尺寸與型別。只量測時不寫像素。
            result = dry_run ? initial : initial.clone();
            *measured = cv::thresholdWithMask(source, result, mask, cutoff, maximum, flags);
            // OpenCV 的整數邊界捷徑可能填寫整張結果，須還原未選取的樣本。
            if (!dry_run)
                initial.copyTo(result, mask == 0);
        }
        else
            *measured = cv::threshold(source, result, cutoff, maximum, flags);
        if (!dry_run)
            *output = new cv::Mat(std::move(result));
    });
}

/// 回傳門檻及結果，遮罩外沿用來源或只量測數值。
VW_API int vw_threshold_raw(const void* input, const void* mask_input, double cutoff, double maximum,
    int mode, int method, int dry_run, double* measured, void** output) noexcept
{
    return threshold_raw(input, mask_input, nullptr, cutoff, maximum, mode, method, dry_run, measured, output);
}

/// 輸出獨立矩陣，遮罩外沿用目的初值。只量測時不回傳矩陣。
VW_API int vw_threshold_raw_seeded(const void* input, const void* mask_input, const void* initial_destination,
    double cutoff, double maximum, int mode, int method, int dry_run, double* measured, void** output) noexcept
{
    return threshold_raw(input, mask_input, initial_destination, cutoff, maximum, mode, method, dry_run, measured, output);
}

/// 產生可傳給形態學運算的 8 位元單通道核心。
VW_API int vw_morphology_kernel(int shape, int width, int height, int x, int y, void** output) noexcept
{
    return vw::guard([&]
    {
        if (!output)
            throw std::invalid_argument("核心輸出指標不可為空。");
        *output = nullptr;
        if (shape < cv::MORPH_RECT || shape > cv::MORPH_DIAMOND || width <= 0 || height <= 0
            || x < -1 || x >= width || y < -1 || y >= height
            || width > std::numeric_limits<int>::max() / height)
            throw std::invalid_argument("核心形狀、尺寸或錨點不正確。");
        // OpenCV 的橢圓公式以 int 計算半高的平方。
        if (shape == cv::MORPH_ELLIPSE && height / 2 > 46340)
            throw std::invalid_argument("橢圓核心的高度超出 OpenCV 可計算的範圍。");
        *output = new cv::Mat(cv::getStructuringElement(shape, cv::Size(width, height), cv::Point(x, y)));
    });
}

/// 共用兩類形態學入口的驗證，各自保留 OpenCV 的空核心行為。
static int morphology_raw(const void* input, const void* kernel_input, int mode, int x, int y,
    int iterations, int border, const cv::Scalar& fill, void** output, bool direct) noexcept
{
    return vw::guard([&]
    {
        if (!output)
            throw std::invalid_argument("形態學輸出指標不可為空。");
        *output = nullptr;
        const auto& source = vw::matrix(input);
        const cv::Mat empty;
        const auto& kernel = kernel_input ? vw::matrix(kernel_input) : empty;
        const cv::Size size = kernel_input ? kernel.size() : cv::Size(3, 3);
        const int depth = source.depth();
        const int border_mode = border & ~cv::BORDER_ISOLATED;
        if (mode < cv::MORPH_ERODE || mode > (direct ? cv::MORPH_DILATE : cv::MORPH_HITMISS)
            || (depth != CV_8U && depth != CV_16U && depth != CV_16S && depth != CV_32F && depth != CV_64F && depth != CV_Bool))
            throw std::invalid_argument("形態學模式或來源深度不支援。");
        if (depth == CV_Bool && mode > cv::MORPH_CLOSE)
            throw std::invalid_argument("布林形態學支援侵蝕、膨脹、開與閉。");
        if (x < -1 || x >= size.width || y < -1 || y >= size.height || iterations < 0)
            throw std::invalid_argument("形態學錨點超出核心範圍，或重複次數為負值。");
        if (border_mode != cv::BORDER_CONSTANT && border_mode != cv::BORDER_REPLICATE
            && border_mode != cv::BORDER_REFLECT && border_mode != cv::BORDER_REFLECT_101)
            throw std::invalid_argument("不支援指定的形態學邊界類型。");

        if (mode == cv::MORPH_HITMISS)
        {
            if (source.type() != CV_8UC1 || (kernel_input
                && kernel.type() != CV_8UC1 && kernel.type() != CV_8SC1 && kernel.type() != CV_32SC1))
                throw std::invalid_argument("Hit-or-miss 須使用 8 位元二值灰階和單通道整數核心。");
            if (cv::countNonZero((source != 0) & (source != 255)) != 0)
                throw std::invalid_argument("Hit-or-miss 影像只接受 0 和 255。");
            if (kernel_input)
            {
                cv::Mat valid;
                cv::inRange(kernel, cv::Scalar(-1), cv::Scalar(1), valid);
                if (cv::countNonZero(valid) != valid.total())
                    throw std::invalid_argument("Hit-or-miss 核心只接受 -1、0 和 1。");
            }
        }
        else if (kernel_input && (kernel.type() != CV_8UC1 || cv::countNonZero(kernel) == 0))
            throw std::invalid_argument("形態學核心須為 8 位元單通道，且至少含一個非零值。");

        // OpenCV 會把重複的完整矩形合成較大的核心，其座標、面積和列偏移以 int 計算。
        const auto passes = std::max(iterations, 1);
        const auto width = 1 + static_cast<std::int64_t>(size.width - 1) * passes;
        const auto height = 1 + static_cast<std::int64_t>(size.height - 1) * passes;
        const int limit = std::numeric_limits<int>::max();
        // CPU 濾波器先對齊列寬，再以 int 計算環形緩衝區內的偏移。
        const int alignment = 64;
        const auto ring_rows = std::max(height + 3, height * 2 - 1);
        const auto row_pixels = width + source.cols - 1 + alignment;
        if (height > limit - source.rows || width > limit / height
            || row_pixels > limit / static_cast<int>(source.elemSize()) / ring_rows)
            throw std::invalid_argument("形態學核心與重複次數的組合過大。");

        if (border_mode == cv::BORDER_CONSTANT && fill != cv::morphologyDefaultBorderValue())
        {
            for (double sample : fill.val)
            {
                if (!std::isfinite(sample)
                    || (depth == CV_32F && std::abs(sample) > std::numeric_limits<float>::max())
                    || (depth <= CV_16S && (sample < std::numeric_limits<int>::min() || sample > limit)))
                    throw std::invalid_argument("形態學常數邊界值超出來源深度可接受的範圍。");
            }
        }
        auto result = std::make_unique<cv::Mat>();
        const cv::Point anchor(x, y);
        if (!direct)
            cv::morphologyEx(source, *result, mode, kernel, anchor, iterations, border, fill);
        else if (mode == cv::MORPH_ERODE)
            cv::erode(source, *result, kernel, anchor, iterations, border, fill);
        else
            cv::dilate(source, *result, kernel, anchor, iterations, border, fill);
        *output = result.release();
    });
}

/// 套用 morphologyEx，成功後由呼叫端接管同型矩陣。
VW_API int vw_morphology_raw(const void* input, const void* kernel_input, int mode, int x, int y,
    int iterations, int border, double first, double second, double third, double fourth, void** output) noexcept
{
    return morphology_raw(input, kernel_input, mode, x, y, iterations, border,
        cv::Scalar(first, second, third, fourth), output, false);
}

/// 直接呼叫 OpenCV 侵蝕或膨脹，使省略核心時採用原生預設。
VW_API int vw_morphology_primitive(const void* input, const void* kernel_input, int mode, int x, int y,
    int iterations, int border, double first, double second, double third, double fourth, void** output) noexcept
{
    return morphology_raw(input, kernel_input, mode, x, y, iterations, border,
        cv::Scalar(first, second, third, fourth), output, true);
}

/// 傳回目前呼叫執行緒的 UTF-8 錯誤；此查詢不清除訊息。
VW_API const char* vw_last_error() noexcept
{
    return vw::last_error.c_str();
}

namespace
{
    /// 在處理任何輸入前清除輸出，讓失敗路徑沒有可取得的原生擁有權。
    void clear_encoded(void** owner, const unsigned char** bytes, int* length)
    {
        if (!owner || !bytes || !length)
            throw std::invalid_argument("編碼輸出參數不可為空。");
        *owner = nullptr;
        *bytes = nullptr;
        *length = 0;
    }

    /// 限定 PNG 使用可無損保存的原始矩陣型別。
    const cv::Mat& png_image(const void* input)
    {
        const auto& source = vw::matrix(input);
        if ((source.depth() != CV_8U && source.depth() != CV_16U)
            || (source.channels() != 1 && source.channels() != 3 && source.channels() != 4))
            throw std::invalid_argument("PNG 須使用 8 或 16 位元灰階、BGR 或 BGRA 影像。");
        return source;
    }

    /// 完整編碼後才交出向量擁有權及其連續位元組。
    void encode_bytes(const char* extension, const cv::Mat& source, const std::vector<int>& options,
        void** owner, const unsigned char** bytes, int* length)
    {
        auto output = std::make_unique<std::vector<unsigned char>>();
        if (!cv::imencode(extension, source, *output, options)
            || output->empty() || output->size() > static_cast<size_t>(std::numeric_limits<int>::max()))
            throw std::runtime_error("OpenCV 影像編碼失敗或結果超出大小限制。");
        *bytes = output->data();
        *length = static_cast<int>(output->size());
        *owner = output.release();
    }
}

/// 編碼單張 JPEG 或保留原生深度及通道的 PNG；位元組借自回傳的向量。
VW_API int vw_image_encode(const void* input, int jpeg, int level, int progressive,
    void** owner, const unsigned char** bytes, int* length) noexcept
{
    return vw::guard([&]
    {
        clear_encoded(owner, bytes, length);
        if ((jpeg != 0 && jpeg != 1) || level < 0 || level > (jpeg ? 100 : 9)
            || progressive < 0 || progressive > jpeg)
            throw std::invalid_argument("影像編碼選項超出範圍。");
        const auto& source = jpeg ? vw::image(input) : png_image(input);
        const std::vector<int> options = jpeg
            ? std::vector<int>{cv::IMWRITE_JPEG_QUALITY, level, cv::IMWRITE_JPEG_PROGRESSIVE, progressive}
            : std::vector<int>{cv::IMWRITE_PNG_COMPRESSION, level};
        encode_bytes(jpeg ? ".jpg" : ".png", source, options, owner, bytes, length);
    });
}

/// 套用單張 PNG 的 libpng 進階選項；選用數值為 -1 時由 OpenCV 採預設。
VW_API int vw_image_encode_png(const void* input, int compression, int strategy, int filter, int zlib_buffer,
    int bilevel, void** owner, const unsigned char** bytes, int* length) noexcept
{
    return vw::guard([&]
    {
        clear_encoded(owner, bytes, length);
        constexpr int filters[] = { -1, cv::IMWRITE_PNG_FILTER_NONE, cv::IMWRITE_PNG_FILTER_SUB,
            cv::IMWRITE_PNG_FILTER_UP, cv::IMWRITE_PNG_FILTER_AVG, cv::IMWRITE_PNG_FILTER_PAETH,
            cv::IMWRITE_PNG_FAST_FILTERS, cv::IMWRITE_PNG_ALL_FILTERS };
        if (compression < -1 || compression > 9 || strategy < -1 || strategy > cv::IMWRITE_PNG_STRATEGY_FIXED
            || std::find(std::begin(filters), std::end(filters), filter) == std::end(filters)
            || (zlib_buffer != -1 && (zlib_buffer < 6 || zlib_buffer > 1048576)) || (bilevel != 0 && bilevel != 1))
            throw std::invalid_argument("PNG 編碼選項超出範圍。");

        const auto& source = png_image(input);
        if (bilevel)
        {
            if (source.type() != CV_8UC1)
                throw std::invalid_argument("1 位元 PNG 需要 8 位元灰階影像。");
            for (int row = 0; row < source.rows; ++row)
            {
                const auto* pixels = source.ptr<unsigned char>(row);
                if (std::any_of(pixels, pixels + source.cols, [](unsigned char value) { return value != 0 && value != 255; }))
                    throw std::invalid_argument("1 位元 PNG 僅接受數值為 0 或 255 的像素。");
            }
        }

        std::vector<int> options;
        // libpng 橋接會在處理壓縮級別時重設策略，故明確指定的策略須排在後面。
        const std::pair<int, int> optional[] = {
            {cv::IMWRITE_PNG_COMPRESSION, compression}, {cv::IMWRITE_PNG_STRATEGY, strategy},
            {cv::IMWRITE_PNG_FILTER, filter}, {cv::IMWRITE_PNG_ZLIBBUFFER_SIZE, zlib_buffer}
        };
        for (const auto& [key, value] : optional)
            if (value != -1)
            {
                options.push_back(key);
                options.push_back(value);
            }
        if (bilevel)
        {
            options.push_back(cv::IMWRITE_PNG_BILEVEL);
            options.push_back(1);
        }
        encode_bytes(".png", source, options, owner, bytes, length);
    });
}

/// 釋放編碼向量，呼叫者保留自己複製的位元組。
VW_API void vw_encoded_release(void* owner) noexcept
{
    delete static_cast<std::vector<unsigned char>*>(owner);
}

/// 將呼叫端 BGR 像素逐列複製至新 cv::Mat，允許 GDI 的負列距。
VW_API int vw_image_from_bgr(const unsigned char* source, int width, int height, int stride, void** output) noexcept
{
    return vw::guard([&]
    {
        if (!output)
            throw std::invalid_argument("輸出影像指標不可為空。");
        *output = nullptr;
        pixels(source, width, height, stride);
        cv::Mat result(height, width, CV_8UC3);
        for (int row = 0; row < height; ++row)
            std::memcpy(result.ptr(row), source + static_cast<std::ptrdiff_t>(row) * stride,
                static_cast<std::size_t>(width) * 3);
        *output = new cv::Mat(std::move(result));
    });
}

/// 取得已驗證影像的尺寸，供 C# 配置輸出 Bitmap。
VW_API int vw_image_info(const void* pointer, int* width, int* height) noexcept
{
    return vw::guard([&]
    {
        if (!width || !height)
            throw std::invalid_argument("尺寸輸出指標不可為空。");
        const auto& source = vw::image(pointer);
        *width = source.cols;
        *height = source.rows;
    });
}

/// 將影像轉為 BGR 並複製到呼叫端持有的像素區，不轉移記憶體擁有權。
VW_API int vw_image_copy_bgr(const void* pointer, unsigned char* destination, int stride) noexcept
{
    return vw::guard([&]
    {
        const auto source = vw::bgr(vw::image(pointer));
        pixels(destination, source.cols, source.rows, stride);
        for (int row = 0; row < source.rows; ++row)
            std::memcpy(destination + static_cast<std::ptrdiff_t>(row) * stride, source.ptr(row),
                static_cast<std::size_t>(source.cols) * 3);
    });
}

/// 釋放本 DLL 配置的矩陣，像素由 cv::Mat 的參考計數一併回收。
VW_API void vw_image_release(void* pointer) noexcept
{
    delete static_cast<cv::Mat*>(pointer);
}

/// 驗證輸入並套用單一影像處理，成功後由呼叫端接管新的矩陣。
VW_API int vw_process(const void* pointer, int operation, double a, double b, double c, double d, void** output) noexcept
{
    return vw::guard([&]
    {
        if (!output)
            throw std::invalid_argument("輸出影像指標不可為空。");
        *output = nullptr;
        auto result = process(vw::image(pointer), operation, a, b, c, d);
        *output = new cv::Mat(std::move(result));
    });
}

/// 傳遞原始尺寸或比例並保留像素深度，成功時由呼叫端接管結果。
VW_API int vw_resize_raw(const void* input, int width, int height, double scale_x, double scale_y,
    int interpolation, void** output) noexcept
{
    return vw::guard([&]
    {
        if (!output)
            throw std::invalid_argument("縮放輸出指標不可為空。");
        *output = nullptr;
        *output = new cv::Mat(resize_image(vw::matrix(input), cv::Size(width, height), scale_x, scale_y, interpolation));
    });
}

/// 回傳保留來源像素型別的直角旋轉或翻轉結果。
VW_API int vw_orient_raw(const void* input, int flip, int value, void** output) noexcept
{
    return vw::guard([&]
    {
        if (!output)
            throw std::invalid_argument("旋轉或翻轉輸出指標不可為空。");
        *output = nullptr;
        if ((flip != 0 && flip != 1)
            || (flip == 0 && (value < cv::ROTATE_90_CLOCKWISE || value > cv::ROTATE_90_COUNTERCLOCKWISE)))
            throw std::invalid_argument("旋轉代碼或翻轉旗標不正確。");
        const auto& source = vw::matrix(input);
        auto result = std::make_unique<cv::Mat>();
        if (flip)
            cv::flip(source, *result, value);
        else if (value == cv::ROTATE_180)
            cv::rotate(source, *result, value);
        else
        {
            // 依軸排列的轉置可處理一般 transpose 不支援的像素寬度。
            cv::transpose(source, std::vector<int>{1, 0}, *result);
            cv::flip(*result, *result, value == cv::ROTATE_90_CLOCKWISE ? 1 : 0);
        }
        *output = result.release();
    });
}

/// 在灰階、BGR／RGB、BGRA／RGBA 間轉換，保留原始深度。
VW_API int vw_color_layout(const void* input, int source_rgb, int target_channels, int target_rgb, void** output) noexcept
{
    return vw::guard([&]
    {
        if (!output)
            throw std::invalid_argument("色彩轉換輸出指標不可為空。");
        *output = nullptr;
        const auto& source = vw::matrix(input);
        const int channels = source.channels();
        const int depth = source.depth();
        if ((channels != 1 && channels != 3 && channels != 4)
            || (target_channels != 1 && target_channels != 3 && target_channels != 4)
            || source_rgb < 0 || source_rgb > 1 || (channels == 1 && source_rgb != 0)
            || target_rgb < 0 || target_rgb > 1 || (target_channels == 1 && target_rgb != 0)
            || (depth != CV_8U && depth != CV_16U && depth != CV_32F))
            throw std::invalid_argument("色彩轉換須使用 8U、16U 或 32F 的灰階、三通道或四通道影像。");
        auto result = std::make_unique<cv::Mat>();
        if (channels == target_channels && source_rgb == target_rgb)
            source.copyTo(*result);
        else
        {
            // 同組 cvtColor 代碼可用 dstCn 改變通道數，並以代碼決定是否互換紅藍。
            int code = source_rgb == target_rgb ? cv::COLOR_BGR2BGRA : cv::COLOR_BGR2RGB;
            if (channels == 1)
                code = cv::COLOR_GRAY2BGR;
            else if (target_channels == 1)
                code = source_rgb ? cv::COLOR_RGB2GRAY : cv::COLOR_BGR2GRAY;
            cv::cvtColor(source, *result, code, target_channels);
        }
        *output = result.release();
    });
}

/// 依所選位元格式在 8U 灰階或彩色與兩位元組的打包像素之間轉換。
VW_API int vw_color_packed(const void* input, int green_bits, int source_rgb, int target_channels,
    int target_rgb, void** output) noexcept
{
    return vw::guard([&]
    {
        if (!output)
            throw std::invalid_argument("打包色彩轉換的輸出指標不可為空。");
        *output = nullptr;
        const auto& source = vw::matrix(input);
        const int channels = source.channels();
        if (source.depth() != CV_8U || (green_bits != 5 && green_bits != 6) ||
            source_rgb < 0 || source_rgb > 1 || target_rgb < 0 || target_rgb > 1)
            throw std::invalid_argument("打包色彩轉換須使用 8U 樣本及 BGR555 或 BGR565 格式。");
        const bool bgr565 = green_bits == 6;
        int code;
        if (target_channels == 2)
        {
            if ((channels != 1 && channels != 3 && channels != 4) || (channels == 1 && source_rgb) || target_rgb)
                throw std::invalid_argument("打包來源須為灰階、BGR、RGB、BGRA 或 RGBA。");
            if (channels == 1)
                code = bgr565 ? cv::COLOR_GRAY2BGR565 : cv::COLOR_GRAY2BGR555;
            else if (source_rgb)
                code = bgr565 ? cv::COLOR_RGB2BGR565 : cv::COLOR_RGB2BGR555;
            else
                code = bgr565 ? cv::COLOR_BGR2BGR565 : cv::COLOR_BGR2BGR555;
        }
        else
        {
            if (channels != 2 || source_rgb || (target_channels != 1 && target_channels != 3 && target_channels != 4) ||
                (target_channels == 1 && target_rgb))
                throw std::invalid_argument("展開來源須為每像素兩個交錯位元組，目的須為灰階、三通道或四通道。");
            if (target_channels == 1)
                code = bgr565 ? cv::COLOR_BGR5652GRAY : cv::COLOR_BGR5552GRAY;
            else if (target_rgb)
                code = bgr565 ? cv::COLOR_BGR5652RGB : cv::COLOR_BGR5552RGB;
            else
                code = bgr565 ? cv::COLOR_BGR5652BGR : cv::COLOR_BGR5552BGR;
        }
        auto result = std::make_unique<cv::Mat>();
        cv::cvtColor(source, *result, code, target_channels);
        *output = result.release();
    });
}

/// 依色彩空間、方向及來源深度套用 OpenCV 色彩分量轉換。
VW_API int vw_color_space(const void* input, int space, int reverse, int rgb, int target_channels,
    int hint, void** output) noexcept
{
    return vw::guard([&]
    {
        if (!output)
            throw std::invalid_argument("色彩空間轉換的輸出指標不可為空。");
        *output = nullptr;
        // 同列依序記錄 BGR／RGB 輸入及 BGR／RGB 輸出所用代碼。
        constexpr struct { int code[4]; bool supports_16u; } spaces[] = {
            {{cv::COLOR_BGR2HSV, cv::COLOR_RGB2HSV, cv::COLOR_HSV2BGR, cv::COLOR_HSV2RGB}, false},
            {{cv::COLOR_BGR2HSV_FULL, cv::COLOR_RGB2HSV_FULL, cv::COLOR_HSV2BGR_FULL, cv::COLOR_HSV2RGB_FULL}, false},
            {{cv::COLOR_BGR2HLS, cv::COLOR_RGB2HLS, cv::COLOR_HLS2BGR, cv::COLOR_HLS2RGB}, false},
            {{cv::COLOR_BGR2HLS_FULL, cv::COLOR_RGB2HLS_FULL, cv::COLOR_HLS2BGR_FULL, cv::COLOR_HLS2RGB_FULL}, false},
            {{cv::COLOR_BGR2XYZ, cv::COLOR_RGB2XYZ, cv::COLOR_XYZ2BGR, cv::COLOR_XYZ2RGB}, true},
            {{cv::COLOR_BGR2YCrCb, cv::COLOR_RGB2YCrCb, cv::COLOR_YCrCb2BGR, cv::COLOR_YCrCb2RGB}, true},
            {{cv::COLOR_BGR2YUV, cv::COLOR_RGB2YUV, cv::COLOR_YUV2BGR, cv::COLOR_YUV2RGB}, true}
        };
        if (space < 0 || space >= static_cast<int>(std::size(spaces)) ||
            (reverse != 0 && reverse != 1) || (rgb != 0 && rgb != 1) ||
            hint < cv::ALGO_HINT_DEFAULT || hint > cv::ALGO_HINT_APPROX)
            throw std::invalid_argument("不支援指定的色彩空間、方向、色序或演算法提示。");
        const auto& source = vw::matrix(input);
        const int depth = source.depth();
        const auto& conversion = spaces[space];
        if (depth != CV_8U && depth != CV_32F && !(depth == CV_16U && conversion.supports_16u))
            throw std::invalid_argument("所選的色彩空間不支援來源深度。");
        const int channels = source.channels();
        if (reverse ? (channels != 3 || (target_channels != 3 && target_channels != 4))
                    : ((channels != 3 && channels != 4) || target_channels != 3))
            throw std::invalid_argument("色彩空間轉換在三通道分量與三或四通道彩色影像間運算。");
        auto result = std::make_unique<cv::Mat>();
        cv::cvtColor(source, *result, conversion.code[2 * reverse + rgb], target_channels, static_cast<cv::AlgorithmHint>(hint));
        *output = result.release();
    });
}

/// 舊入口維持 HSV／HLS 原有的四種色相刻度與預設演算法。
VW_API int vw_color_hue(const void* input, int space, int reverse, int rgb, int target_channels, void** output) noexcept
{
    return vw_color_space(input, space <= 3 ? space : -1, reverse, rgb, target_channels, cv::ALGO_HINT_DEFAULT, output);
}
