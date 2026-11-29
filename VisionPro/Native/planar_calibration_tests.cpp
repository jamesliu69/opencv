#include "planar_calibration.h"
#include <cmath>
#include <iostream>
#include <stdexcept>
#include <vector>

namespace {
void expect(bool condition,const char* message) {
    if(!condition) throw std::runtime_error(message);
}
void check(int status) {
    if(status!=0) throw std::runtime_error(vp_error());
}
void near(double actual,double truth,double tolerance=1e-8) {
    if(!std::isfinite(actual)||std::abs(actual-truth)>tolerance) {
        std::cerr<<"Expected "<<truth<<", got "<<actual<<'\n';
        throw std::runtime_error("Planar numerical truth mismatch.");
    }
}
struct P { double x,y; };
P truth(P p) {
    const double d=1+.001*p.x+.0005*p.y;
    return {(2+.12*p.x+.03*p.y)/d,(-3-.02*p.x+.2*p.y)/d};
}
P project(const VpPlanarFit& fit,P p) {
    const auto* h=fit.matrix;
    const double d=h[6]*p.x+h[7]*p.y+h[8];
    return {(h[0]*p.x+h[1]*p.y+h[2])/d,(h[3]*p.x+h[4]*p.y+h[5])/d};
}
std::vector<VpPlanarPair> make(const std::vector<P>& pixels) {
    std::vector<VpPlanarPair> result;
    for(auto p:pixels) {
        auto w=truth(p);
        result.push_back({p.x,p.y,w.x,w.y});
    }
    return result;
}
void fit_and_reject() {
    auto pairs=make({{10,10},{100,10},{100,80},{10,80}});
    VpPlanarFit fit{};
    check(vp_planar_solve(120,100,pairs.data(),static_cast<int>(pairs.size()),&fit));
    near(fit.rms_mm,0);
    near(fit.maximum_error_mm,0);
    for(P p:std::vector<P>{{15,20},{70.123,65.789},{99,79}}) {
        auto measured=project(fit,p), expected=truth(p);
        near(measured.x,expected.x); near(measured.y,expected.y);
    }
    auto extended=make({{10,10},{100,10},{100,80},{10,80},{40,30},{65,55},{75,40}});
    check(vp_planar_solve(120,100,extended.data(),static_cast<int>(extended.size()),&fit));
    near(fit.rms_mm,0); near(fit.maximum_error_mm,0);
    extended.back().world_x+=.05;
    check(vp_planar_solve(120,100,extended.data(),static_cast<int>(extended.size()),&fit));
    expect(fit.rms_mm>0 && fit.maximum_error_mm>=fit.rms_mm,"Noisy residuals not reported.");
    double sum=0,max=0;
    for(auto p:extended) {
        const auto q=project(fit,{p.pixel_x,p.pixel_y});
        const double e=std::hypot(q.x-p.world_x,q.y-p.world_y);
        sum+=e*e; if(e>max) max=e;
    }
    near(fit.rms_mm,std::sqrt(sum/extended.size()));
    near(fit.maximum_error_mm,max);
    auto collinear=make({{10,10},{20,20},{30,30},{40,40}});
    expect(vp_planar_solve(120,100,collinear.data(),4,&fit)!=0,"Collinear points accepted.");
    auto nearline=make({{10,10},{20,20.000001},{30,30},{40,40.000001}});
    expect(vp_planar_solve(120,100,nearline.data(),4,&fit)!=0,"Nearly collinear points accepted.");
    auto duplicate=pairs; duplicate[3]=duplicate[2];
    expect(vp_planar_solve(120,100,duplicate.data(),4,&fit)!=0,"Duplicate points accepted.");
    auto badWorld=pairs; badWorld[3].world_x=badWorld[2].world_x; badWorld[3].world_y=badWorld[2].world_y;
    expect(vp_planar_solve(120,100,badWorld.data(),4,&fit)!=0,"Duplicate world points accepted.");
    auto crossed=pairs; std::swap(crossed[2].world_x,crossed[3].world_x); std::swap(crossed[2].world_y,crossed[3].world_y);
    expect(vp_planar_solve(120,100,crossed.data(),4,&fit)!=0,"Crossed perspective horizon accepted.");
    auto outside=pairs; outside[0].pixel_x=120;
    expect(vp_planar_solve(120,100,outside.data(),4,&fit)!=0,"Outside image point accepted.");
    outside[0].pixel_x=NAN;
    expect(vp_planar_solve(120,100,outside.data(),4,&fit)!=0,"Nonfinite point accepted.");
    expect(vp_planar_solve(120,100,pairs.data(),3,&fit)!=0,"Insufficient points accepted.");
    expect(vp_planar_solve(120,100,pairs.data(),4,nullptr)!=0,"Null output accepted.");
}
}
int main() {
    try {
        fit_and_reject();
        std::cout<<"Planar homography truth checks passed\n";
        return 0;
    } catch(const std::exception& e) {
        std::cerr<<e.what()<<'\n';
        return 1;
    }
}
