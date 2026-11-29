#include "registration_tools.h"
#include "bridge_support.h"
#include <opencv2/video/tracking.hpp>
#include <algorithm>
#include <array>
#include <cmath>
#include <limits>

namespace {
void require(bool ok, const char* message) {
    if (!ok) throw std::invalid_argument(message);
}

cv::Rect region(const VpRect* roi, cv::Size size, int shift) {
    cv::Rect r(0, 0, size.width, size.height);
    if (roi) {
        require(roi->x >= 0 && roi->y >= 0 && roi->width > 0 && roi->height > 0 &&
            int64_t(roi->x) + roi->width <= size.width &&
            int64_t(roi->y) + roi->height <= size.height, "Registration ROI outside image.");
        r = {roi->x, roi->y, roi->width, roi->height};
    }
    require(r.width >= 2 * (shift + 2) + 24 && r.height >= 2 * (shift + 2) + 24 &&
        shift <= r.width / 4 && shift <= r.height / 4 &&
        int64_t(r.width) * r.height <= 1048576 && r.width <= 2048 && r.height <= 2048,
        "Registration ROI needs a 24x24 valid core, quarter-image shift bound and at most 1 MP/2048 px per axis.");
    return r;
}

cv::Mat normalize(const cv::Mat& image) {
    cv::Mat gray;
    vw::gray(image).convertTo(gray, CV_32F);
    cv::Scalar mean, deviation;
    cv::meanStdDev(gray, mean, deviation);
    require(deviation[0] >= 1.0, "Registration requires grayscale texture.");
    gray = (gray - mean[0]) / deviation[0];
    return gray;
}

// Reject aperture ambiguity (e.g. a single edge or parallel stripes) using
// the smaller eigenvalue of the two-dimensional gradient structure tensor.
void require_texture(const cv::Mat& gray) {
    cv::Mat dx, dy;
    cv::Sobel(gray, dx, CV_32F, 1, 0, 3);
    cv::Sobel(gray, dy, CV_32F, 0, 1, 3);
    const double xx = dx.dot(dx), yy = dy.dot(dy), xy = dx.dot(dy);
    const double trace = xx + yy;
    const double small = (trace - std::hypot(xx - yy, 2 * xy)) / 2;
    require(std::isfinite(trace) && trace > 0 && small / trace >= .02,
        "Registration texture is directionally ambiguous.");
}

double correlation(const cv::Mat& a, const cv::Mat& b) {
    cv::Scalar ma, sa, mb, sb;
    cv::meanStdDev(a, ma, sa);
    cv::meanStdDev(b, mb, sb);
    require(sa[0] >= .02 && sb[0] >= .02, "Registration overlap has insufficient texture.");
    cv::Mat value;
    cv::matchTemplate(a, b, value, cv::TM_CCOEFF_NORMED);
    const double score = value.at<float>(0, 0);
    require(std::isfinite(score), "Non-finite registration correlation.");
    return score;
}

struct Seed { cv::Point2d shift; double response, gap; };
Seed locate(const cv::Mat& reference, const cv::Mat& candidate, const cv::Rect& core,
    int bound, double min_gap, double min_response, double min_score) {
    require_texture(reference(core));
    require_texture(candidate(core));
    cv::Mat window;
    cv::createHanningWindow(window, reference.size(), CV_32F);
    double response = 0;
    const cv::Point2d phase = cv::phaseCorrelate(reference.clone(), candidate.clone(), window, &response);
    require(std::isfinite(phase.x) && std::isfinite(phase.y) && std::isfinite(response) &&
        response >= min_response, "Registration phase response is too weak.");
    require(std::abs(phase.x) <= bound && std::abs(phase.y) <= bound,
        "Registration phase shift exceeds the configured bound.");

    // Independently search all integer shifts in the declared domain. A
    // constant-sized central template avoids inflated scores at tiny overlaps.
    const cv::Rect search(core.x - bound, core.y - bound,
        core.width + 2 * bound, core.height + 2 * bound);
    cv::Mat scores;
    cv::matchTemplate(candidate(search), reference(core), scores, cv::TM_CCOEFF_NORMED);
    require(cv::checkRange(scores), "Non-finite registration search scores.");
    double best = 0;
    cv::Point peak;
    cv::minMaxLoc(scores, nullptr, &best, nullptr, &peak);
    require(best >= min_score, "Registration search correlation is too weak.");
    const cv::Point2d integer_shift(peak.x - bound, peak.y - bound);
    require(cv::norm(phase - integer_shift) <= 1.5, "Phase and bounded search disagree.");
    double alternate = -1;
    for (int y = 0; y < scores.rows; ++y)
        for (int x = 0; x < scores.cols; ++x)
            if (std::abs(x - peak.x) > 1 || std::abs(y - peak.y) > 1)
                alternate = std::max(alternate, static_cast<double>(scores.at<float>(y, x)));
    require(best - alternate >= min_gap, "Ambiguous registration: competing translation peak.");
    return {phase, response, best - alternate};
}

using Transform = cv::Matx23d;
cv::Point2d project(const Transform& m, cv::Point2d p) {
    return {m(0, 0) * p.x + m(0, 1) * p.y + m(0, 2),
        m(1, 0) * p.x + m(1, 1) * p.y + m(1, 2)};
}
std::array<cv::Point2d, 4> corners(cv::Size size) {
    return {cv::Point2d(0, 0), cv::Point2d(size.width - 1, 0),
        cv::Point2d(0, size.height - 1), cv::Point2d(size.width - 1, size.height - 1)};
}
void validate_transform(const Transform& m, cv::Size size, int bound) {
    require(cv::checkRange(cv::Mat(m)), "Registration transform is non-finite.");
    const cv::Matx22d linear(m(0, 0), m(0, 1), m(1, 0), m(1, 1));
    cv::Mat singular;
    cv::SVD::compute(cv::Mat(linear), singular);
    require(cv::determinant(linear) > 0 && singular.at<double>(0) <= 1.15 &&
        singular.at<double>(1) >= .85, "Registration affine geometry exceeds supported scale/shear.");
    for (const auto p : corners(size)) {
        const auto d = project(m, p) - p;
        require(std::abs(d.x) <= bound && std::abs(d.y) <= bound,
            "Registration transform exceeds the configured corner displacement bound.");
    }
}

Transform ecc(const cv::Mat& reference, const cv::Mat& candidate, const Transform& initial,
    int motion, double minimum_score) {
    cv::Mat warp;
    cv::Mat(initial).convertTo(warp, CV_32F);
    const double score = cv::findTransformECC(reference, candidate, warp, motion,
        cv::TermCriteria(cv::TermCriteria::COUNT | cv::TermCriteria::EPS, 50, 1e-6),
        cv::noArray(), 5);
    require(std::isfinite(score) && score >= minimum_score, "ECC confidence is too weak.");
    Transform result;
    for (int i = 0; i < 2; ++i)
        for (int j = 0; j < 3; ++j)
            result(i, j) = warp.at<float>(i, j);
    return result;
}
}

