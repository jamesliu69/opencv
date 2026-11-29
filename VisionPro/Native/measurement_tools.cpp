#include "measurement_tools.h"
#include "bridge_support.h"
#include <algorithm>
#include <cmath>
#include <limits>
#include <vector>

namespace {
void require(bool condition, const char* message) {
    if (!condition) throw std::invalid_argument(message);
}

const cv::Mat& checked_image(const void* handle) {
    const auto& source = vw::matrix(handle);
    require((source.depth() == CV_8U || source.depth() == CV_16U) &&
        (source.channels() == 1 || source.channels() == 3), "Expected unsigned 8/16-bit gray or BGR image.");
    return source;
}

cv::Rect checked_roi(const VpRect* roi, cv::Size size) {
    if (!roi) return {0, 0, size.width, size.height};
    require(roi->x >= 0 && roi->y >= 0 && roi->width > 0 && roi->height > 0 &&
        static_cast<int64_t>(roi->x) + roi->width <= size.width &&
        static_cast<int64_t>(roi->y) + roi->height <= size.height, "ROI must be completely inside the image.");
    return {roi->x, roi->y, roi->width, roi->height};
}

bool textured(const cv::Mat& values) {
    double low, high;
    cv::minMaxLoc(values, &low, &high);
    return high > low;
}

struct Edge { double position, gradient; };

Edge find_edge(const std::vector<double>& gradient, int polarity, double minimum) {
    const double sign = polarity == 0 ? 1.0 : -1.0;
    const auto value = [&](size_t i) { return gradient[i] * sign; };
    Edge edge{};
    int count = 0;
    const size_t n = gradient.size();
    for (size_t start = 0; start < n;) {
        size_t end = start;
        while (end + 1 < n && value(end + 1) == value(start)) ++end;
        const double peak = value(start);
        if (peak >= minimum && (start == 0 || peak > value(start - 1)) &&
            (end + 1 == n || peak > value(end + 1))) {
            require(start > 0 && end + 1 < n, "Caliper edge is too close to the ROI boundary.");
            require(end - start <= 1, "Caliper edge has a broad, ambiguous gradient plateau.");
            require(++count == 1, "Multiple qualifying caliper edges of the requested polarity.");
            double position = (static_cast<double>(start) + static_cast<double>(end)) / 2.0 + 0.5;
            double refined = peak;
            if (start == end) {
                const double left = value(start - 1), right = value(start + 1);
                const double curvature = left - 2 * peak + right;
                const double delta = 0.5 * (left - right) / curvature;
                require(std::isfinite(delta) && std::abs(delta) <= 0.5, "Invalid subpixel edge interpolation.");
                position += delta;
                refined = peak - 0.25 * (left - right) * delta;
            }
            edge = {position, sign * refined};
        }
        start = end + 1;
    }
    require(count == 1, "No qualifying caliper edge of the requested polarity.");
    return edge;
}

// Normalize coordinates before fitting, avoiding loss of precision for large offsets.
struct NormalizedPoints {
    cv::Mat values;
    cv::Point2d center;
    double scale;
};

NormalizedPoints normalize_points(const VpPoint* points, int count, int minimum) {
    require(points && count >= minimum, "Insufficient fitting points.");
    cv::Point2d center(0, 0);
    for (int i = 0; i < count; ++i) {
        require(std::isfinite(points[i].x) && std::isfinite(points[i].y), "Nonfinite fitting point.");
        center += cv::Point2d(points[i].x, points[i].y);
    }
    center *= 1.0 / count;
    double scale = 0;
    for (int i = 0; i < count; ++i)
        scale = std::max(scale, cv::norm(cv::Point2d(points[i].x, points[i].y) - center));
    require(std::isfinite(scale) && scale > 0, "Coincident fitting points.");
    cv::Mat values(count, 2, CV_64F);
    for (int i = 0; i < count; ++i) {
        values.at<double>(i,0) = (points[i].x - center.x) / scale;
        values.at<double>(i,1) = (points[i].y - center.y) / scale;
    }
    return {values, center, scale};
}
}

