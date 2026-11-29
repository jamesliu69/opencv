#include "measurement_tools.h"
#include "bridge_support.h"
#include <algorithm>
#include <cmath>
#include <limits>
#include <optional>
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

std::optional<Edge> refine_edge(const std::vector<double>& gradient, size_t start, size_t end,
    double sign) {
    if (start == 0 || end + 1 >= gradient.size() || end - start > 1) return std::nullopt;
    const auto value = [&](size_t i) { return gradient[i] * sign; };
    const double peak = value(start);
    double position = (static_cast<double>(start) + static_cast<double>(end)) / 2.0 + 0.5;
    double refined = peak;
    if (start == end) {
        const double left = value(start - 1), right = value(start + 1);
        const double curvature = left - 2 * peak + right;
        const double delta = 0.5 * (left - right) / curvature;
        if (!std::isfinite(delta) || std::abs(delta) > 0.5) return std::nullopt;
        position += delta;
        refined = peak - 0.25 * (left - right) * delta;
    }
    if (!std::isfinite(position) || !std::isfinite(refined)) return std::nullopt;
    return Edge{position, sign * refined};
}

std::optional<Edge> find_edge(const std::vector<double>& gradient, int polarity, double minimum,
    bool first_only) {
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
            auto candidate = refine_edge(gradient, start, end, sign);
            if (!candidate) {
                require(first_only, "Invalid caliper edge peak or subpixel interpolation.");
            } else if (first_only) {
                return candidate;
            } else {
                require(++count == 1, "Multiple qualifying caliper edges of the requested polarity.");
                edge = *candidate;
            }
        }
        start = end + 1;
    }
    if (first_only) return std::nullopt;
    require(count == 1, "No qualifying caliper edge of the requested polarity.");
    return edge;
}

double bilinear_sample(const cv::Mat& image, double x, double y) {
    x = std::clamp(x, 0.0, static_cast<double>(image.cols - 1));
    y = std::clamp(y, 0.0, static_cast<double>(image.rows - 1));
    const int x0 = static_cast<int>(std::floor(x)), y0 = static_cast<int>(std::floor(y));
    const int x1 = std::min(x0 + 1, image.cols - 1), y1 = std::min(y0 + 1, image.rows - 1);
    const double fx = x - x0, fy = y - y0;
    const double top = image.at<double>(y0, x0) * (1 - fx) + image.at<double>(y0, x1) * fx;
    const double bottom = image.at<double>(y1, x0) * (1 - fx) + image.at<double>(y1, x1) * fx;
    return top * (1 - fy) + bottom * fy;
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
        const auto first = find_edge(gradient, first_polarity, minimum_gradient, false);
        VpCaliper result{origin + first->position, first->gradient, 0, 0, 0, 0};
        if (measure_pair) {
            const auto second = find_edge(gradient, 1 - first_polarity, minimum_gradient, false);
            require(second->position > first->position, "Caliper edge pair is not in the requested order.");
            result.second_position = origin + second->position;
            result.second_gradient = second->gradient;
            result.distance = second->position - first->position;
            result.has_second = 1;
        }
        *output = result;
    });
}

