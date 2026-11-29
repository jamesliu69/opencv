#include "inspector.h"
#include "roi_mask.h"
#include "bridge_support.h"
#include <opencv2/imgcodecs.hpp>
#include <opencv2/geometry.hpp>
#include <algorithm>
#include <cmath>
#include <cstring>
#include <limits>
#include <memory>
#include <sstream>
#include <tuple>
#include <vector>

namespace {
void require(bool condition, const char* message) {
    if (!condition) throw std::invalid_argument(message);
}

void validate_image(const cv::Mat& image) {
    require(!image.empty() && image.dims == 2, "Empty or invalid image.");
    require(image.depth() == CV_8U || image.depth() == CV_16U, "Only unsigned 8/16-bit images are supported.");
    require(image.channels() == 1 || image.channels() == 3, "Unsupported image channels.");
    require(image.cols <= 16384 && image.rows <= 16384 && image.total() <= 40000000, "Image exceeds the 40 megapixel limit.");
}

const cv::Mat& image(const void* handle) {
    const auto& mat = vw::matrix(handle);
    validate_image(mat);
    return mat;
}

cv::Mat preview(const cv::Mat& source) {
    cv::Mat eight;
    if (source.depth() == CV_16U) source.convertTo(eight, CV_8U, 1.0 / 257.0);
    else eight = source;
    return vw::bgr(eight);
}

struct Result {
    bool passed = false;
    std::vector<VpFinding> findings;
    cv::Mat overlay;
    std::string note;
};

const Result& result(const void* handle) {
    require(handle != nullptr, "Invalid result handle.");
    return *static_cast<const Result*>(handle);
}

cv::Rect region(const VpRect* input, const cv::Size& size) {
    if (!input) return cv::Rect(0, 0, size.width, size.height);
    require(input->x >= 0 && input->y >= 0 && input->width > 0 && input->height > 0 &&
        static_cast<int64_t>(input->x) + input->width <= size.width &&
        static_cast<int64_t>(input->y) + input->height <= size.height, "ROI must be completely inside the image.");
    return cv::Rect(input->x, input->y, input->width, input->height);
}

void validate_options(const VpOptions& p, int depth) {
    require(p.kind >= 0 && p.kind <= 2 && p.alignment >= 0 && p.alignment <= 1 &&
        p.morphology >= 0 && p.morphology <= 2, "Invalid inspection mode.");
    require(p.threshold >= 0 && p.threshold <= (depth == CV_16U ? 65535 : 255),
        "Threshold exceeds the image sample range.");
    require(p.min_area >= 1 && p.min_count >= 0 &&
        (p.max_count == -1 || p.max_count >= p.min_count) &&
        (p.max_item_area == -1 || p.max_item_area >= p.min_area), "Invalid count or area limits.");
    require(p.morphology == 0 || (p.kernel_size >= 3 && p.kernel_size <= 31 && p.kernel_size % 2 == 1),
        "Morphology kernel must be odd and between 3 and 31.");
    require(p.kind == 2 || p.alignment == 0, "Translation is only supported for golden difference.");
}

bool textured(const cv::Mat& mat) {
    cv::Scalar mean, deviation;
    cv::meanStdDev(mat, mean, deviation);
    return deviation[0] > 0;
}

// Coordinates are in the reference frame: a candidate sample is at (x+dx,y+dy).
cv::Point translation(const cv::Mat& reference, const cv::Mat& candidate, std::string& note) {
    require(std::min(reference.cols, reference.rows) >= 16, "Translation requires at least 16x16 pixels.");
    cv::Mat a, b, window;
    vw::gray(reference).convertTo(a, CV_32F);
    vw::gray(candidate).convertTo(b, CV_32F);
    require(textured(a) && textured(b), "Translation requires textured images.");
    a -= cv::mean(a)[0];
    b -= cv::mean(b)[0];
    cv::createHanningWindow(window, a.size(), CV_32F);
    double response = 0;
    // phaseCorrelate can modify its float inputs when applying the window.
    cv::Point2d shift = cv::phaseCorrelate(a.clone(), b.clone(), window, &response);
    require(std::isfinite(shift.x) && std::isfinite(shift.y) && std::isfinite(response) && response >= .5,
        "Translation confidence is too weak.");
    require(std::abs(shift.x) <= reference.cols / 4.0 && std::abs(shift.y) <= reference.rows / 4.0,
        "Translation exceeds a quarter of the image.");
    const int dx = cvRound(shift.x), dy = cvRound(shift.y);
    const cv::Rect bounds(std::max(0, -dx), std::max(0, -dy),
        reference.cols - std::abs(dx), reference.rows - std::abs(dy));
    const cv::Rect moving(bounds.x + dx, bounds.y + dy, bounds.width, bounds.height);
    require(textured(a(bounds)) && textured(b(moving)), "Translation overlap lacks texture.");
    cv::Mat correlation;
    cv::matchTemplate(a(bounds), b(moving), correlation, cv::TM_CCOEFF_NORMED);
    const float confidence = correlation.at<float>(0, 0);
    require(std::isfinite(confidence) && confidence >= .8f, "Translation overlap does not match.");
    std::ostringstream message;
    message << "Translation (" << dx << ", " << dy << ") px, correlation " << confidence;
    note = message.str();
    return cv::Point(dx, dy);
}

cv::Mat difference(const cv::Mat& reference, const cv::Mat& candidate) {
    cv::Mat values;
    cv::absdiff(reference, candidate, values);
    if (values.channels() == 1) return values;
    std::vector<cv::Mat> channels;
    cv::split(values, channels);
    cv::max(channels[0], channels[1], values);
    cv::max(values, channels[2], values);
    return values;
}

// Domain-relative morphology: each unit 3x3 step is constrained to valid pixels.
// Erosion treats invalid neighbors as neutral and dilation as background; neither
// may carry foreground through an excluded strip, even with a large kernel.
void masked_morphology(cv::Mat& foreground,const cv::Mat& domain,const VpOptions& p) {
    const cv::Mat kernel=cv::getStructuringElement(cv::MORPH_RECT,{3,3});
    cv::Mat outside;
    cv::bitwise_not(domain,outside);
    const auto stage=[&](bool erosion) {
        for (int i=0;i<(p.kernel_size-1)/2;++i) {
            if (erosion) {
                cv::bitwise_or(foreground,outside,foreground);
                cv::erode(foreground,foreground,kernel,{-1,-1},1,
                    cv::BORDER_CONSTANT|cv::BORDER_ISOLATED,cv::Scalar(255));
            } else {
                cv::dilate(foreground,foreground,kernel,{-1,-1},1,
                    cv::BORDER_CONSTANT|cv::BORDER_ISOLATED,cv::Scalar(0));
            }
            cv::bitwise_and(foreground,domain,foreground);
        }
    };
    stage(p.morphology==1);
    stage(p.morphology==2);
}

void segment(Result& out, const cv::Mat& values, const cv::Rect& roi, const VpOptions& p,
    const cv::Mat& domain={}, cv::Mat* accepted=nullptr) {
    cv::Mat mask;
    cv::compare(values, cv::Scalar(p.threshold), mask, p.kind == 1 ? cv::CMP_LE : cv::CMP_GT);
    if (!domain.empty()) cv::bitwise_and(mask,domain,mask);
    if (p.morphology != 0) {
        if (!domain.empty()) masked_morphology(mask,domain,p);
        else {
            const cv::Mat kernel = cv::getStructuringElement(cv::MORPH_RECT, cv::Size(p.kernel_size, p.kernel_size));
            cv::morphologyEx(mask, mask, p.morphology == 1 ? cv::MORPH_OPEN : cv::MORPH_CLOSE, kernel);
        }
    }
    cv::Mat labels, stats, centers;
    const int count = cv::connectedComponentsWithStats(mask, labels, stats, centers, 8);
    std::vector<unsigned char> keep;
    if (accepted) keep.resize(static_cast<size_t>(count),0);
    for (int i = 1; i < count; ++i) {
        const int area = stats.at<int>(i, cv::CC_STAT_AREA);
        if (area < p.min_area) continue;
        if (accepted) keep[i]=255;
        out.findings.push_back({roi.x + stats.at<int>(i, cv::CC_STAT_LEFT),
            roi.y + stats.at<int>(i, cv::CC_STAT_TOP), stats.at<int>(i, cv::CC_STAT_WIDTH),
            stats.at<int>(i, cv::CC_STAT_HEIGHT), area});
    }
    if (accepted) {
        accepted->create(labels.size(),CV_8U);
        for (int y=0;y<labels.rows;++y) {
            const auto* ids=labels.ptr<int>(y);
            auto* dst=accepted->ptr<unsigned char>(y);
            for (int x=0;x<labels.cols;++x) dst[x]=keep[ids[x]];
        }
    }
    std::sort(out.findings.begin(), out.findings.end(), [](const VpFinding& a, const VpFinding& b) {
        return std::tie(a.y, a.x, a.height, a.width, a.area) < std::tie(b.y, b.x, b.height, b.width, b.area);
    });
    const auto size = out.findings.size();
    const bool count_ok = size >= static_cast<size_t>(p.min_count) &&
        (p.max_count == -1 || size <= static_cast<size_t>(p.max_count));
    const bool area_ok = p.max_item_area == -1 || std::all_of(out.findings.begin(), out.findings.end(),
        [&](const VpFinding& item) { return item.area <= p.max_item_area; });
    out.passed = count_ok && area_ok;
    if (!count_ok) out.note += "; count outside limits";
    if (!area_ok) out.note += "; component exceeds area limit";
}
}

