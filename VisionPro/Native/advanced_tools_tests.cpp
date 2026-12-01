#include "advanced_tools.h"
#include <opencv2/core.hpp>
#include <opencv2/imgproc.hpp>
#include <opencv2/imgcodecs.hpp>
#include <cmath>
#include <iostream>
#include <memory>
#include <stdexcept>
#include <vector>

namespace {
using Image = std::unique_ptr<void, decltype(&vp_image_release)>;
void expect(bool condition, const char* message) {
    if (!condition) throw std::runtime_error(message);
}
void check(int status) {
    if (status != 0) throw std::runtime_error(vp_error());
}
void near(double actual, double expected, double tolerance = 1e-6) {
    if (!std::isfinite(actual) || std::abs(actual-expected) > tolerance) {
        std::cerr << "Expected " << expected << ", got " << actual << '\n';
        throw std::runtime_error("Numerical truth mismatch.");
    }
}
Image raw(const cv::Mat& mat, int format) {
    void* handle = nullptr;
    // Preserve source stride, including padding between rows.
    check(vp_samples(mat.data, static_cast<int>((mat.rows-1)*mat.step[0]+mat.cols*mat.elemSize()),
        mat.cols, mat.rows, static_cast<int>(mat.step[0]), format, &handle));
    return Image(handle, vp_image_release);
}
Image png(const cv::Mat& mat) {
    std::vector<unsigned char> data;
    expect(cv::imencode(".png", mat, data), "PNG fixture encoding failed.");
    void* handle = nullptr;
    check(vp_open(data.data(), static_cast<int>(data.size()), &handle));
    return Image(handle, vp_image_release);
}
void blobs() {
    cv::Mat padded(40,50,CV_16UC1,cv::Scalar(30000));
    cv::Mat image = padded(cv::Rect(0,0,40,40));
    image(cv::Rect(5,6,10,8)).setTo(30001);
    image(cv::Rect(20,18,5,4)).setTo(30001);
    image.at<uint16_t>(10,30) = 30001;
    auto a = raw(image,1);
    const VpRect roi{3,4,32,30};
    VpBlobAnalysis blob{};
    check(vp_analyze_blobs(a.get(), &roi, 30000.5,0,2,&blob));
    expect(blob.count == 2 && blob.total_area_px == 100 && blob.largest_area_px == 80,
        "Blob count or raw 16-bit area mismatch.");
    expect(blob.x==5 && blob.y==6 && blob.width==10 && blob.height==8, "Blob coordinates mismatch.");
    near(blob.centroid_x,9.5); near(blob.centroid_y,9.5);
    near(blob.perimeter_px,32); near(blob.rectangularity,1); near(blob.solidity,1);
    near(blob.circularity, 4*CV_PI*63/(32*32)); near(blob.aspect_ratio,1.25);
    VpContourDetails detail{};
    check(vp_analyze_contour_details(a.get(), &roi, 30000.5, 0, 2, &detail));
    expect(detail.contour_count==2 && detail.hierarchy_depth==1 && detail.geometry_valid==1 &&
        detail.angle_valid==1 && detail.hull_vertices==4 && detail.approximation_vertices==4 &&
        detail.defect_count==0,"Rectangle contour details mismatch.");
    near(detail.hull_area_px,63); near(detail.hull_perimeter_px,32);
    near(detail.rotated_center_x,9.5); near(detail.rotated_center_y,9.5);
    near(detail.rotated_major_px,9); near(detail.rotated_minor_px,7); near(detail.rotated_angle_degrees,0);
    near(detail.maximum_defect_depth_px,0);
    check(vp_analyze_blobs(a.get(), &roi, 30001,0,1,&blob));
    expect(blob.count==0 && blob.largest_area_px==0 && blob.width==0,"Empty foreground mismatch.");
    expect(vp_analyze_blobs(a.get(), &roi,65536,0,1,&blob)!=0,"Out-of-range threshold accepted.");
    expect(vp_analyze_blobs(a.get(), &roi,NAN,0,1,&blob)!=0,"NaN threshold accepted.");
    const VpRect outside{39,0,2,1};
    expect(vp_analyze_blobs(a.get(), &outside,30000,0,1,&blob)!=0,"Invalid ROI accepted.");
    cv::Mat ring(40,40,CV_8UC1,cv::Scalar(255));
    ring(cv::Rect(5,5,20,20)).setTo(0);
    ring(cv::Rect(10,10,5,5)).setTo(255);
    auto b=raw(ring,0);
    check(vp_analyze_blobs(b.get(),nullptr,0,1,1,&blob));
    expect(blob.count==1 && blob.total_area_px==375 && blob.hole_count==1,"Hole count or dark polarity mismatch.");
    check(vp_analyze_contour_details(b.get(), nullptr, 0, 1, 1, &detail));
    expect(detail.contour_count==2 && detail.hierarchy_depth==2 && detail.geometry_valid==1 && detail.angle_valid==0,
        "Hole hierarchy or square angle validity mismatch.");
    cv::Mat concave(40,40,CV_8UC1,cv::Scalar(0));
    concave(cv::Rect(5,5,21,17)).setTo(255);
    concave(cv::Rect(12,5,7,6)).setTo(0);
    auto notch=raw(concave,0);
    check(vp_analyze_contour_details(notch.get(),nullptr,100,0,1,&detail));
    expect(detail.geometry_valid==1 && detail.defect_count==1 && detail.approximation_vertices>=8,
        "Concave polygon mismatch.");
    near(detail.hull_area_px,320); near(detail.maximum_defect_depth_px,6);
    check(vp_analyze_contour_details(notch.get(),nullptr,255,0,1,&detail));
    expect(!detail.geometry_valid && detail.contour_count==0 && detail.hierarchy_depth==0,"Empty contour validity.");
    cv::Mat pixel(3,3,CV_8UC1,cv::Scalar(0));
    pixel.at<unsigned char>(1,1)=255;
    auto tiny=raw(pixel,0);
    check(vp_analyze_blobs(tiny.get(),nullptr,100,0,1,&blob));
    expect(blob.count==1 && blob.largest_area_px==1,"Single-pixel blob lost.");
    near(blob.circularity,0);
    check(vp_analyze_contour_details(tiny.get(),nullptr,100,0,1,&detail));
    expect(detail.contour_count==1 && !detail.geometry_valid,"Degenerate contour must not produce geometry.");
}

// 驗證 16-bit 原始門檻、面積上下限、自動檢區及各階段的全圖像素位置。
void segmentation_preview() {
    cv::Mat pixels(30, 40, CV_16UC1, cv::Scalar(30000));
    pixels(cv::Rect(6, 8, 10, 6)).setTo(30001);
    pixels(cv::Rect(20, 20, 4, 3)).setTo(30001);
    pixels.at<uint16_t>(15, 10) = 30001;
    auto image = raw(pixels, 1);
    const VpRect search{2, 3, 30, 25};
    for (int stage = 0; stage <= 2; ++stage) {
        void* handle = nullptr;
        VpRect detected{};
        check(vp_segmentation_preview(image.get(), &search, 30000.5, 0, 2, 20, stage, &detected, &handle));
        Image preview(handle, vp_image_release);
        int width, height, depth, channels, stride;
        check(vp_image_info(preview.get(), &width, &height, &depth, &channels, &stride));
        expect(width == 40 && height == 30 && depth == 8 && channels == 1, "Segmentation image metadata mismatch.");
        expect(detected.x == 19 && detected.y == 19 && detected.width == 6 && detected.height == 5,
            "Automatic ROI must enclose the qualifying candidate with one-pixel margin.");
        cv::Mat display(height, width, CV_8UC3);
        check(vp_preview(preview.get(), display.data, static_cast<int>(display.total() * display.elemSize()),
            static_cast<int>(display.step[0])));
        cv::Mat gray;
        cv::cvtColor(display, gray, cv::COLOR_BGR2GRAY);
        expect(cv::countNonZero(gray) == (stage == 0 ? 73 : stage == 1 ? 12 : 10), "Segmentation stage pixel count mismatch.");
        expect(gray.at<unsigned char>(20, 20) == 255 && gray.at<unsigned char>(0, 0) == 0,
            "Segmentation lost original-image coordinates.");
        expect(gray.at<unsigned char>(8, 6) == (stage == 0 ? 255 : 0), "Maximum-area candidate filtering mismatch.");
        expect(gray.at<unsigned char>(15, 10) == (stage == 0 ? 255 : 0), "Minimum-area candidate filtering mismatch.");
    }
    void* invalid = reinterpret_cast<void*>(1);
    expect(vp_segmentation_preview(image.get(), &search, 30000.5, 0, 2, 1, 0, nullptr, &invalid) != 0 && !invalid,
        "Invalid area range did not clear the output handle.");
    invalid = reinterpret_cast<void*>(1);
    expect(vp_segmentation_preview(image.get(), &search, 30000.5, 0, 2, 20, 3, nullptr, &invalid) != 0 && !invalid,
        "Invalid stage did not clear the output handle.");
    VpBlobAnalysis unchanged{};
    check(vp_analyze_blobs(image.get(), &search, 30000.5, 0, 2, &unchanged));
    expect(unchanged.count == 2 && unchanged.total_area_px == 72, "Preview mutated its source image.");
}
void shapes() {
    cv::Mat line(100,120,CV_16UC1,cv::Scalar(42000));
    line(cv::Rect(25,38,51,1)).setTo(42001);
    auto a=raw(line,1);
    const VpRect roi{10,10,100,80};
    VpShapeMeasurement fit{};
    check(vp_measure_shape(a.get(),&roi,42000.5,0,2,0,&fit));
    near(fit.center_x,50); near(fit.center_y,38);
    near(fit.major_px,50); near(fit.minor_px,0); near(fit.angle_degrees,0); near(fit.rms_error_px,0);
    expect(vp_measure_shape(a.get(),&roi,42000.5,0,2,1,&fit)!=0,"Degenerate circle accepted.");
    const VpRect clipped{25,10,80,80};
    expect(vp_measure_shape(a.get(),&clipped,42000.5,0,2,0,&fit)!=0,"Clipped shape accepted.");
    expect(vp_measure_shape(a.get(),&roi,42001,0,2,0,&fit)!=0,"Absent shape accepted.");
    line(cv::Rect(10,20,5,5)).setTo(42001);
    auto multiple=raw(line,1);
    expect(vp_measure_shape(multiple.get(),nullptr,42000.5,0,2,0,&fit)!=0,"Multiple shapes accepted.");
    cv::Mat circle(140,160,CV_8UC1,cv::Scalar(0));
    cv::circle(circle,{85,75},30,cv::Scalar(255),cv::FILLED);
    auto b=raw(circle,0);
    const VpRect zone{15,20,125,110};
    check(vp_measure_shape(b.get(),&zone,127,0,10,1,&fit));
    near(fit.center_x,85,.1); near(fit.center_y,75,.1);
    near(fit.major_px,60,1.5); near(fit.minor_px,fit.major_px); expect(fit.rms_error_px<.6,"Circle fit RMS.");
    cv::Mat ellipse(180,200,CV_8UC1,cv::Scalar(0));
    cv::ellipse(ellipse,{110,90},{42,20},30,0,360,cv::Scalar(255),cv::FILLED);
    auto e=raw(ellipse,0);
    check(vp_measure_shape(e.get(),nullptr,127,0,10,2,&fit));
    near(fit.center_x,110,.5); near(fit.center_y,90,.5);
    near(fit.major_px,84,2); near(fit.minor_px,40,2); near(fit.angle_degrees,30,2);
    expect(fit.rms_error_px<1,"Ellipse radial RMS.");
    expect(vp_measure_shape(e.get(),nullptr,127,0,10,3,&fit)!=0,"Invalid shape kind accepted.");
}
void color() {
    cv::Mat black(2,3,CV_8UC3,cv::Scalar(0,0,0));
    cv::Mat mixed=black.clone();
    mixed.at<cv::Vec3b>(0,1)={255,255,255};
    auto a=raw(black,2), b=raw(mixed,2);
    VpColorDifference result{};
    check(vp_color_difference(a.get(), b.get(),nullptr,&result));
    near(result.maximum_delta_e,100,.001); near(result.mean_delta_e,100.0/6,.001);
    const VpRect single{1,0,1,1};
    check(vp_color_difference(a.get(),b.get(),&single,&result));
    near(result.mean_delta_e,100,.001);
    cv::Mat red(1,1,CV_8UC3,cv::Scalar(0,0,255)), green(1,1,CV_8UC3,cv::Scalar(0,255,0));
    auto r=raw(red,2), g=raw(green,2);
    check(vp_color_difference(r.get(),g.get(),nullptr,&result));
    near(result.mean_delta_e,170.565,.01);
    cv::Mat color16(3,3,CV_16UC3,cv::Scalar(40000,40000,40000));
    cv::Mat delta=color16.clone();
    delta.at<cv::Vec<uint16_t,3>>(1,1)[2]=40001;
    auto high=png(color16), changed=png(delta);
    check(vp_color_difference(high.get(),changed.get(),nullptr,&result));
    expect(result.maximum_delta_e>0.0001 && result.maximum_delta_e<0.01,"16-bit adjacent DN lost.");
    near(result.mean_delta_e,result.maximum_delta_e/9,1e-10);
    check(vp_color_difference(high.get(),high.get(),nullptr,&result));
    near(result.mean_delta_e,0); near(result.maximum_delta_e,0);
    auto wrongDepth=raw(cv::Mat(3,3,CV_8UC3,cv::Scalar(0)),2);
    expect(vp_color_difference(high.get(),wrongDepth.get(),nullptr,&result)!=0,"Mixed depths accepted.");
    auto wrongChannels=raw(cv::Mat(2,3,CV_8UC1,cv::Scalar(0)),0);
    expect(vp_color_difference(a.get(),wrongChannels.get(),nullptr,&result)!=0,"Gray accepted as color.");
}
}
int main() {
    try {
        blobs(); segmentation_preview(); shapes(); color();
        std::cout << "Native advanced blob, geometry and CIE76 truth checks passed\n";
        return 0;
    } catch (const std::exception& e) {
        std::cerr << e.what() << '\n';
        return 1;
    }
}
