#include "measurement_tools.h"
#include <algorithm>
#include <cmath>
#include <iostream>
#include <memory>
#include <random>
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
template<typename T>
Image mono(const std::vector<T>& data, int width, int height) {
    void* handle = nullptr;
    check(vp_samples(reinterpret_cast<const unsigned char*>(data.data()),
        static_cast<int>(data.size()*sizeof(T)), width, height, width*static_cast<int>(sizeof(T)),
        sizeof(T) == 2 ? 1 : 0, &handle));
    return Image(handle, vp_image_release);
}

void template_matching() {
    constexpr int w=64,h=48, rw=15,rh=14, tw=9,th=8, tx=28,ty=19;
    std::mt19937 random(17);
    std::vector<uint16_t> reference(rw*rh, 50000), candidate(w*h, 50000);
    for (int y=0;y<th;++y) for (int x=0;x<tw;++x)
        reference[(y+3)*rw+x+2] = static_cast<uint16_t>(50000 + random()%101);
    auto paste = [&](int px,int py) {
        for (int y=0;y<th;++y) for (int x=0;x<tw;++x)
            candidate[(py+y)*w+px+x] = reference[(y+3)*rw+x+2];
    };
    paste(tx,ty);
    auto a=mono(candidate,w,h), b=mono(reference,rw,rh);
    VpRect search{11,7,46,35}, pattern{2,3,tw,th};
    VpTemplateLocation found{};
    check(vp_template_locate(a.get(),b.get(),&search,&pattern,.9,.05,&found));
    expect(found.x==tx && found.y==ty && found.width==tw && found.height==th, "Template coordinates incorrect.");
    near(found.score,1,1e-4);
    expect(found.has_runner_up && found.runner_up_score < .9, "Incorrect competitor score.");
    VpRect exact{tx,ty,tw,th};
    check(vp_template_locate(a.get(),b.get(),&exact,&pattern,.9,.05,&found));
    expect(!found.has_runner_up, "Exact ROI must have no competitor.");
    paste(13,9);
    auto duplicate=mono(candidate,w,h);
    expect(vp_template_locate(duplicate.get(),b.get(),&search,&pattern,.9,.05,&found)!=0, "Duplicate template accepted.");
    auto blank=mono(std::vector<uint16_t>(w*h,50000),w,h);
    expect(vp_template_locate(blank.get(),b.get(),&search,&pattern,.9,.05,&found)!=0, "Flat search accepted.");
    VpRect flat{0,0,3,3};
    expect(vp_template_locate(a.get(),b.get(),&search,&flat,.9,.05,&found)!=0, "Flat template accepted.");
    VpRect outside{0,0,w+1,h};
    expect(vp_template_locate(a.get(),b.get(),&outside,&pattern,.9,.05,&found)!=0, "Invalid ROI accepted.");
    VpRect small{0,0,5,5};
    expect(vp_template_locate(a.get(),b.get(),&small,&pattern,.9,.05,&found)!=0, "Oversized pattern accepted.");
    auto wrong=mono(std::vector<unsigned char>(w*h,0),w,h);
    expect(vp_template_locate(wrong.get(),b.get(),nullptr,&pattern,.9,.05,&found)!=0, "Mixed depths accepted.");
}

void caliper() {
    constexpr int width=20,height=6;
    // A three-sample asymmetric derivative peak [20,80,40] yields +0.1 px.
    const std::vector<uint16_t> profile{10000,10000,10000,10020,10100,10140,10140,10140,
        10140,10140,10100,10020,10000,10000,10000,10000,10000,10000,10000,10000};
    std::vector<uint16_t> image;
    for (int y=0;y<height;++y) image.insert(image.end(),profile.begin(),profile.end());
    auto a=mono(image,width,height);
    VpRect zone{1,1,15,4};
    VpCaliper m{};
    check(vp_caliper_measure(a.get(),&zone,0,0,50,1,&m));
    expect(m.has_second, "Missing paired edge.");
    near(m.first_position,3.6);
    near(m.second_position,10.4);
    near(m.distance,6.8);
    near(m.first_gradient,80.5);
    near(m.second_gradient,-80.5);
    check(vp_caliper_measure(a.get(),&zone,0,0,50,0,&m));
    expect(!m.has_second, "Single-edge request produced pair.");
    near(m.first_position,3.6);
    expect(vp_caliper_measure(a.get(),&zone,0,1,50,1,&m)!=0, "Reversed pair accepted.");
    expect(vp_caliper_measure(a.get(),&zone,0,0,100,0,&m)!=0, "Weak edge accepted.");
    VpRect boundary{3,0,10,6};
    expect(vp_caliper_measure(a.get(),&boundary,0,0,50,0,&m)!=0, "Boundary peak accepted.");

    // Vertical 8-bit sharp step with ROI offsets.
    std::vector<unsigned char> vertical(8*12,10);
    for (int y=5;y<12;++y) for(int x=0;x<8;++x) vertical[y*8+x]=210;
    auto b=mono(vertical,8,12);
    VpRect vertical_roi{2,2,4,8};
    check(vp_caliper_measure(b.get(),&vertical_roi,1,0,100,0,&m));
    near(m.first_position,4.5); near(m.first_gradient,200);
    std::vector<unsigned char> repeated{0,0,200,200,0,0,200,200,0,0};
    auto c=mono(repeated,10,1);
    expect(vp_caliper_measure(c.get(),nullptr,0,0,100,0,&m)!=0, "Multiple edges accepted.");
    std::vector<unsigned char> plateau{0,0,30,60,90,120,120,120};
    auto d=mono(plateau,8,1);
    expect(vp_caliper_measure(d.get(),nullptr,0,0,20,0,&m)!=0, "Broad ramp accepted.");
}

void fitting() {
    VpLineFit line{};
    const VpPoint points[]={{1,3},{2,5},{3,7},{4,9},{5,11}};
    check(vp_fit_line(points,5,&line));
    near(line.x,3); near(line.y,7); near(line.dx,1/std::sqrt(5.0)); near(line.dy,2/std::sqrt(5.0));
    near(line.rms,0);
    check(vp_fit_line(points,2,&line));
    near(line.rms,0);
    const VpPoint coincident[]={{3,4},{3,4}};
    expect(vp_fit_line(coincident,2,&line)!=0, "Coincident line accepted.");
    const VpPoint square[]={{-1,-1},{-1,1},{1,-1},{1,1}};
    expect(vp_fit_line(square,4,&line)!=0, "Isotropic line accepted.");
    VpCircleFit circle{};
    const VpPoint ring[]={{105,200},{100,205},{95,200},{100,195}};
    check(vp_fit_circle(ring,4,&circle));
    near(circle.x,100); near(circle.y,200); near(circle.radius,5); near(circle.rms,0);
    check(vp_fit_circle(ring,3,&circle));
    near(circle.x,100); near(circle.y,200); near(circle.radius,5);
    expect(vp_fit_circle(points,5,&circle)!=0, "Collinear circle accepted.");
    expect(vp_fit_circle(ring,2,&circle)!=0, "Insufficient circle points accepted.");
    const VpPoint invalid[]={{0,0},{1,1},{NAN,2}};
    expect(vp_fit_circle(invalid,3,&circle)!=0, "Nonfinite points accepted.");
}
}
int main() {
    try {
        template_matching(); caliper(); fitting();
        std::cout << "Native measurement truth checks passed\n";
        return 0;
    } catch(const std::exception& error) {
        std::cerr << error.what() << '\n';
        return 1;
    }
}
