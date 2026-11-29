#include "roi_mask.h"
#include <algorithm>
#include <cmath>
#include <iostream>
#include <memory>
#include <stdexcept>
#include <vector>

namespace {
using Image=std::unique_ptr<void,decltype(&vp_image_release)>;
using Result=std::unique_ptr<void,decltype(&vp_result_release)>;
void expect(bool condition,const char* message) { if (!condition) throw std::runtime_error(message); }
void check(int status) { if(status) throw std::runtime_error(vp_error()); }
VpRoiShape shape(int kind,double x,double y,double width=0,double height=0,double angle=0,bool exclude=false) {
    return {kind,exclude?1:0,0,0,x,y,width,height,angle};
}
Image raster(int w,int h,const std::vector<VpRoiShape>& shapes,const std::vector<VpRoiVertex>& points={}) {
    void* ptr=nullptr;
    check(vp_roi_validate(shapes.data(),static_cast<int>(shapes.size()),points.data(),static_cast<int>(points.size())));
    check(vp_roi_rasterize(w,h,shapes.data(),static_cast<int>(shapes.size()),points.data(),static_cast<int>(points.size()),&ptr));
    return Image(ptr,vp_image_release);
}
std::vector<unsigned char> preview(const Image& image,int w,int h) {
    std::vector<unsigned char> out(static_cast<size_t>(w)*h*3);
    check(vp_preview(image.get(),out.data(),static_cast<int>(out.size()),w*3));
    return out;
}
int area(const std::vector<unsigned char>& pixels) {
    return static_cast<int>(std::count(pixels.begin(),pixels.end(),255))/3;
}
bool inside(const std::vector<unsigned char>& pixels,int w,int x,int y) { return pixels[(y*w+x)*3]==255; }
void reject(int w,int h,const std::vector<VpRoiShape>& shapes,const std::vector<VpRoiVertex>& points={}) {
    void* ptr=reinterpret_cast<void*>(1);
    const int status=vp_roi_rasterize(w,h,shapes.data(),static_cast<int>(shapes.size()),points.data(),static_cast<int>(points.size()),&ptr);
    expect(status!=0 && ptr==nullptr,"Invalid ROI accepted or stale handle returned.");
}
void geometry() {
    constexpr int w=12,h=12;
    auto rect=shape(0,3.5,3.5,4,4);
    auto m=preview(raster(w,h,{rect}),w,h);
    expect(area(m)==16 && inside(m,w,2,2) && inside(m,w,5,5) && !inside(m,w,6,5),"Rectangle truth");
    auto rotated=shape(1,6,6,4,2,45);
    m=preview(raster(w,h,{rotated}),w,h);
    expect(area(m)==7 && inside(m,w,7,5) && !inside(m,w,7,7) && !inside(m,w,8,4),"Rotated rectangle truth");
    auto circle=shape(2,6,6,4);
    m=preview(raster(w,h,{circle}),w,h);
    expect(area(m)==13 && inside(m,w,6,4) && !inside(m,w,4,4),"Circle truth");
    auto ellipse=shape(3,6,6,6,4);
    m=preview(raster(w,h,{ellipse}),w,h);
    expect(area(m)==19 && inside(m,w,9,6) && !inside(m,w,9,7),"Ellipse truth");
    ellipse.angle_degrees=90;
    m=preview(raster(w,h,{ellipse}),w,h);
    expect(area(m)==19 && inside(m,w,6,9) && !inside(m,w,9,6),"Rotated ellipse truth");
    auto polygon=shape(4,0,0); polygon.point_count=6;
    m=preview(raster(w,h,{polygon},{{2,2},{6,2},{6,3},{3,3},{3,6},{2,6}}),w,h);
    expect(area(m)==16 && inside(m,w,2,6) && !inside(m,w,5,5),"Concave polygon truth");
    auto line=shape(5,0,0,2); line.point_count=2;
    m=preview(raster(w,h,{line},{{2,4},{6,4}}),w,h);
    expect(area(m)==17 && inside(m,w,1,4) && !inside(m,w,1,3),"Line capsule truth");
    auto point=shape(6,6,6);
    m=preview(raster(w,h,{point}),w,h);
    expect(area(m)==1 && inside(m,w,6,6),"Point truth");
    auto annulus=shape(7,6,6,4,2);
    m=preview(raster(w,h,{annulus}),w,h);
    expect(area(m)==12 && !inside(m,w,6,6) && inside(m,w,7,6),"Annulus truth");
    auto cut=shape(6,3,3,0,0,0,true);
    m=preview(raster(w,h,{cut,rect,rect,point}),w,h);
    expect(area(m)==16 && !inside(m,w,3,3) && inside(m,w,6,6),"Order independent union minus exclusion");

    reject(0,h,{rect}); reject(w,h,{});
    reject(w,h,{cut});
    reject(w,h,{rect,shape(0,3.5,3.5,4,4,0,true)});
    reject(w,h,{shape(2,0,0,4)});
    reject(w,h,{shape(1,1,1,4,4,45)});
    reject(w,h,{shape(3,1,1,6,4,45)});
    reject(w,h,{shape(6,6.5,6)});
    reject(w,h,{shape(2,6.5,6.5,.1)});
    reject(w,h,{shape(7,6,6,4,4)});
    reject(w,h,{shape(0,NAN,3,3,3)});
    reject(w,h,{shape(0,3,3,0,3)});
    reject(w,h,{shape(0,3,3,3,3,1)});
    polygon.point_count=4;
    reject(w,h,{polygon},{{2,2},{6,6},{6,2},{2,6}});
    expect(vp_roi_validate(&polygon,1,std::vector<VpRoiVertex>{{2,2},{6,6},{6,2},{2,6}}.data(),4)!=0,"Structural self-intersection accepted");
    reject(w,h,{polygon},{{2,2},{6,2},{6,2},{2,6}});
    reject(w,h,{line},{{2,4},{2,4}});
    reject(w,h,{line},{{0,4},{6,4}});
    reject(w,h,{point},{{2,2}});
    reject(w,h,std::vector<VpRoiShape>(65,point));
}
Image mono(const std::vector<unsigned char>& pixels,int w,int h) {
    void* ptr=nullptr;
    check(vp_samples(pixels.data(),static_cast<int>(pixels.size()),w,h,w,0,&ptr));
    return Image(ptr,vp_image_release);
}
std::vector<VpFinding> inspect(const Image& candidate,const Image& mask,const VpOptions& options,
    const void* reference=nullptr,bool render=false) {
    void* ptr=nullptr;
    check(vp_inspect_masked(candidate.get(),reference,&options,mask.get(),render?1:0,&ptr));
    Result result(ptr,vp_result_release);
    int passed,count;
    check(vp_result_info(result.get(),&passed,&count));
    expect(passed==1,"Unexpected masked inspection NG");
    std::vector<VpFinding> findings(count);
    check(vp_result_findings(result.get(),findings.data(),count));
    if (render) {
        void* overlay=nullptr;
        check(vp_result_overlay(result.get(),&overlay));
        Image image(overlay,vp_image_release);
        int w,h,depth,channels,stride;
        check(vp_image_info(image.get(),&w,&h,&depth,&channels,&stride));
        expect(depth==8 && channels==3,"Overlay format");
    }
    return findings;
}
void inspection() {
    constexpr int w=12,h=12;
    auto mask=raster(w,h,{shape(2,6,6,4),shape(6,6,6,0,0,0,true)});
    std::vector<unsigned char> all(w*h,255),zero(w*h,0);
    auto white=mono(all,w,h), black=mono(zero,w,h);
    VpOptions p{0,127,1,1,1,12,0,0,3};
    auto found=inspect(white,mask,p,nullptr,true);
    expect(found.size()==1 && found[0].x==4 && found[0].y==4 &&
        found[0].width==5 && found[0].height==5 && found[0].area==12,"Bright uses exact circle minus point");
    p.kind=1; found=inspect(black,mask,p);
    expect(found.size()==1 && found[0].area==12,"Dark uses exact mask");
    p.kind=2; found=inspect(white,mask,p,black.get());
    expect(found.size()==1 && found[0].area==12,"Golden difference uses exact mask");
    expect(preview(white,w,h)==std::vector<unsigned char>(w*h*3,255) &&
        preview(black,w,h)==std::vector<unsigned char>(w*h*3,0),"Source images changed");
    auto outside=preview(mask,w,h);
    for (int i=0;i<w*h;++i) all[i]=outside[i*3]?0:255;
    auto excluded_only=mono(all,w,h);
    p.min_count=0;p.max_count=0;
    expect(inspect(excluded_only,mask,p,black.get()).empty(),"Excluded differences counted");
    void* ptr=reinterpret_cast<void*>(1);
    p.alignment=1;
    expect(vp_inspect_masked(white.get(),black.get(),&p,mask.get(),0,&ptr)!=0 && ptr==nullptr,"Masked translation accepted");
    p.alignment=0;
    auto bad=mono(std::vector<unsigned char>(w*h,127),w,h);
    expect(vp_inspect_masked(white.get(),black.get(),&p,bad.get(),0,&ptr)!=0 && ptr==nullptr,"Nonbinary mask accepted");
    expect(vp_inspect_masked(white.get(),black.get(),&p,black.get(),0,&ptr)!=0,"Empty mask accepted");
    expect(vp_inspect_masked(white.get(),black.get(),&p,nullptr,0,&ptr)!=0,"Null mask accepted");
}
void morphology() {
    constexpr int w=8,h=7;
    auto mask=raster(w,h,{shape(0,3.5,3,8,7),shape(0,5,3,1,7,0,true)});
    std::vector<unsigned char> data(w*h,0);
    for(int y=0;y<h;++y) {
        data[y*w+4]=255;
        data[y*w+5]=255; // Excluded strip must not seed foreground.
    }
    auto source=mono(data,w,h);
    VpOptions p{0,127,1,1,1,7,0,2,7};
    auto found=inspect(source,mask,p,nullptr,true);
    expect(found.size()==1 && found[0].x==4 && found[0].width==1 && found[0].area==7,"Closing leaked across exclusion");
    p.morphology=1; p.min_count=0; p.max_count=0;
    expect(inspect(source,mask,p).empty(),"Opening failed to remove narrow valid stripe");
    std::fill(data.begin(),data.end(),255);
    auto full=mono(data,w,h);
    p.min_count=2;p.max_count=2;p.max_item_area=35;
    found=inspect(full,mask,p);
    expect(found.size()==2 && found[0].area==35 && found[1].area==14,"Opening bridged domain gap");
    p.morphology=2;
    found=inspect(full,mask,p);
    expect(found.size()==2 && found[0].area==35 && found[1].area==14,"Closing bridged domain gap");
}
}
int main() {
    try { geometry(); inspection(); morphology(); std::cout<<"Native ROI mask truth checks passed\n"; return 0; }
    catch(const std::exception& error) { std::cerr<<error.what()<<'\n'; return 1; }
}
