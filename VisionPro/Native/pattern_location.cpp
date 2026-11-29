#include "pattern_location.h"
#include "bridge_support.h"
#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <vector>

namespace {
constexpr int max_poses = 81;
constexpr int64_t max_search_pixels = 4000000;
constexpr int64_t max_template_pixels = 262144;
constexpr int64_t max_work = 400000000;
constexpr double tie_epsilon = 1e-6;

void require(bool condition, const char* message) {
    if (!condition) throw std::invalid_argument(message);
}
const cv::Mat& checked_image(const void* handle) {
    const auto& image = vw::matrix(handle);
    require((image.depth() == CV_8U || image.depth() == CV_16U) &&
        (image.channels() == 1 || image.channels() == 3), "Expected unsigned 8/16-bit gray or BGR image.");
    return image;
}
cv::Rect region(const VpRect* r, cv::Size size) {
    if (!r) return {0, 0, size.width, size.height};
    require(r->x >= 0 && r->y >= 0 && r->width > 0 && r->height > 0 &&
        int64_t(r->x) + r->width <= size.width && int64_t(r->y) + r->height <= size.height,
        "ROI must be completely inside the image.");
    return {r->x, r->y, r->width, r->height};
}
std::vector<double> grid(double first, double last, double step, double lower, double upper) {
    require(std::isfinite(first) && std::isfinite(last) && std::isfinite(step) &&
        first >= lower && last <= upper && first <= last && step > 0,
        "Invalid pattern search range or step.");
    const double intervals = (last - first) / step;
    require(std::isfinite(intervals) && intervals <= max_poses - 1 + 1e-8 &&
        std::abs(intervals - std::round(intervals)) <= 1e-8,
        "Pattern range must be evenly divisible by step and have at most 81 samples.");
    const int count = static_cast<int>(std::round(intervals)) + 1;
    require(count > 1 || first == last, "Pattern range is smaller than one step.");
    std::vector<double> values;
    for (int i = 0; i < count; ++i) values.push_back(i == count - 1 ? last : first + i * step);
    return values;
}
cv::Mat normalized_gray(const cv::Mat& source) {
    cv::Mat result;
    vw::gray(source).convertTo(result, CV_32F);
    double lo, hi;
    cv::minMaxLoc(result, &lo, &hi);
    require(hi > lo, "Pattern or search ROI is flat.");
    // Center and scale before float correlation, preserving small Mono16 differences.
    result -= cv::mean(result)[0];
    result *= 1.0 / (hi - lo);
    return result;
}
cv::Point2d transform(const cv::Matx23d& a, cv::Point2d p) {
    return {a(0,0)*p.x + a(0,1)*p.y + a(0,2), a(1,0)*p.x + a(1,1)*p.y + a(1,2)};
}
struct Pose {
    double angle, scale;
    cv::Matx23d affine;
    std::array<cv::Point2d,4> corners;
    cv::Size size;
};
Pose make_pose(cv::Size size, double angle, double scale) {
    const double radians = angle * CV_PI / 180;
    const double c = scale * std::cos(radians), s = scale * std::sin(radians);
    const cv::Point2d center((size.width-1)*0.5, (size.height-1)*0.5);
    cv::Matx23d affine(c, s, (1-c)*center.x-s*center.y,
                     -s, c, s*center.x+(1-c)*center.y);
    std::array<cv::Point2d,4> corners{
        cv::Point2d(-.5,-.5), cv::Point2d(size.width-.5,-.5),
        cv::Point2d(size.width-.5,size.height-.5), cv::Point2d(-.5,size.height-.5)};
    double min_x = 1e100, min_y = 1e100, max_x = -1e100, max_y = -1e100;
    for (auto& point : corners) {
        point = transform(affine, point);
        min_x = std::min(min_x, point.x); min_y = std::min(min_y, point.y);
        max_x = std::max(max_x, point.x); max_y = std::max(max_y, point.y);
    }
    // Tiny tolerance prevents accidental extra padding at exact right angles.
    const int left = static_cast<int>(std::floor(min_x + .5 + 1e-9));
    const int top = static_cast<int>(std::floor(min_y + .5 + 1e-9));
    const int right = static_cast<int>(std::ceil(max_x + .5 - 1e-9));
    const int bottom = static_cast<int>(std::ceil(max_y + .5 - 1e-9));
    affine(0,2) -= left; affine(1,2) -= top;
    for (auto& point : corners) { point.x -= left; point.y -= top; }
    return {angle, scale, affine, corners, {right-left,bottom-top}};
}
struct Sample { int x, y; double value; };
double exact_score(const cv::Mat& image, int x, int y, const std::vector<Sample>& samples, double norm) {
    // Welford variance avoids catastrophic cancellation for almost-flat windows.
    double mean = 0, variance = 0, numerator = 0;
    size_t count = 0;
    for (const auto& sample : samples) {
        const double value = image.at<float>(y+sample.y,x+sample.x);
        const double delta = value - mean;
        mean += delta / static_cast<double>(++count);
        variance += delta * (value-mean);
        numerator += sample.value * value;
    }
    if (variance <= 0) return -1;
    return std::clamp(numerator / std::sqrt(variance*norm), -1.0, 1.0);
}

cv::Mat score_pose(const cv::Mat& image, const cv::Mat& image_squared, const cv::Mat& pattern, const Pose& pose) {
    cv::Mat warped, coverage, mask;
    cv::warpAffine(pattern, warped, pose.affine, pose.size, cv::INTER_LINEAR, cv::BORDER_CONSTANT);
    const cv::Mat ones(pattern.size(), CV_32F, cv::Scalar(1));
    cv::warpAffine(ones, coverage, pose.affine, pose.size, cv::INTER_LINEAR, cv::BORDER_CONSTANT);
    // Only samples whose interpolation footprint lies within the original image contribute.
    cv::compare(coverage, 1.0, mask, cv::CMP_GE);
    const int n = cv::countNonZero(mask);
    require(n >= 9, "Transformed pattern has too few interpolation-valid samples.");
    const double mean = cv::mean(warped, mask)[0];
    cv::Mat kernel(pose.size, CV_32F, cv::Scalar(0)), weights;
    mask.convertTo(weights, CV_32F, 1.0/255);
    std::vector<Sample> samples;
    samples.reserve(static_cast<size_t>(n));
    double norm = 0;
    for (int y = 0; y < warped.rows; ++y)
        for (int x = 0; x < warped.cols; ++x) {
            if (!mask.at<unsigned char>(y,x)) continue;
            const double value = warped.at<float>(y,x)-mean;
            kernel.at<float>(y,x) = static_cast<float>(value);
            samples.push_back({x,y,value});
            norm += value*value;
        }
    require(norm > 0 && std::isfinite(norm), "Transformed pattern is flat.");
    // Three masked dot products using OpenCV's optimized correlation. The kernel is
    // zero outside the mask and zero-mean inside it; the other two give window variance.
    cv::Mat numerator, sum, sum_squared;
    cv::matchTemplate(image, kernel, numerator, cv::TM_CCORR);
    cv::matchTemplate(image, weights, sum, cv::TM_CCORR);
    cv::matchTemplate(image_squared, weights, sum_squared, cv::TM_CCORR);
    for (int y = 0; y < numerator.rows; ++y)
        for (int x = 0; x < numerator.cols; ++x) {
            const double total = sum.at<float>(y,x);
            const double squared = sum_squared.at<float>(y,x);
            const double variance = squared-total*total/n;
            double score = -1;
            // Re-evaluate numerically ill-conditioned windows and all strong candidates
            // in double precision. Flat windows can never acquire a positive score.
            if (variance > 2e-5*n)
                score = numerator.at<float>(y,x)/std::sqrt(variance*norm);
            if (variance <= 2e-5*n || !std::isfinite(score) || score > .5 || score < -1)
                score = exact_score(image,x,y,samples,norm);
            numerator.at<float>(y,x) = static_cast<float>(std::clamp(score,-1.0,1.0));
        }
    return numerator;
}
struct Peak {
    double score, runner;
    cv::Point location;
    bool has_runner, tied;
};
Peak find_peak(const cv::Mat& scores) {
    Peak peak{-1,-1,{},false,false};
    cv::minMaxLoc(scores, nullptr, &peak.score, nullptr, &peak.location);
    for (int y = 0; y < scores.rows; ++y)
        for (int x = 0; x < scores.cols; ++x) {
            if (x == peak.location.x && y == peak.location.y) continue;
            const double value = scores.at<float>(y,x);
            if (std::abs(x-peak.location.x) <= 1 && std::abs(y-peak.location.y) <= 1) {
                if (peak.score-value <= tie_epsilon) peak.tied = true;
                continue;
            }
            peak.runner = std::max(peak.runner,value);
            peak.has_runner = true;
        }
    return peak;
}
}