VP_API int vp_register_images(const void* candidate_handle, const void* reference_handle,
    const VpRect* roi, int mode, int bound, double min_score, double min_gap,
    double min_response, VpRegistrationResult* output) {
    return vw::guard([&] {
        require(output != nullptr, "Missing registration output.");
        *output = {};
        require(mode >= 0 && mode <= 2 && bound >= 2 && bound <= 64 &&
            std::isfinite(min_score) && min_score >= .7 && min_score <= 1 &&
            std::isfinite(min_gap) && min_gap >= .02 && min_gap <= 1 &&
            std::isfinite(min_response) && min_response >= .2 && min_response <= 1,
            "Invalid registration configuration.");
        const auto& candidate = vw::matrix(candidate_handle);
        const auto& reference = vw::matrix(reference_handle);
        require(candidate.size() == reference.size() && candidate.depth() == reference.depth() &&
            (reference.depth() == CV_8U || reference.depth() == CV_16U) &&
            (reference.channels() == 1 || reference.channels() == 3) &&
            (candidate.channels() == 1 || candidate.channels() == 3),
            "Registration requires equal image size and bit depth, Mono/BGR 8/16-bit.");
        const auto r = region(roi, reference.size(), bound);
        const int margin = bound + 2;
        const cv::Rect core(margin, margin, r.width - 2 * margin, r.height - 2 * margin);
        const auto a = normalize(reference(r));
        const auto b = normalize(candidate(r));
        const auto forward = locate(a, b, core, bound, min_gap, min_response, mode == 2 ? .5 : min_score);
        const auto backward = locate(b, a, core, bound, min_gap, min_response, mode == 2 ? .5 : min_score);
        require(cv::norm(forward.shift + backward.shift) <= 1.5,
            "Registration forward and reverse phase shifts disagree.");
        Transform m(1, 0, forward.shift.x, 0, 1, forward.shift.y);
        Transform reverse(1, 0, backward.shift.x, 0, 1, backward.shift.y);
        if (mode != 0) {
            const int motion = mode == 1 ? cv::MOTION_TRANSLATION : cv::MOTION_AFFINE;
            m = ecc(a, b, m, motion, min_score);
            reverse = ecc(b, a, reverse, motion, min_score);
        }
        validate_transform(m, r.size(), bound);
        validate_transform(reverse, r.size(), bound);
        for (const auto p : corners(r.size()))
            require(cv::norm(project(reverse, project(m, p)) - p) <= 1.0,
                "Registration forward/reverse transforms disagree.");
        cv::Mat aligned, reverse_aligned;
        cv::warpAffine(b, aligned, m, a.size(), cv::INTER_LINEAR | cv::WARP_INVERSE_MAP);
        cv::warpAffine(a, reverse_aligned, reverse, b.size(), cv::INTER_LINEAR | cv::WARP_INVERSE_MAP);
        const double score = std::min(correlation(a(core), aligned(core)),
            correlation(b(core), reverse_aligned(core)));
        require(score >= min_score, "Registration independently validated overlap correlation is too weak.");
        const cv::Point2d center((r.width - 1) / 2.0, (r.height - 1) / 2.0);
        const auto delta = project(m, center) - center;
        // Convert local ROI mapping to full-image coordinates.
        const double tx = m(0, 2) + r.x - m(0, 0) * r.x - m(0, 1) * r.y;
        const double ty = m(1, 2) + r.y - m(1, 0) * r.x - m(1, 1) * r.y;
        *output = {m(0, 0), m(0, 1), tx, m(1, 0), m(1, 1), ty,
            delta.x, delta.y, score, std::min(forward.response, backward.response),
            std::min(forward.gap, backward.gap)};
    });
}