int vp_template_locate(const void* candidate_handle, const void* reference_handle, const VpRect* search_roi,
    const VpRect* reference_roi, double minimum_score, double minimum_peak_gap, VpTemplateLocation* output) {
    return vw::guard([&] {
        require(output != nullptr, "Missing template location output.");
        *output = {};
        require(std::isfinite(minimum_score) && minimum_score > 0 && minimum_score <= 1 &&
            std::isfinite(minimum_peak_gap) && minimum_peak_gap > 0 && minimum_peak_gap <= 2,
            "Invalid normalized score or peak gap threshold.");
        const auto& candidate = checked_image(candidate_handle);
        const auto& reference = checked_image(reference_handle);
        require(candidate.depth() == reference.depth(), "Template and candidate must have the same bit depth.");
        const auto search = checked_roi(search_roi, candidate.size());
        const auto pattern = checked_roi(reference_roi, reference.size());
        require(pattern.width >= 3 && pattern.height >= 3 && pattern.width <= search.width &&
            pattern.height <= search.height, "Template must be at least 3x3 and fit inside the search ROI.");
        const cv::Mat search_gray = vw::gray(candidate(search));
        const cv::Mat template_gray = vw::gray(reference(pattern));
        require(textured(template_gray) && textured(search_gray), "Template or search ROI is flat.");
        cv::Mat image, templ, scores;
        search_gray.convertTo(image, CV_32F);
        template_gray.convertTo(templ, CV_32F);
        // Remove large DC offsets before OpenCV float correlation, particularly for Mono16.
        image -= cv::mean(image)[0];
        templ -= cv::mean(templ)[0];
        cv::matchTemplate(image, templ, scores, cv::TM_CCOEFF_NORMED);
        require(cv::checkRange(scores), "Template matching returned nonfinite scores.");
        double best;
        cv::Point location;
        cv::minMaxLoc(scores, nullptr, &best, nullptr, &location);
        require(best >= minimum_score, "Template score below minimum.");
        require(textured(search_gray(cv::Rect(location.x, location.y, pattern.width, pattern.height))),
            "Matched candidate window is flat.");

        // Exclude only the immediate 1-pixel neighborhood of the best peak.
        // Nearby translations in that neighborhood are represented by the integer maximum.
        double runner = -1.0;
        bool has_runner = false;
        for (int y = 0; y < scores.rows; ++y) {
            const auto* row = scores.ptr<float>(y);
            for (int x = 0; x < scores.cols; ++x) {
                if (std::abs(x - location.x) <= 1 && std::abs(y - location.y) <= 1) continue;
                runner = std::max(runner, static_cast<double>(row[x]));
                has_runner = true;
            }
        }
        // Exact/near-tied adjacent maxima also make integer location nonunique.
        for (int y = std::max(0, location.y - 1); y <= std::min(scores.rows - 1, location.y + 1); ++y)
            for (int x = std::max(0, location.x - 1); x <= std::min(scores.cols - 1, location.x + 1); ++x)
                if (x != location.x || y != location.y)
                    require(best - scores.at<float>(y,x) > 1e-6, "Template location has tied adjacent peaks.");
        require(!has_runner || best - runner >= minimum_peak_gap, "Ambiguous template match: peak gap below minimum.");
        *output = {search.x + location.x, search.y + location.y, pattern.width, pattern.height,
            best, runner, has_runner ? 1 : 0};
    });
}

