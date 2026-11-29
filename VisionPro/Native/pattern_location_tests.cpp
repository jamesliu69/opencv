#include "pattern_location.h"
#include <opencv2/core.hpp>
#include <opencv2/imgproc.hpp>
#include <cmath>
#include <iostream>
#include <memory>
#include <stdexcept>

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
        throw std::runtime_error("Pattern truth mismatch.");
    }
}
Image mono(const cv::Mat& source) {
    cv::Mat contiguous = source.clone();
    void* handle = nullptr;
    check(vp_samples(contiguous.data, static_cast<int>(contiguous.total()*contiguous.elemSize()),
        contiguous.cols, contiguous.rows, static_cast<int>(contiguous.step),
        source.depth()==CV_16U ? 1 : 0,&handle));
    return Image(handle,vp_image_release);
}
cv::Matx23d paste(cv::Mat& destination, const cv::Mat& pattern, cv::Point2d center, double angle, double scale) {
    const cv::Point2d original((pattern.cols-1)*.5,(pattern.rows-1)*.5);
    const double radians = angle * CV_PI / 180;
    const double c = scale*std::cos(radians), s = scale*std::sin(radians);
    const cv::Matx23d a(c,s,center.x-c*original.x-s*original.y,
        -s,c,center.y+s*original.x-c*original.y);
    cv::Mat transformed, mask;
    cv::warpAffine(pattern,transformed,a,destination.size(),cv::INTER_LINEAR,cv::BORDER_CONSTANT,cv::Scalar(50000));
    cv::warpAffine(cv::Mat(pattern.size(),CV_8U,cv::Scalar(255)),mask,a,destination.size(),cv::INTER_NEAREST);
    transformed.copyTo(destination,mask);
    return a;
}
void pattern_truth() {
    const cv::Rect p(5,4,15,13);
    cv::Mat reference(25,29,CV_16U,cv::Scalar(50000));
    cv::RNG rng(173);
    rng.fill(reference(p),cv::RNG::UNIFORM,50000,50101);
    const auto b = mono(reference);
    VpRect pattern{p.x,p.y,p.width,p.height};
    VpRect search{7,6,85,62};
    VpPatternOptions options{-30,30,30,1,1.5,.5,.9,.04};
    cv::Mat candidate(75,100,CV_16U,cv::Scalar(50000));
    const cv::Point2d center(42,31);
    const auto truth = paste(candidate,reference(p),center,30,1.5);
    const auto a = mono(candidate);
    VpPatternLocation result{};
    check(vp_pattern_locate(a.get(),b.get(),&search,&pattern,&options,&result));
    near(result.center_x,center.x); near(result.center_y,center.y);
    near(result.angle_degrees,30); near(result.scale,1.5);
    expect(result.score>.999 && result.has_runner_up && result.score-result.runner_up_score>=.04,
        "Incorrect masked score or competitor.");
    near(result.m00,truth(0,0)); near(result.m01,truth(0,1));
    near(result.m10,truth(1,0)); near(result.m11,truth(1,1));
    near(result.m02,truth(0,2)-truth(0,0)*p.x-truth(0,1)*p.y);
    near(result.m12,truth(1,2)-truth(1,0)*p.x-truth(1,1)*p.y);
    const cv::Point2d corners[]={{-.5,-.5},{p.width-.5,-.5},{p.width-.5,p.height-.5},{-.5,p.height-.5}};
    const double xs[]={result.x0,result.x1,result.x2,result.x3};
    const double ys[]={result.y0,result.y1,result.y2,result.y3};
    for (int i=0;i<4;++i) {
        near(xs[i],truth(0,0)*corners[i].x+truth(0,1)*corners[i].y+truth(0,2));
        near(ys[i],truth(1,0)*corners[i].x+truth(1,1)*corners[i].y+truth(1,2));
        expect(xs[i]>search.x-.5 && xs[i]<search.x+search.width-.5 &&
            ys[i]>search.y-.5 && ys[i]<search.y+search.height-.5, "Corner outside search ROI.");
    }

    paste(candidate,reference(p),{75,47},30,1.5);
    auto duplicate = mono(candidate);
    expect(vp_pattern_locate(duplicate.get(),b.get(),&search,&pattern,&options,&result)!=0,
        "Duplicate rotated pattern accepted.");
    expect(result.score==0 && result.scale==0, "Failure left stale geometry.");

    VpPatternOptions single{0,0,1,1,1,1,.99,.05};
    cv::Mat edge(75,100,CV_16U,cv::Scalar(50000));
    reference(p).copyTo(edge(cv::Rect(search.x,search.y,p.width,p.height)));
    auto at_boundary=mono(edge);
    expect(vp_pattern_locate(at_boundary.get(),b.get(),&search,&pattern,&single,&result)!=0,
        "Search boundary accepted.");
    auto blank=mono(cv::Mat(75,100,CV_16U,cv::Scalar(50000)));
    expect(vp_pattern_locate(blank.get(),b.get(),&search,&pattern,&single,&result)!=0,
        "Flat image accepted.");
    auto invalid = options; invalid.angle_step=17;
    expect(vp_pattern_locate(a.get(),b.get(),&search,&pattern,&invalid,&result)!=0,
        "Nondivisible grid accepted.");
    invalid=options; invalid.minimum_angle=-180; invalid.maximum_angle=180; invalid.angle_step=30;
    expect(vp_pattern_locate(a.get(),b.get(),&search,&pattern,&invalid,&result)!=0,
        "Duplicate angle endpoints accepted.");
    invalid=options; invalid.minimum_scale=.5; invalid.maximum_scale=4; invalid.scale_step=.1;
    expect(vp_pattern_locate(a.get(),b.get(),&search,&pattern,&invalid,&result)!=0,
        "Excessive pose count accepted.");
    invalid=options; invalid.minimum_score=NAN;
    expect(vp_pattern_locate(a.get(),b.get(),&search,&pattern,&invalid,&result)!=0,
        "Nonfinite option accepted.");
    VpRect small{0,0,10,10};
    expect(vp_pattern_locate(a.get(),b.get(),&small,&pattern,&options,&result)!=0,
        "Unfittable pattern accepted.");
    VpRect outside{0,0,101,75};
    expect(vp_pattern_locate(a.get(),b.get(),&outside,&pattern,&options,&result)!=0,
        "Out-of-image ROI accepted.");
}
}
int main() {
    try { pattern_truth(); std::cout << "Native pattern location truth checks passed\n"; return 0; }
    catch(const std::exception& error) { std::cerr << error.what() << '\n'; return 1; }
}