int vp_sample_radial_edges(const void* handle, double center_x, double center_y,
    double minimum_radius, double maximum_radius, int ray_count, int polarity, double minimum_gradient,
    VpPoint* output, int capacity, int* output_count) {
    return vw::guard([&] {
        require(output_count != nullptr, "Missing radial edge count output.");
        *output_count = 0;
        require(output != nullptr && capacity >= 0, "Missing radial edge point buffer or invalid capacity.");
        const auto& source = checked_image(handle);
        require(ray_count >= 4 && ray_count <= 4096 && capacity >= ray_count,
            "Radial ray count or output capacity is outside 4..4096.");
        require((polarity == 0 || polarity == 1) && std::isfinite(minimum_gradient) &&
            minimum_gradient > 0 && minimum_gradient <= (source.depth() == CV_16U ? 65535 : 255),
            "Invalid radial edge polarity or raw gradient threshold.");
        require(std::isfinite(center_x) && std::isfinite(center_y) &&
            center_x >= 0 && center_y >= 0 && center_x <= source.cols - 1 && center_y <= source.rows - 1 &&
            std::isfinite(minimum_radius) && std::isfinite(maximum_radius) &&
            minimum_radius >= 0 && maximum_radius > minimum_radius && maximum_radius - minimum_radius >= 3 &&
            center_x - maximum_radius >= 0 && center_y - maximum_radius >= 0 &&
            center_x + maximum_radius <= source.cols - 1 && center_y + maximum_radius <= source.rows - 1,
            "Radial center and complete radius interval must fit inside the image; radius span must be at least 3 px.");

        const int sample_count = static_cast<int>(std::floor(maximum_radius - minimum_radius)) + 1;
        require(sample_count >= 4, "Radial profile requires at least four samples.");
        const cv::Mat gray = vw::gray(source);
        cv::Mat gray64;
        gray.convertTo(gray64, CV_64F);
        std::vector<double> profile(static_cast<size_t>(sample_count));
        std::vector<double> gradient(static_cast<size_t>(sample_count - 1));
        const double full_turn = 2 * std::acos(-1.0);
        for (int ray = 0; ray < ray_count; ++ray) {
            const double angle = full_turn * ray / ray_count;
            const double dx = std::cos(angle), dy = std::sin(angle);
            for (int sample = 0; sample < sample_count; ++sample) {
                const double radius = minimum_radius + sample;
                profile[static_cast<size_t>(sample)] =
                    bilinear_sample(gray64, center_x + radius * dx, center_y + radius * dy);
            }
            for (int sample = 0; sample < sample_count - 1; ++sample)
                gradient[static_cast<size_t>(sample)] =
                    profile[static_cast<size_t>(sample + 1)] - profile[static_cast<size_t>(sample)];
            const auto edge = find_edge(gradient, polarity, minimum_gradient, true);
            if (edge) {
                const double radius = minimum_radius + edge->position;
                output[*output_count] = {
                    static_cast<float>(center_x + radius * dx),
                    static_cast<float>(center_y + radius * dy)
                };
                ++*output_count;
            }
        }
    });
}

int vp_sample_band_edges(const void* handle, const VpRect* roi, int axis, int polarity,
    double minimum_gradient, int stride, VpPoint* output, int capacity, int* output_count) {
    return vw::guard([&] {
        require(output_count != nullptr, "Missing band edge count output.");
        *output_count = 0;
        require(output != nullptr && capacity >= 0, "Missing band edge point buffer or invalid capacity.");
        const auto& source = checked_image(handle);
        require((axis == 0 || axis == 1) && (polarity == 0 || polarity == 1) &&
            std::isfinite(minimum_gradient) && minimum_gradient > 0 &&
            minimum_gradient <= (source.depth() == CV_16U ? 65535 : 255) && stride >= 1,
            "Invalid band edge axis, polarity, stride, or raw gradient threshold.");
        const auto zone = checked_roi(roi, source.size());
        const int profile_length = axis == 0 ? zone.width : zone.height;
        const int perpendicular_length = axis == 0 ? zone.height : zone.width;
        require(profile_length >= 4, "Band edge profile requires at least four samples.");
        const int profile_count = (perpendicular_length - 1) / stride + 1;
        require(profile_count >= 1 && profile_count <= 4096 && capacity >= profile_count,
            "Band profile count or output capacity is outside 1..4096.");

        const cv::Mat gray = vw::gray(source(zone));
        std::vector<double> profile(static_cast<size_t>(profile_length));
        std::vector<double> gradient(static_cast<size_t>(profile_length - 1));
        const auto sample = [&](int x, int y) {
            return gray.depth() == CV_8U ? static_cast<double>(gray.at<uint8_t>(y, x)) :
                static_cast<double>(gray.at<uint16_t>(y, x));
        };
        for (int line = 0, offset = 0; line < profile_count; ++line, offset += stride) {
            for (int position = 0; position < profile_length; ++position) {
                const int x = axis == 0 ? position : offset;
                const int y = axis == 0 ? offset : position;
                profile[static_cast<size_t>(position)] = sample(x, y);
            }
            for (int position = 0; position < profile_length - 1; ++position)
                gradient[static_cast<size_t>(position)] =
                    profile[static_cast<size_t>(position + 1)] - profile[static_cast<size_t>(position)];
            const auto edge = find_edge(gradient, polarity, minimum_gradient, true);
            if (edge) {
                const double x = axis == 0 ? zone.x + edge->position : zone.x + offset;
                const double y = axis == 0 ? zone.y + offset : zone.y + edge->position;
                output[*output_count] = {static_cast<float>(x), static_cast<float>(y)};
                ++*output_count;
            }
        }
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