int vp_abi_version() { return 2; }
const char* vp_error() { return vw::last_error.c_str(); }

int vp_open(const unsigned char* bytes, int length, void** output) {
    return vw::guard([&] {
        require(output != nullptr, "Missing image output.");
        *output = nullptr;
        require(bytes && length > 0, "Empty encoded image.");
        cv::Mat encoded(1, length, CV_8UC1, const_cast<unsigned char*>(bytes));
        auto decoded = cv::imdecode(encoded, cv::IMREAD_UNCHANGED);
        if (decoded.channels() == 4) cv::cvtColor(decoded, decoded, cv::COLOR_BGRA2BGR);
        validate_image(decoded);
        *output = new cv::Mat(std::move(decoded));
    });
}

int vp_samples(const unsigned char* bytes, int length, int width, int height,
    int stride, int format, void** output) {
    return vw::guard([&] {
        require(output != nullptr, "Missing image output.");
        *output = nullptr;
        require(bytes && width > 0 && height > 0 && stride > 0 && length > 0, "Invalid raw image dimensions.");
        require(width <= 16384 && height <= 16384 && static_cast<int64_t>(width) * height <= 40000000,
            "Image exceeds the 40 megapixel limit.");
        require(format >= 0 && format <= 4, "Unsupported raw pixel format.");
        const int sizes[] = {1, 2, 3, 3, 4};
        const int types[] = {CV_8UC1, CV_16UC1, CV_8UC3, CV_8UC3, CV_8UC4};
        const auto row = static_cast<int64_t>(width) * sizes[format];
        require(stride >= row && static_cast<int64_t>(stride) * (height - 1) + row <= length,
            "Raw buffer is smaller than the specified image and stride.");
        // Copy rows explicitly: the source may be unaligned (including odd Mono16 stride).
        cv::Mat mat(height, width, types[format]);
        for (int y = 0; y < height; ++y)
            std::memcpy(mat.ptr(y), bytes + static_cast<size_t>(y) * stride, static_cast<size_t>(row));
        if (format == 3) cv::cvtColor(mat, mat, cv::COLOR_RGB2BGR);
        else if (format == 4) cv::cvtColor(mat, mat, cv::COLOR_BGRA2BGR);
        validate_image(mat);
        *output = new cv::Mat(std::move(mat));
    });
}