int vp_pattern_locate(const void* candidate_handle, const void* reference_handle,
    const VpRect* search_roi, const VpRect* reference_roi,
    const VpPatternOptions* options, VpPatternLocation* output) {
    return vw::guard([&] {
        require(output != nullptr, "Missing pattern location output.");
        *output = {};
        require(options != nullptr, "Missing pattern options.");
        const auto& o = *options;
        require(std::isfinite(o.minimum_score) && o.minimum_score > 0 && o.minimum_score <= 1 &&
            std::isfinite(o.minimum_peak_gap) && o.minimum_peak_gap > 0 && o.minimum_peak_gap <= 2,
            "Invalid pattern score or peak gap.");
        const auto angles = grid(o.minimum_angle,o.maximum_angle,o.angle_step,-180,180);
        const auto scales = grid(o.minimum_scale,o.maximum_scale,o.scale_step,.25,4);
        require(o.maximum_angle-o.minimum_angle < 360 && angles.size()*scales.size() <= max_poses,
            "Pattern angle span or pose count exceeds search limits.");
        const auto& candidate = checked_image(candidate_handle);
        const auto& reference = checked_image(reference_handle);
        require(candidate.depth() == reference.depth(), "Pattern and candidate must have equal bit depth.");
        const auto search = region(search_roi,candidate.size());
        const auto pattern = region(reference_roi,reference.size());
        require(int64_t(search.width)*search.height <= max_search_pixels &&
            pattern.width >= 3 && pattern.height >= 3 &&
            int64_t(pattern.width)*pattern.height <= max_template_pixels,
            "Pattern or search ROI exceeds supported size.");
        std::vector<Pose> poses;
        int64_t work = 0;
        for (double angle : angles)
            for (double scale : scales) {
                auto pose = make_pose(pattern.size(),angle,scale);
                const int64_t pixels = int64_t(pose.size.width)*pose.size.height;
                require(pixels <= max_template_pixels && pose.size.width <= search.width-2 &&
                    pose.size.height <= search.height-2, "Every transformed pattern must fit with a search margin.");
                const int64_t positions = int64_t(search.width-pose.size.width+1)*
                    (search.height-pose.size.height+1);
                require(positions <= (max_work-work)/pixels, "Pattern search work limit exceeded; reduce ROI or pose count.");
                work += positions*pixels;
                poses.push_back(pose);
            }
        const auto image = normalized_gray(candidate(search));
        const auto templ = normalized_gray(reference(pattern));
        const cv::Mat squared = image.mul(image);
        Peak best{-2,-1,{},false,false};
        size_t best_pose = 0;
        double other_pose = -1;
        bool has_other_pose = false;
        for (size_t i = 0; i < poses.size(); ++i) {
            const auto peak = find_peak(score_pose(image,squared,templ,poses[i]));
            if (peak.score > best.score) {
                if (i != 0) { other_pose = std::max(other_pose,best.score); has_other_pose = true; }
                best = peak;
                best_pose = i;
            } else {
                other_pose = std::max(other_pose,peak.score);
                has_other_pose = true;
            }
        }
        require(best.score >= o.minimum_score, "Pattern score below minimum.");
        require(!best.tied, "Pattern location has tied adjacent peaks.");
        const double runner = std::max(best.runner,other_pose);
        const bool has_runner = best.has_runner || has_other_pose;
        require(!has_runner || best.score-runner >= o.minimum_peak_gap,
            "Ambiguous pattern match: peak gap below minimum.");
        const auto& pose = poses[best_pose];
        require(best.location.x > 0 && best.location.y > 0 &&
            best.location.x < search.width-pose.size.width &&
            best.location.y < search.height-pose.size.height,
            "Pattern match touches search boundary; clipped location cannot be verified.");
        const cv::Point2d offset(search.x+best.location.x,search.y+best.location.y);
        auto corners = pose.corners;
        for (auto& corner : corners) corner += offset;
        auto a = pose.affine;
        a(0,2) += offset.x-a(0,0)*pattern.x-a(0,1)*pattern.y;
        a(1,2) += offset.y-a(1,0)*pattern.x-a(1,1)*pattern.y;
        const auto center = transform(a,{pattern.x+(pattern.width-1)*.5,pattern.y+(pattern.height-1)*.5});
        *output = {center.x,center.y,pose.angle,pose.scale,best.score,runner,
            corners[0].x,corners[0].y,corners[1].x,corners[1].y,
            corners[2].x,corners[2].y,corners[3].x,corners[3].y,
            a(0,0),a(0,1),a(0,2),a(1,0),a(1,1),a(1,2),has_runner ? 1 : 0};
    });
}
