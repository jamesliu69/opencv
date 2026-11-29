#include "image_geometry.h"
#include "pixel_access.h"
#include <opencv2/core.hpp>
#include <opencv2/imgcodecs.hpp>
#include <cmath>
#include <iostream>
#include <memory>
#include <stdexcept>
#include <vector>

namespace {
using Image=std::unique_ptr<void,decltype(&vp_image_release)>;
using Png=std::unique_ptr<void,decltype(&vp_geometry_png_release)>;
void expect(bool condition,const char* message) {
    if(!condition) throw std::runtime_error(message);
}
void check(int status) {
    if(status!=0) throw std::runtime_error(vp_error());
}
Image mono16() {
    const uint16_t pixels[]={10001,10002,10003,55555,20001,20002,20003,55555,30001,30002,65535,55555};
    void* output=nullptr;
    check(vp_samples(reinterpret_cast<const unsigned char*>(pixels),sizeof(pixels),3,3,8,1,&output));
    return Image(output,vp_image_release);
}
Image bgr16() {
    cv::Mat matrix(2,2,CV_16UC3);
    matrix.at<cv::Vec<uint16_t,3>>(0,0)={10000,10001,10002};
    matrix.at<cv::Vec<uint16_t,3>>(0,1)={30000,30001,30002};
    matrix.at<cv::Vec<uint16_t,3>>(1,0)={50000,50001,50002};
    matrix.at<cv::Vec<uint16_t,3>>(1,1)={65535,0,1};
    std::vector<unsigned char> bytes;
    expect(cv::imencode(".png",matrix,bytes),"Fixture encode");
    void* output=nullptr;
    check(vp_open(bytes.data(),static_cast<int>(bytes.size()),&output));
    return Image(output,vp_image_release);
}
Image run(const Image& source,VpGeometryOptions options,int width,int height,
    const std::vector<double>& matrix={}) {
    void* output=nullptr;
    check(vp_geometry_transform(source.get(),&options,matrix.data(),static_cast<int>(matrix.size()),&output));
    expect(output && output!=source.get(),"Geometry ownership");
    Image image(output,vp_image_release);
    int sw,sh,sd,sc,ss,w,h,d,c,s;
    check(vp_image_info(source.get(),&sw,&sh,&sd,&sc,&ss));
    check(vp_image_info(image.get(),&w,&h,&d,&c,&s));
    expect(w==width && h==height && d==sd && c==sc,"Geometry metadata");
    return image;
}
uint16_t pixel(const Image& image,int x,int y,int channel=0) {
    uint16_t b,g,r;int depth,channels;
    check(vp_read_pixel(image.get(),x,y,&depth,&channels,&b,&g,&r));
    return channel==0?b:channel==1?g:r;
}
void reject(const Image& image,VpGeometryOptions options,const std::vector<double>& matrix={}) {
    void* output=reinterpret_cast<void*>(1);
    expect(vp_geometry_transform(image.get(),&options,matrix.data(),static_cast<int>(matrix.size()),&output)!=0 &&
        output==nullptr && vp_error()[0]!=0,"Invalid transform accepted");
}
Image png_roundtrip(const Image& image) {
    void* raw=nullptr;int length=0;
    check(vp_geometry_png(image.get(),&raw,&length));
    Png png(raw,vp_geometry_png_release);
    expect(raw && length>8,"PNG ownership/size");
    std::vector<unsigned char> bytes(length);
    expect(vp_geometry_png_copy(png.get(),bytes.data(),length-1)!=0,"PNG capacity accepted");
    check(vp_geometry_png_copy(png.get(),bytes.data(),length));
    expect(bytes[0]==137 && bytes[1]==80 && bytes[2]==78 && bytes[3]==71,"PNG signature");
    void* output=nullptr;
    check(vp_open(bytes.data(),length,&output));
    return Image(output,vp_image_release);
}
void truth() {
    auto source=mono16();
    auto resize=run(source,{0,6,6,0,0,0,0,0},6,6);
    expect(pixel(resize,1,1)==10001 && pixel(resize,2,2)==20002 && pixel(resize,5,5)==65535,"Resize nearest truth");
    // Linear interpolation averages four original samples at a half-pixel location.
    auto linear=run(source,{0,6,6,0,0,1,0,0},6,6);
    expect(pixel(linear,0,0)==10001 && pixel(linear,1,1)==12501,"Resize linear truth");
    auto rotate=run(source,{1,0,0,0,0,0,0,90},3,3);
    expect(pixel(rotate,0,0)==10003 && pixel(rotate,2,0)==65535 &&
        pixel(rotate,0,2)==10001,"Rotate CCW truth");
    auto horizontal=run(source,{2,0,0,0,0,0,0,0},3,3);
    auto vertical=run(source,{2,0,0,0,0,0,1,0},3,3);
    auto both=run(source,{2,0,0,0,0,0,2,0},3,3);
    expect(pixel(horizontal,0,0)==10003 && pixel(vertical,0,0)==30001 && pixel(both,0,0)==65535,"Flip truth");
    auto crop=run(source,{3,2,2,1,1,0,0,0},2,2);
    expect(pixel(crop,0,0)==20002 && pixel(crop,1,1)==65535,"Crop truth");
    auto affine=run(source,{4,4,3,0,0,0,0,0},4,3,{1,0,1,0,1,0});
    expect(pixel(affine,0,0)==0 && pixel(affine,1,0)==10001 && pixel(affine,3,2)==65535,"Affine translation/border truth");
    auto perspective=run(source,{5,2,3,0,0,0,0,0},2,3,{1,0,0,0,1,0,.5,0,1});
    expect(pixel(perspective,0,1)==20001 && pixel(perspective,1,1)==65535 && pixel(perspective,1,2)==0,
        "Perspective projection/border truth");
    auto scaled=run(source,{5,2,3,0,0,0,0,0},2,3,{2,0,0,0,2,0,1,0,2});
    expect(pixel(scaled,1,1)==65535,"Homogeneous scale invariance");
    reject(source,{0,16384,16384,0,0,0,0,0});
    reject(source,{0,0,1,0,0,0,0,0});
    reject(source,{1,0,0,0,0,0,0,NAN});
    reject(source,{1,0,0,0,0,0,0,361});
    reject(source,{2,0,0,0,0,0,3,0});
    reject(source,{3,2,2,2,1,0,0,0});
    reject(source,{4,3,3,0,0,0,0,0},{1,0,0,0,0,0});
    reject(source,{4,3,3,0,0,0,0,0},{1,0,0,0,1});
    reject(source,{5,3,3,0,0,0,0,0},{1,0,0,0,1,0,-1,0,1});
    reject(source,{5,3,3,0,0,0,0,0},{1,0,0,0,1,0,.5,0,1}); // inverse horizon at x=2
    reject(source,{5,3,3,0,0,0,0,0},{1,0,0,0,1,0,0,0,NAN});
    reject(source,{0,1,1,0,0,7,0,0});
    expect(pixel(source,0,0)==10001 && pixel(source,2,2)==65535,"Source mutated");
    source.reset();
    expect(pixel(crop,0,0)==20002,"Crop dependent on disposed source");
    auto recovered=png_roundtrip(crop);
    expect(pixel(recovered,0,0)==20002 && pixel(recovered,1,1)==65535,"Mono16 PNG truth");
    auto color=bgr16();
    auto colorFlip=run(color,{2,0,0,0,0,0,2,0},2,2);
    auto colorPng=png_roundtrip(colorFlip);
    int w,h,d,c,s;
    check(vp_image_info(colorPng.get(),&w,&h,&d,&c,&s));
    expect(w==2 && h==2 && d==16 && c==3 && pixel(colorPng,1,1,0)==10000 &&
        pixel(colorPng,1,1,1)==10001 && pixel(colorPng,1,1,2)==10002 &&
        pixel(colorPng,0,0,0)==65535 && pixel(colorPng,0,0,1)==0 && pixel(colorPng,0,0,2)==1,
        "BGR16 PNG truth");
    const unsigned char samples[]={0,0,255, 255,0,0};
    void* raw=nullptr;
    check(vp_samples(samples,sizeof(samples),2,1,6,2,&raw));
    Image color8(raw,vp_image_release);
    auto output8=run(color8,{0,4,2,0,0,0,0,0},4,2);
    auto restored8=png_roundtrip(output8);
    expect(pixel(restored8,0,0,2)==255 && pixel(restored8,3,1,0)==255,"BGR8 PNG truth");
}
}
int main() {
    try { truth(); std::cout<<"PASS native image geometry six operations, lossless PNG, metadata/rejection\n";return 0; }
    catch(const std::exception& error){std::cerr<<error.what()<<'\n';return 1;}
}