void vp_image_release(void* handle) { delete static_cast<cv::Mat*>(handle); }

int vp_image_info(const void* handle, int* width, int* height, int* depth, int* channels, int* stride) {
    return vw::guard([&] {
        require(width && height && depth && channels && stride, "Missing image info output.");
        const auto& mat = image(handle);
        require(mat.step[0] >= static_cast<size_t>(mat.cols) * mat.elemSize() &&
            mat.step[0] <= static_cast<size_t>(std::numeric_limits<int>::max()), "Invalid image stride.");
        *width = mat.cols; *height = mat.rows; *depth = mat.depth() == CV_16U ? 16 : 8;
        *channels = mat.channels(); *stride = static_cast<int>(mat.step[0]);
    });
}

int vp_preview(const void* handle, unsigned char* output, int length, int stride) {
    return vw::guard([&] {
        const auto& source = image(handle);
        const auto row = static_cast<int64_t>(source.cols) * 3;
        require(output && stride >= row && static_cast<int64_t>(stride) * (source.rows - 1) + row <= length,
            "Invalid preview buffer.");
        const cv::Mat bgr = preview(source);
        for (int y = 0; y < source.rows; ++y)
            std::memcpy(output + static_cast<size_t>(y) * stride, bgr.ptr(y), static_cast<size_t>(row));
    });
}

