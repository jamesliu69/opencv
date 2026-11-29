#include "registration_tools.h"
#include <opencv2/imgproc.hpp>
#include <opencv2/geometry.hpp>
#include <cmath>
#include <iostream>
#include <stdexcept>

namespace {
void check(bool ok, const char* label) {
    if (!ok) throw std::runtime_error(std::string(label) + ": " + vp_error());
}
cv::Mat texture(int depth = CV_8U) {
    cv::Mat result(160, 192, CV_8U);
    cv::RNG rng(72819);
    rng.fill(result, cv::RNG::UNIFORM, 20, 230);
    cv::GaussianBlur(result, result, {3, 3}, .7);
    if (depth == CV_16U) result.convertTo(result, CV_16U, 32, 12000);
    return result;
}
cv::Mat move(const cv::Mat& a, const cv::Matx23d& m) {
    cv::Mat b;
    cv::warpAffine(a, b, m, a.size(), cv::INTER_LINEAR, cv::BORDER_REFLECT_101);
    return b;
}
struct Image {
    void* handle = nullptr;
    explicit Image(const cv::Mat& a) {
        check(vp_samples(a.data, static_cast<int>(a.step * a.rows), a.cols, a.rows,
            static_cast<int>(a.step), a.depth() == CV_16U ? 1 : 0, &handle) == 0, "samples");
    }
    ~Image() { vp_image_release(handle); }
    Image(const Image&) = delete;
    Image& operator=(const Image&) = delete;
};
VpRegistrationResult run(const cv::Mat& a, const cv::Mat& b, int mode, const VpRect* r = nullptr) {
    Image ref(a), candidate(b);
    VpRegistrationResult out{};
    check(vp_register_images(candidate.handle, ref.handle, r, mode, 12, .8, .04, .3, &out) == 0,
        "registration");
    check(out.correlation >= .8 && out.peak_gap >= .04 && out.phase_response >= .3, "confidence");
    return out;
}
void rejects(const cv::Mat& a, const cv::Mat& b, int mode, int bound = 12, const VpRect* roi = nullptr) {
    Image ref(a), candidate(b);
    VpRegistrationResult out{1,1,1,1,1,1,1,1,1,1,1};
    check(vp_register_images(candidate.handle, ref.handle, roi, mode, bound, .8, .04, .3, &out) != 0,
        "expected rejection");
    check(out.m00 == 0 && out.correlation == 0 && out.center_offset_y == 0, "failure clears result");
}
void near(double value, double expected, double tolerance, const char* label) {
    if (std::abs(value - expected) > tolerance) {
        std::cerr << label << ": " << value << " expected " << expected << '\n';
        throw std::runtime_error(label);
    }
}
}
int main() {
    try {
        const auto a = texture();
        const auto b = move(a, {1, 0, 5, 0, 1, -4});
        auto phase = run(a, b, 0);
        near(phase.center_offset_x, 5, .5, "phase x");
        near(phase.center_offset_y, -4, .5, "phase y");
        near(phase.m00, 1, 0, "phase identity");
        const auto fractional = move(a, {1, 0, -3.375, 0, 1, 2.625});
        auto ecc = run(a, fractional, 1);
        near(ecc.m02, -3.375, .25, "ECC x");
        near(ecc.m12, 2.625, .25, "ECC y");
        const cv::Matx23d affine(1.004, .008, 2, -.006, 1.005, -2);
        const auto warped = move(a, affine);
        const VpRect roi{20, 16, 150, 128};
        auto pose = run(a, warped, 2, &roi);
        near(pose.m00, affine(0,0), .004, "affine m00");
        near(pose.m01, affine(0,1), .004, "affine m01");
        near(pose.m10, affine(1,0), .004, "affine m10");
        near(pose.m11, affine(1,1), .004, "affine m11");
        near(pose.m02, affine(0,2), .5, "affine global x");
        near(pose.m12, affine(1,2), .5, "affine global y");
        const auto a16 = texture(CV_16U);
        const auto b16 = move(a16, {1, 0, -4, 0, 1, 3});
        auto p16 = run(a16, b16, 0);
        near(p16.m02, -4, .5, "16-bit phase x");
        near(p16.m12, 3, .5, "16-bit phase y");
        cv::Mat flat(a.size(), CV_8U, cv::Scalar(100));
        rejects(flat, flat, 0);
        cv::Mat periodic(a.size(), CV_8U);
        cv::RNG rng(521);
        cv::Mat tile(8, 8, CV_8U);
        rng.fill(tile, cv::RNG::UNIFORM, 0, 255);
        cv::repeat(tile, 20, 24, periodic);
        rejects(periodic, periodic, 0);
        rejects(periodic, periodic, 1);
        rejects(periodic, periodic, 2);
        rejects(a, move(a, {1,0,20,0,1,0}), 0);
        cv::Mat unrelated(a.size(), CV_8U);
        rng.fill(unrelated, cv::RNG::UNIFORM, 0, 255);
        rejects(a, unrelated, 1);
        rejects(a, a16, 0);
        rejects(a, b, 0, 1);
        const VpRect invalid{190, 0, 10, 100};
        rejects(a, b, 0, 12, &invalid);
        std::cout << "PASS phase, subpixel ECC, affine global ROI, Mono16, ambiguity, bounds and invalid input\n";
        return 0;
    } catch (const std::exception& error) {
        std::cerr << error.what() << '\n';
        return 1;
    }
}
