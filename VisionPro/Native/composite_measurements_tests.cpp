#include "composite_measurements.h"
#include <cmath>
#include <iostream>
#include <memory>
#include <stdexcept>
#include <vector>

namespace {
using Image=std::unique_ptr<void,decltype(&vp_image_release)>;
using Contours=std::unique_ptr<void,decltype(&vp_composite_contours_release)>;
void require(bool pass,const char* message) {
    if(!pass) throw std::runtime_error(message);
}
void check(int status) {
    if(status!=0) throw std::runtime_error(vp_error());
}
void near(double value,double expected,double tolerance,const char* message) {
    if(!std::isfinite(value)||std::abs(value-expected)>tolerance) {
        std::cerr<<message<<": expected "<<expected<<", actual "<<value<<"\n";
        throw std::runtime_error(message);
    }
}
template<class T> Image image(const std::vector<T>& samples,int width,int height,int stride,int format) {
    void* raw=nullptr;
    check(vp_samples(reinterpret_cast<const unsigned char*>(samples.data()),
        static_cast<int>(samples.size()*sizeof(T)),width,height,stride,format,&raw));
    return Image(raw,vp_image_release);
}
void ring_truth() {
    constexpr int w=80,h=70,stride=84;
    std::vector<uint16_t> values(stride*h,30000);
    for(int y=0;y<h;++y) for(int x=0;x<w;++x) {
        const int ox=x-38,oy=y-35,ix=x-41,iy=y-31;
        if(ox*ox+oy*oy<=25*25 && ix*ix+iy*iy>10*10) values[y*stride+x]=30001;
    }
    auto source=image(values,w,h,stride*2,1);
    VpRect roi{8,5,64,60};
    VpRingMeasurement result{};
    check(vp_measure_ring(source.get(),&roi,30000.5,0,100,1,&result));
    near(result.outer.x,38,.15,"Outer center x");
    near(result.outer.y,35,.15,"Outer center y");
    near(result.inner.x,41,.15,"Inner center x");
    near(result.inner.y,31,.15,"Inner center y");
    // Discrete foreground contour pixel centers are not ideal continuous edges.
    near(2*result.outer.radius,50,1.5,"Outer diameter");
    near(2*result.inner.radius,20,1.5,"Inner diameter");
    near(result.concentricity_px,5,.2,"Concentricity");
    near(result.minimum_wall_px,result.outer.radius-result.inner.radius-5,.2,"Fitted minimum wall");
    near(result.maximum_wall_px,result.outer.radius-result.inner.radius+5,.2,"Fitted maximum wall");
    require(result.outer.rms<=1 && result.inner.rms<=1,"RMS gate");
    require(vp_measure_ring(source.get(),&roi,30000.5,0,100,.001,&result)!=0,"Excessive RMS accepted");
    VpRect clipped{20,5,50,60};
    require(vp_measure_ring(source.get(),&clipped,30000.5,0,100,1,&result)!=0,"Clipped ring accepted");
    require(vp_measure_ring(source.get(),&roi,65536,0,100,1,&result)!=0,"Invalid threshold accepted");
    require(vp_measure_ring(source.get(),&roi,30000.5,2,100,1,&result)!=0,"Invalid polarity accepted");
    require(vp_measure_ring(source.get(),&roi,30000.5,0,0,1,&result)!=0,"Invalid minimum area accepted");
    // Inverse polarity and original 16-bit threshold preserve one-DN contrast.
    for(auto& v:values) v=static_cast<uint16_t>(60001-v);
    auto dark=image(values,w,h,stride*2,1);
    check(vp_measure_ring(dark.get(),&roi,30000.5,1,100,1,&result));
    near(result.concentricity_px,5,.2,"Dark ring center distance");
    // Solid disk has no inner hole, and multiple components must be rejected.
    std::fill(values.begin(),values.end(),30000);
    for(int y=0;y<h;++y) for(int x=0;x<w;++x)
        if((x-38)*(x-38)+(y-35)*(y-35)<=25*25) values[y*stride+x]=30001;
    auto solid=image(values,w,h,stride*2,1);
    require(vp_measure_ring(solid.get(),&roi,30000.5,0,100,1,&result)!=0,"Solid disk accepted as ring");
    for(int y=7;y<10;++y) for(int x=10;x<13;++x) values[y*stride+x]=30001;
    auto multiple=image(values,w,h,stride*2,1);
    require(vp_measure_ring(multiple.get(),&roi,30000.5,0,1,1,&result)!=0,"Multiple components accepted");
}
void contour_truth() {
    constexpr int w=40,h=35,stride=44;
    std::vector<unsigned char> pixels(stride*h,0);
    for(int y=10;y<=24;++y) for(int x=10;x<=29;++x) pixels[y*stride+x]=255;
    for(int y=15;y<=19;++y) for(int x=16;x<=20;++x) pixels[y*stride+x]=0;
    auto source=image(pixels,w,h,stride,0);
    VpRect roi{5,5,30,25};
    void* raw=nullptr;int count=0;
    check(vp_composite_contours(source.get(),&roi,128,0,10,&raw,&count));
    Contours contours(raw,vp_composite_contours_release);
    require(count==2,"Outer and hole count");
    int points=0;double area=0;
    check(vp_composite_contour_info(contours.get(),0,&points,&area));
    require(points==4,"Simplified rectangle vertices");
    near(area,266,1e-8,"Outer polygon area");
    std::vector<VpPoint> outer(points);
    check(vp_composite_contour_copy(contours.get(),0,outer.data(),points));
    require(outer[0].x==10 && outer[0].y==10,"ROI contour offset");
    require(vp_composite_contour_copy(contours.get(),0,outer.data(),points-1)!=0,"Short buffer accepted");
    check(vp_composite_contour_info(contours.get(),1,&points,&area));
    require(points==8,"Hole polygon vertices");
    near(area,34,1e-8,"Hole polygon area");
    require(vp_composite_contour_info(contours.get(),2,&points,&area)!=0,"Invalid index accepted");
    VpRect clipped{10,5,25,25};
    raw=reinterpret_cast<void*>(1);count=-1;
    require(vp_composite_contours(source.get(),&clipped,128,0,10,&raw,&count)!=0 &&
        raw==nullptr && count==0,"Clipped contour accepted");
}
}
int main() {
    try {
        ring_truth();contour_truth();
        std::cout<<"PASS native composite ring and contour truth (16-bit DN, ROI, hole, RMS, failure cases)\n";
        return 0;
    } catch(const std::exception& e) {
        std::cerr<<e.what()<<'\n';return 1;
    }
}