namespace {
void inspect_impl(const void* candidate_handle, const void* reference_handle, const VpOptions* options,
    const VpRect* roi, const void* mask_handle, int render, void** output) {
        require(output != nullptr, "Missing result output.");
        *output = nullptr;
        require(options && (render == 0 || render == 1), "Invalid inspection arguments.");
        const auto& candidate = image(candidate_handle);
        const auto& p = *options;
        validate_options(p, candidate.depth());
        cv::Rect zone = region(roi, candidate.size());
        cv::Mat domain;
        if (mask_handle) {
            const auto& mask=image(mask_handle);
            require(!roi && p.alignment==0,"Masked inspection requires fixed coordinates.");
            require(mask.size()==candidate.size() && mask.type()==CV_8UC1,
                "ROI mask must be same-size Mono8.");
            cv::Mat invalid;
            cv::inRange(mask,cv::Scalar(1),cv::Scalar(254),invalid);
            require(cv::countNonZero(invalid)==0 && cv::countNonZero(mask)>0,
                "ROI mask must be binary and nonempty.");
            zone=cv::boundingRect(mask);
            domain=mask(zone);
        }
        auto out = std::make_unique<Result>();
        cv::Mat values;
        cv::Point shift;
        if (p.kind == 2) {
            const auto& reference = image(reference_handle);
            require(reference.size() == candidate.size() && reference.type() == candidate.type(),
                "Golden and candidate images must have matching size, depth and channels.");
            if (p.alignment == 1) shift = translation(reference, candidate, out->note);
            else out->note = "Fixed golden difference";
            const int64_t x = static_cast<int64_t>(zone.x) + shift.x, y = static_cast<int64_t>(zone.y) + shift.y;
            require(x >= 0 && y >= 0 && x + zone.width <= candidate.cols && y + zone.height <= candidate.rows,
                "Inspection ROI includes pixels outside valid translation overlap.");
            const cv::Rect moving(static_cast<int>(x), static_cast<int>(y), zone.width, zone.height);
            values = difference(reference(zone), candidate(moving));
        } else {
            out->note = p.kind == 0 ? "Bright segmentation" : "Dark segmentation";
            values = vw::gray(candidate(zone));
        }
        cv::Mat accepted;
        segment(*out, values, zone, p, domain, render && !domain.empty() ? &accepted : nullptr);
        if (!domain.empty()) out->note += "; masked ROI";
        if (render) {
            if (shift.x || shift.y) {
                // Invalid overlap is visibly black, never filled from the golden image.
                const cv::Rect overlap(std::max(0, -shift.x), std::max(0, -shift.y),
                    candidate.cols - std::abs(shift.x), candidate.rows - std::abs(shift.y));
                const cv::Rect moving(overlap.x + shift.x, overlap.y + shift.y, overlap.width, overlap.height);
                out->overlay = cv::Mat::zeros(candidate.size(), CV_8UC3);
                preview(candidate(moving)).copyTo(out->overlay(overlap));
            } else out->overlay = preview(candidate).clone();
            if (!domain.empty()) {
                std::vector<std::vector<cv::Point>> contours;
                cv::findContours(domain,contours,cv::RETR_LIST,cv::CHAIN_APPROX_SIMPLE,zone.tl());
                cv::drawContours(out->overlay,contours,-1,cv::Scalar(0,255,255),1);
                cv::findContours(accepted,contours,cv::RETR_LIST,cv::CHAIN_APPROX_SIMPLE,zone.tl());
                cv::drawContours(out->overlay,contours,-1,cv::Scalar(0,0,255),1);
            } else {
                cv::rectangle(out->overlay, zone, cv::Scalar(0, 255, 255), 1);
                for (const auto& item : out->findings)
                    cv::rectangle(out->overlay, cv::Rect(item.x, item.y, item.width, item.height), cv::Scalar(0, 0, 255), 1);
            }
        }
        *output = out.release();
}
}

int vp_inspect(const void* candidate_handle, const void* reference_handle, const VpOptions* options,
    const VpRect* roi, int render, void** output) {
    return vw::guard([&] { inspect_impl(candidate_handle,reference_handle,options,roi,nullptr,render,output); });
}

int vp_inspect_masked(const void* candidate_handle,const void* reference_handle,const VpOptions* options,
    const void* mask,int render,void** output) {
    return vw::guard([&] {
        require(output,"Missing result output."); *output=nullptr;
        require(mask,"Missing ROI mask.");
        inspect_impl(candidate_handle,reference_handle,options,nullptr,mask,render,output);
    });
}

int vp_result_info(const void* handle, int* passed, int* count) {
    return vw::guard([&] {
        require(passed && count, "Missing result info output.");
        const auto& out = result(handle);
        *passed = out.passed ? 1 : 0; *count = static_cast<int>(out.findings.size());
    });
}

const char* vp_result_note(const void* handle) {
    return handle ? static_cast<const Result*>(handle)->note.c_str() : "";
}

int vp_result_findings(const void* handle, VpFinding* output, int capacity) {
    return vw::guard([&] {
        const auto& items = result(handle).findings;
        require(capacity >= 0 && static_cast<size_t>(capacity) >= items.size() && (items.empty() || output),
            "Insufficient finding buffer.");
        if (!items.empty()) std::copy(items.begin(), items.end(), output);
    });
}

int vp_result_overlay(const void* handle, void** output) {
    return vw::guard([&] {
        require(output != nullptr, "Missing overlay output.");
        *output = nullptr;
        const auto& overlay = result(handle).overlay;
        require(!overlay.empty(), "Inspection did not request rendering.");
        *output = new cv::Mat(overlay);
    });
}
void vp_result_release(void* handle) { delete static_cast<Result*>(handle); }
