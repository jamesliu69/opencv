#include "quality_codes.h"
#include <opencv2/core.hpp>
#include <opencv2/imgproc.hpp>
#include <opencv2/imgcodecs.hpp>
#include <opencv2/objdetect.hpp>
#include <algorithm>
#include <cmath>
#include <iostream>
#include <memory>
#include <stdexcept>
#include <string>
#include <vector>

namespace {
using Image = std::unique_ptr<void, decltype(&vp_image_release)>;
using Codes = std::unique_ptr<void, decltype(&vp_qr_release)>;

void expect(bool condition, const char* message) {
    if (!condition) throw std::runtime_error(message);
}
void check(int status) {
    if (status != 0) throw std::runtime_error(vp_error());
}
void near(double value, double expected, const char* message) {
    if (!std::isfinite(value) || std::abs(value - expected) > 1e-6 * std::max(1.0, std::abs(expected))) {
        std::cerr << message << ": expected " << expected << ", got " << value << '\n';
        throw std::runtime_error(message);
    }
}
Image raw(const cv::Mat& mat, int format) {
    const cv::Mat pixels = mat.clone();
    void* handle = nullptr;
    check(vp_samples(pixels.data, static_cast<int>(pixels.total() * pixels.elemSize()),
        pixels.cols, pixels.rows, static_cast<int>(pixels.step[0]), format, &handle));
    return Image(handle, vp_image_release);
}
Codes detect(const Image& image, const VpRect* roi = nullptr) {
    void* handle = nullptr;
    check(vp_qr_detect(image.get(), roi, &handle));
    return Codes(handle, vp_qr_release);
}
int count(const Codes& codes) {
    int n = -1;
    check(vp_qr_count(codes.get(), &n));
    return n;
}
std::string text(const Codes& codes, int index, VpQrItem& item) {
    check(vp_qr_item(codes.get(), index, &item));
    expect(item.text_length >= 0, "Negative QR text length");
    std::string value(static_cast<size_t>(item.text_length), '\0');
    check(vp_qr_text(codes.get(), index, reinterpret_cast<unsigned char*>(value.data()), item.text_length));
    return value;
}
void quality() {
    cv::Mat gray(5, 5, CV_16UC1, cv::Scalar(65000));
    cv::Rect zone(1, 1, 3, 3);
    gray(zone).setTo(30000);
    gray.at<uint16_t>(2, 2) = 31000;
    auto image = raw(gray, 1);
    VpRect roi{1,1,3,3};
    VpQuality q{};
    check(vp_quality_measure(image.get(), &roi, &q));
    expect(q.bit_depth == 16, "Raw 16-bit depth lost");
    near(q.mean, 30000.0 + 1000.0 / 9.0, "Mean");
    near(q.standard_deviation, 1000.0 * std::sqrt(8.0) / 9.0, "Population stddev");
    near(q.minimum, 30000, "Minimum");
    near(q.maximum, 31000, "Maximum");
    // ROI-local REFLECT_101 Laplacian: corners 0, edges +2000, center -4000.
    near(q.laplacian_variance, 32000000.0 / 9.0 - std::pow(4000.0 / 9.0, 2), "Laplacian variance");
    VpRect pixel{2,2,1,1};
    check(vp_quality_measure(image.get(), &pixel, &q));
    near(q.mean, 31000, "Single pixel mean");
    near(q.standard_deviation, 0, "Single pixel deviation");
    near(q.laplacian_variance, 0, "Single pixel focus");
    VpRect invalid{4,4,2,2};
    expect(vp_quality_measure(image.get(), &invalid, &q) != 0, "Invalid ROI accepted");
    auto bgr = raw(cv::Mat(3, 3, CV_8UC3, cv::Scalar(0,0,255)), 2);
    check(vp_quality_measure(bgr.get(), nullptr, &q));
    expect(q.bit_depth == 8, "Wrong 8-bit depth");
    near(q.mean, 76, "BGR grayscale conversion");
    near(q.minimum, 76, "BGR min");
    near(q.maximum, 76, "BGR max");
    near(q.standard_deviation, 0, "Constant image deviation");
    near(q.laplacian_variance, 0, "Constant image focus");
}

cv::Mat qr(const std::string& value, bool damaged = false) {
    cv::Mat modules;
    cv::QRCodeEncoder::create()->encode(value, modules);
    if (damaged) {
        // Preserve the three finder patterns while destroying most data modules.
        const int border = 2;
        const int side = modules.rows - border * 2;
        for (int y = 0; y < side; ++y)
            for (int x = 0; x < side; ++x) {
                const bool finder = (x < 8 && y < 8) || (x >= side-8 && y < 8) || (x < 8 && y >= side-8);
                if (!finder && x != 6 && y != 6) modules.at<unsigned char>(y+border,x+border) = 255;
            }
    }
    cv::Mat enlarged;
    cv::resize(modules, enlarged, cv::Size(), 10, 10, cv::INTER_NEAREST);
    cv::copyMakeBorder(enlarged, enlarged, 30, 30, 30, 30, cv::BORDER_CONSTANT, cv::Scalar(255));
    return enlarged;
}

void qr_codes() {
    const std::string first = "VISIONPRO-QR-123";
    const std::string second = "VISIONPRO-SECOND";
    auto a = qr(first);
    auto b = qr(second);
    constexpr int offsetX = 31, offsetY = 47;
    cv::Mat canvas(a.rows+offsetY+30, a.cols+offsetX+30, CV_8UC1, cv::Scalar(255));
    a.copyTo(canvas(cv::Rect(offsetX, offsetY, a.cols, a.rows)));
    auto image = raw(canvas, 0);
    VpRect roi{offsetX,offsetY,a.cols,a.rows};
    auto codes = detect(image, &roi);
    expect(count(codes) == 1, "Single QR not detected");
    VpQrItem item{};
    expect(text(codes, 0, item) == first, "QR decoder failed known payload");
    const float coordinates[] = {item.x0,item.y0,item.x1,item.y1,item.x2,item.y2,item.x3,item.y3};
    for (int i = 0; i < 8; i += 2)
        expect(coordinates[i] >= offsetX+30 && coordinates[i] < offsetX+a.cols-30 &&
            coordinates[i+1] >= offsetY+30 && coordinates[i+1] < offsetY+a.rows-30, "ROI corners not in original coordinates");
    expect(vp_qr_item(codes.get(), 1, &item) != 0, "Invalid QR index accepted");
    unsigned char byte = 0;
    expect(vp_qr_text(codes.get(), 0, &byte, 1) != 0, "Short QR text buffer accepted");

    // Separate two symbols in one image.
    cv::Mat multi(std::max(a.rows,b.rows)+60, a.cols+b.cols+120, CV_8UC1, cv::Scalar(255));
    a.copyTo(multi(cv::Rect(10,20,a.cols,a.rows)));
    b.copyTo(multi(cv::Rect(a.cols+90,30,b.cols,b.rows)));
    auto multi_image = raw(multi, 0);
    auto multi_codes = detect(multi_image);
    expect(count(multi_codes) == 2, "Multiple QR symbols not detected");
    std::vector<std::string> payloads;
    for (int i=0;i<2;++i) payloads.push_back(text(multi_codes,i,item));
    std::sort(payloads.begin(), payloads.end());
    expect(payloads == std::vector<std::string>{first,second}, "Multi QR text association failed");

    auto broken = raw(qr(first,true), 0);
    auto undecoded = detect(broken);
    expect(count(undecoded) == 1, "Damaged QR finder patterns not detected");
    expect(text(undecoded,0,item).empty(), "Damaged QR falsely decoded");

    auto blank = raw(cv::Mat(100,100,CV_8UC1,cv::Scalar(255)), 0);
    expect(count(detect(blank)) == 0, "Blank image falsely detected QR");
    auto sixteen = raw(cv::Mat(100,100,CV_16UC1,cv::Scalar(65535)), 1);
    void* invalid = nullptr;
    expect(vp_qr_detect(sixteen.get(), nullptr, &invalid) != 0 && invalid == nullptr, "16-bit QR accepted");
    VpRect outside{-1,0,100,100};
    expect(vp_qr_detect(blank.get(), &outside, &invalid) != 0 && invalid == nullptr, "Invalid QR ROI accepted");
    // Test-generated image for a managed P/Invoke smoke check.
    expect(cv::imwrite("quality_codes_fixture.png", canvas), "Could not write QR fixture");
    expect(cv::imwrite("quality_codes_undecoded.png", qr(first,true)), "Could not write damaged QR fixture");
}
}

int main() {
    try {
        quality();
        qr_codes();
        std::cout << "Image quality and QR checks passed\n";
        return 0;
    } catch (const std::exception& error) {
        std::cerr << error.what() << '\n';
        return 1;
    }
}