int vp_caliper_measure(const void* handle, const VpRect* roi, int axis, int first_polarity,
    double minimum_gradient, int measure_pair, VpCaliper* output) {
    return vw::guard([&] {
        require(output != nullptr, "Missing caliper output.");
        *output = {};
        const auto& source = checked_image(handle);
        require((axis == 0 || axis == 1) && (first_polarity == 0 || first_polarity == 1) &&
            (measure_pair == 0 || measure_pair == 1) && std::isfinite(minimum_gradient) &&
            minimum_gradient > 0 && minimum_gradient <= (source.depth() == CV_16U ? 65535 : 255),
            "Invalid caliper configuration or raw gradient threshold.");
        const auto zone = checked_roi(roi, source.size());
        const int length = axis == 0 ? zone.width : zone.height;
        require(length >= 4, "Caliper profile requires at least four samples.");
        const cv::Mat gray = vw::gray(source(zone));
        cv::Mat profile;
        cv::reduce(gray, profile, axis == 0 ? 0 : 1, cv::REDUCE_AVG, CV_64F);
        std::vector<double> gradient(static_cast<size_t>(length - 1));
        const double* samples = profile.ptr<double>();
        for (int i = 0; i < length - 1; ++i) gradient[static_cast<size_t>(i)] = samples[i + 1] - samples[i];
        const double origin = axis == 0 ? zone.x : zone.y;
        const auto first = find_edge(gradient, first_polarity, minimum_gradient);
        VpCaliper result{origin + first.position, first.gradient, 0, 0, 0, 0};
        if (measure_pair) {
            const auto second = find_edge(gradient, 1 - first_polarity, minimum_gradient);
            require(second.position > first.position, "Caliper edge pair is not in the requested order.");
            result.second_position = origin + second.position;
            result.second_gradient = second.gradient;
            result.distance = second.position - first.position;
            result.has_second = 1;
        }
        *output = result;
    });
}

int vp_fit_line(const VpPoint* points, int count, VpLineFit* output) {
    return vw::guard([&] {
        require(output != nullptr, "Missing line fit output.");
        *output = {};
        const auto p = normalize_points(points, count, 2);
        cv::PCA pca(p.values, cv::Mat(), cv::PCA::DATA_AS_ROW);
        const double major = pca.eigenvalues.at<double>(0);
        const double minor = pca.eigenvalues.at<double>(1);
        require(major > 0 && minor / major < 0.99, "Line direction is ambiguous.");
        double dx = pca.eigenvectors.at<double>(0,0), dy = pca.eigenvectors.at<double>(0,1);
        if (dx < 0 || (dx == 0 && dy < 0)) { dx = -dx; dy = -dy; }
        // Orthogonal least squares (PCA), RMS point-to-line distance in pixels.
        double squared = 0;
        for (int i = 0; i < count; ++i) {
            const double residual = -dy * p.values.at<double>(i,0) + dx * p.values.at<double>(i,1);
            squared += residual * residual;
        }
        *output = {p.center.x, p.center.y, dx, dy, p.scale * std::sqrt(squared / count)};
    });
}

int vp_fit_circle(const VpPoint* points, int count, VpCircleFit* output) {
    return vw::guard([&] {
        require(output != nullptr, "Missing circle fit output.");
        *output = {};
        const auto p = normalize_points(points, count, 3);
        cv::Mat design(count, 3, CV_64F), target(count, 1, CV_64F);
        for (int i = 0; i < count; ++i) {
            const double x = p.values.at<double>(i,0), y = p.values.at<double>(i,1);
            design.at<double>(i,0) = 2*x; design.at<double>(i,1) = 2*y; design.at<double>(i,2) = 1;
            target.at<double>(i) = x*x + y*y;
        }
        cv::Mat singular, solution;
        cv::SVD::compute(design, singular);
        require(singular.at<double>(2) > singular.at<double>(0) * 1e-6, "Circle points are collinear or ill-conditioned.");
        require(cv::solve(design, target, solution, cv::DECOMP_SVD), "Circle fitting failed.");
        const double x = solution.at<double>(0), y = solution.at<double>(1);
        const double r2 = solution.at<double>(2) + x*x + y*y;
        require(std::isfinite(r2) && r2 > 0, "Circle radius is invalid.");
        const double radius = std::sqrt(r2);
        double squared = 0;
        for (int i = 0; i < count; ++i) {
            const double distance = std::hypot(p.values.at<double>(i,0) - x, p.values.at<double>(i,1) - y);
            const double residual = distance - radius;
            squared += residual * residual;
        }
        *output = {p.center.x + x*p.scale, p.center.y + y*p.scale, radius*p.scale,
            std::sqrt(squared/count)*p.scale};
        require(std::isfinite(output->x) && std::isfinite(output->y) &&
            std::isfinite(output->radius) && std::isfinite(output->rms), "Circle fitting returned nonfinite values.");
    });
}
