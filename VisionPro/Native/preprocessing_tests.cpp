#include "preprocessing.h"
#include "quality_codes.h"
#include <opencv2/core.hpp>
#include <opencv2/imgcodecs.hpp>
#include <cmath>
#include <iostream>
#include <memory>
#include <stdexcept>
#include <vector>

namespace {
using Kind = VpPreprocessingKind;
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
        throw std::runtime_error("Preprocessing numerical truth mismatch.");
    }
}
template<typename T>
Image mono(const std::vector<T>& pixels, int width, int height, int stride = 0) {
    void* handle = nullptr;
    check(vp_samples(reinterpret_cast<const unsigned char*>(pixels.data()),
        static_cast<int>(pixels.size()*sizeof(T)), width, height,
        stride ? stride : width*static_cast<int>(sizeof(T)), sizeof(T)==2 ? 1 : 0, &handle));
    return Image(handle, vp_image_release);
}
Image bgr16() {
    cv::Mat image(1,2,CV_16UC3);
    image.at<cv::Vec<uint16_t,3>>(0,0) = {30000,30001,30002};
    image.at<cv::Vec<uint16_t,3>>(0,1) = {40000,40000,40000};
    std::vector<unsigned char> encoded;
    expect(cv::imencode(".png",image,encoded),"BGR16 fixture encoding failed.");
    void* handle=nullptr;
    check(vp_open(encoded.data(),static_cast<int>(encoded.size()),&handle));
    return Image(handle,vp_image_release);
}
Image run(const Image& input, Kind kind, double p1 = 0, double p2 = 0, int k = 0, const VpRect* roi = nullptr) {
    void* handle = nullptr;
    check(vp_preprocess(input.get(),roi,static_cast<int>(kind),p1,p2,k,&handle));
    expect(handle != nullptr && handle != input.get(), "Preprocessing did not create an independently owned handle.");
    int w,h,d,c,s,ow,oh,od,oc,os;
    check(vp_image_info(input.get(),&w,&h,&d,&c,&s));
    check(vp_image_info(handle,&ow,&oh,&od,&oc,&os));
    expect(ow==w && oh==h && od==d && oc==((static_cast<int>(kind)<=3 || kind>=Kind::HsvHue) ? 1 : c),
        "Preprocessing changed dimensions/depth/channels unexpectedly.");
    return Image(handle,vp_image_release);
}
double at(const Image& image, int x, int y) {
    VpRect roi{x,y,1,1}; VpQuality q{};
    check(vp_quality_measure(image.get(),&roi,&q));
    return q.mean;
}
VpQuality stats(const Image& image) {
    VpQuality q{};
    check(vp_quality_measure(image.get(),nullptr,&q));
    return q;
}
void reject(const Image& image, Kind kind, double p1=0, double p2=0, int k=0, const VpRect* roi=nullptr) {
    void* output = reinterpret_cast<void*>(1);
    expect(vp_preprocess(image.get(),roi,static_cast<int>(kind),p1,p2,k,&output)!=0 &&
        output==nullptr && vp_error()[0] != '\0', "Invalid preprocessing request accepted or unsafe output.");
}

void pointwise() {
    auto color=bgr16();
    auto blue=run(color,Kind::Blue), green=run(color,Kind::Green), red=run(color,Kind::Red);
    near(at(blue,0,0),30000); near(at(green,0,0),30001); near(at(red,0,0),30002);
    auto gray=run(color,Kind::Gray);
    near(at(gray,0,0),30001); near(at(gray,1,0),40000);
    const VpRect partial{0,0,1,1};
    reject(color,Kind::Gray,0,0,0,&partial);
    reject(color,Kind::Blue,0,0,0,&partial);
    reject(color,Kind::FixedThreshold,30000);
    reject(gray,Kind::Red);

    auto rgb=run(color,Kind::BrightnessContrast,1,1);
    auto boostedRed=run(rgb,Kind::Red);
    near(at(boostedRed,0,0),30003);
    auto normalizedColor=run(color,Kind::Normalize,0,10000);
    auto normalizedBlue=run(normalizedColor,Kind::Blue), normalizedRed=run(normalizedColor,Kind::Red);
    near(at(normalizedBlue,0,0),0); near(at(normalizedRed,0,0),2); near(at(normalizedBlue,1,0),10000);

    // Two 16-bit rows including a padding sample.
    auto input=mono<uint16_t>({10000,30000,30001,55555,32768,65000,65535,55555},3,2,8);
    const VpRect roi{1,0,1,1};
    auto added=run(input,Kind::BrightnessContrast,1,1,0,&roi);
    near(at(added,1,0),30001); near(at(added,2,0),30001);
    near(at(added,1,1),65000); near(at(input,1,0),30000);
    auto saturated=run(input,Kind::BrightnessContrast,2,10);
    near(at(saturated,0,0),20010); near(at(saturated,2,1),65535);
    auto gamma2=run(input,Kind::Gamma,2);
    near(at(gamma2,0,1),16384); near(at(gamma2,2,1),65535);
    auto identity=run(input,Kind::Gamma,1);
    near(at(identity,1,0),30000); near(at(identity,2,0),30001);
    auto normalize=run(input,Kind::Normalize,10,60000);
    near(at(normalize,0,0),10); near(at(normalize,2,1),60000);
    auto constant=mono<uint16_t>({30001,30001,30001,30001},2,2);
    near(at(run(constant,Kind::Normalize,17,120),0,0),17);
    auto grayCopy=run(input,Kind::Gray);
    input.reset();
    near(at(grayCopy,1,0),30000); near(at(identity,2,0),30001);
    auto bytes=mono<unsigned char>({0,64,128,255},4,1);
    auto g=run(bytes,Kind::Gamma,2);
    near(at(g,2,0),64);
    reject(bytes,Kind::Gamma,0);
    reject(bytes,Kind::Gamma,NAN);
    reject(bytes,Kind::Gamma,1,1);
    reject(bytes,Kind::BrightnessContrast,1,256);
    reject(bytes,Kind::Normalize,10,9);
    reject(bytes,static_cast<Kind>(37));
    const VpRect outside{3,0,2,1};
    reject(bytes,Kind::Gamma,1,0,0,&outside);
}

void filters() {
    std::vector<uint16_t> values(49,30000);
    values[24]=30100;
    auto impulse=mono(values,7,7);
    auto gaussian=run(impulse,Kind::GaussianBlur,0,0,3);
    near(at(gaussian,3,3),30025); near(at(gaussian,2,3),30012,1);
    auto median=run(impulse,Kind::MedianBlur,0,0,3);
    near(at(median,3,3),30000);
    auto bilateral=run(impulse,Kind::BilateralFilter,1,1,3);
    near(at(bilateral,3,3),30100); near(at(bilateral,2,3),30000);
    auto sharp=run(impulse,Kind::Sharpen,1,0,3);
    near(at(sharp,3,3),30175);
    const VpRect local{3,3,1,1};
    auto isolated=run(impulse,Kind::GaussianBlur,0,0,3,&local);
    near(at(isolated,3,3),30100); near(at(isolated,2,3),30000);
    auto bgr=bgr16();
    auto flat=run(bgr,Kind::BilateralFilter,1,1,3);
    auto red=run(flat,Kind::Red);
    near(at(red,0,0),30002); near(at(red,1,0),40000);
    reject(impulse,Kind::MedianBlur,0,0,7);
    reject(impulse,Kind::GaussianBlur,0,0,4);
    reject(impulse,Kind::BilateralFilter,1,1,33);
    reject(impulse,Kind::Sharpen,-1,0,3);
}

void thresholds_and_morphology() {
    auto small=mono<uint16_t>({30000,30001,30000,30001},4,1);
    auto fixed=run(small,Kind::FixedThreshold,30000.5);
    near(at(fixed,0,0),0); near(at(fixed,1,0),65535);
    auto inverse=run(small,Kind::FixedThreshold,30000.5,1);
    near(at(inverse,0,0),65535); near(at(inverse,1,0),0);
    auto otsu=run(small,Kind::Otsu);
    near(at(otsu,0,0),0); near(at(otsu,1,0),65535);
    std::vector<uint16_t> values(49,30000);
    values[24]=30001;
    auto impulse=mono(values,7,7);
    auto adaptive=run(impulse,Kind::AdaptiveMean,0,0,3);
    near(at(adaptive,3,3),65535); near(at(adaptive,2,3),0);
    auto adaptiveGaussian=run(impulse,Kind::AdaptiveGaussian,0,0,3);
    near(at(adaptiveGaussian,3,3),65535); near(at(adaptiveGaussian,2,3),0);
    auto erode=run(impulse,Kind::Erode,0,0,3);
    near(at(erode,3,3),30000);
    auto dilate=run(impulse,Kind::Dilate,0,0,3);
    near(at(dilate,2,2),30001); near(at(dilate,1,1),30000);
    auto opened=run(impulse,Kind::Open,0,0,3);
    near(at(opened,3,3),30000);
    auto top=run(impulse,Kind::TopHat,0,0,3);
    near(at(top,3,3),1); near(at(top,2,3),0);
    values[24]=29999;
    auto hole=mono(values,7,7);
    auto closed=run(hole,Kind::Close,0,0,3);
    near(at(closed,3,3),30000);
    auto black=run(hole,Kind::BlackHat,0,0,3);
    near(at(black,3,3),1); near(at(black,2,3),0);
    reject(small,Kind::FixedThreshold,65536);
    reject(small,Kind::FixedThreshold,30000,2);
    reject(small,Kind::Otsu,1);
    reject(small,Kind::AdaptiveMean,0,0,2);
    reject(small,Kind::Open,0,1,3);
}

void edges_and_chain() {
    std::vector<uint16_t> pixels(16*12,30000);
    for (int y=0;y<12;++y) for(int x=8;x<16;++x) pixels[y*16+x]=30100;
    auto input=mono(pixels,16,12);
    auto sobel=run(input,Kind::Sobel,0,0,3);
    near(at(sobel,7,5),400); near(at(sobel,6,5),0);
    auto scharr=run(input,Kind::Scharr);
    near(at(scharr,7,5),1600); near(at(scharr,6,5),0);
    auto laplacian=run(input,Kind::Laplacian,0,0,1);
    near(at(laplacian,7,5),100); near(at(laplacian,8,5),100);
    auto canny=run(input,Kind::Canny,100,200,3);
    VpQuality q=stats(canny);
    near(q.maximum,65535); near(q.minimum,0);
    near(q.mean,65535.0/16); // one-pixel wide, full-height vertical edge
    auto rejectedEdge=run(input,Kind::Canny,500,600,3);
    near(stats(rejectedEdge).maximum,0);
    auto threshold=run(sobel,Kind::FixedThreshold,200);
    sobel.reset(); input.reset();
    near(at(threshold,7,5),65535); near(at(threshold,6,5),0);
    auto bytes=mono<unsigned char>(std::vector<unsigned char>(64,10),8,8);
    auto noEdge=run(bytes,Kind::Canny,20,50,3);
    near(stats(noEdge).maximum,0);
    reject(bytes,Kind::Canny,50,20,3);
    reject(bytes,Kind::Canny,0,1021,3);
    reject(bytes,Kind::Canny,0,100,5);
    reject(bytes,Kind::Sobel,0,0,2);
    reject(bytes,Kind::Scharr,0,0,3);
}

std::vector<int64_t> histogram(const Image& image, int channel, int bins, const VpRect* roi=nullptr) {
    std::vector<int64_t> counts(bins,-1);
    check(vp_image_histogram(image.get(),roi,channel,bins,counts.data(),bins));
    return counts;
}

void color_and_histogram() {
    // Red, green, blue, white, black, mid-gray. Include row padding.
    const std::vector<unsigned char> bgr{
        0,0,255, 0,255,0, 255,0,0, 77,77,
        255,255,255, 0,0,0, 128,128,128, 77,77};
    void* raw=nullptr;
    check(vp_samples(bgr.data(),static_cast<int>(bgr.size()),3,2,11,2,&raw));
    Image color(raw,vp_image_release);
    auto h=run(color,Kind::HsvHue), s=run(color,Kind::HsvSaturation), v=run(color,Kind::HsvValue);
    near(at(h,0,0),0); near(at(h,1,0),60); near(at(h,2,0),120);
    near(at(s,0,0),255); near(at(s,2,1),0);
    near(at(v,0,1),255); near(at(v,1,1),0); near(at(v,2,1),128);
    auto hh=run(color,Kind::HlsHue), hl=run(color,Kind::HlsLightness), hs=run(color,Kind::HlsSaturation);
    near(at(hh,0,0),0); near(at(hh,1,0),60); near(at(hh,2,0),120);
    near(at(hl,0,0),128,1); near(at(hl,2,1),128); near(at(hs,0,0),255); near(at(hs,0,1),0);
    // Independent sRGB D65 primary values, quantized to OpenCV's 8-bit encoding.
    auto l=run(color,Kind::LabLightness), a=run(color,Kind::LabA), b=run(color,Kind::LabB);
    near(at(l,0,0),136,2); near(at(a,0,0),208,2); near(at(b,0,0),195,2);
    near(at(l,1,0),224,2); near(at(a,1,0),42,2); near(at(b,1,0),211,2);
    near(at(l,2,0),82,2); near(at(a,2,0),207,2); near(at(b,2,0),20,2);
    near(at(l,0,1),255,1); near(at(l,1,1),0,1); near(at(a,2,1),128,1); near(at(b,2,1),128,1);
    auto ll=run(color,Kind::LuvLightness), u=run(color,Kind::LuvU), lv=run(color,Kind::LuvV);
    near(at(ll,0,0),136,2); near(at(u,0,0),223,2); near(at(lv,0,0),173,2);
    near(at(ll,1,0),224,2); near(at(u,1,0),36,2); near(at(lv,1,0),241,2);
    near(at(ll,0,1),255,1); near(at(u,0,1),97,2); near(at(lv,0,1),136,2);
    const VpRect partial{0,0,2,1};
    auto highColor=bgr16();
    for(int k=25;k<=36;++k) {
        auto kind=static_cast<Kind>(k);
        reject(color,kind,0,0,0,&partial);
        reject(color,kind,1);
        reject(highColor,kind);
        reject(h,kind);
    }
    auto threshold=run(h,Kind::FixedThreshold,90);
    near(at(threshold,2,0),255); near(at(threshold,1,0),0);
    auto hueHist=histogram(h,0,256);
    expect(hueHist[0]==4 && hueHist[60]==1 && hueHist[120]==1,"Hue histogram truth.");
    auto redHist=histogram(color,3,256);
    expect(redHist[0]==3 && redHist[128]==1 && redHist[255]==2,"Red histogram truth.");
    auto grayHist=histogram(color,0,256);
    for(int bin:{0,29,76,128,150,255}) expect(grayHist[bin]==1,"BT.601 gray histogram truth.");
    auto roiHist=histogram(color,2,4,&partial);
    expect(roiHist==std::vector<int64_t>{1,0,0,1},"ROI green histogram truth.");
    // BGR16 interleaved samples: channel histograms must preserve single-DN differences.
    auto b16=histogram(highColor,1,65536), g16=histogram(highColor,2,65536), r16=histogram(highColor,3,65536);
    expect(b16[30000]==1 && g16[30001]==1 && r16[30002]==1 &&
        b16[40000]==1 && g16[40000]==1 && r16[40000]==1,"BGR16 channel histogram truth.");
    auto gray16=histogram(highColor,0,65536);
    expect(gray16[30001]==1 && gray16[40000]==1,"BGR16 gray histogram truth.");
    auto hi=mono<uint16_t>({0,30000,30001,65535,12345,65535,30001,0},4,2);
    auto exact=histogram(hi,0,65536);
    expect(exact[0]==2 && exact[30000]==1 && exact[30001]==2 && exact[65535]==2 && exact[12345]==1,
        "16-bit histogram adjacent DN truth.");
    auto grouped=histogram(hi,0,4);
    expect(grouped==std::vector<int64_t>{3,3,0,2},"16-bit grouped bin truth.");
    int64_t bad[4]{};
    expect(vp_image_histogram(hi.get(),nullptr,1,4,bad,4)!=0,"Mono color histogram accepted.");
    expect(vp_image_histogram(hi.get(),nullptr,0,3,bad,3)!=0,"Non-power-of-two bins accepted.");
    expect(vp_image_histogram(hi.get(),nullptr,0,4,bad,3)!=0,"Wrong output capacity accepted.");
    expect(vp_image_histogram(hi.get(),nullptr,0,4,nullptr,4)!=0,"Null output accepted.");
    VpRect outside{3,0,2,1};
    expect(vp_image_histogram(hi.get(),&outside,0,4,bad,4)!=0,"Outside histogram ROI accepted.");
    // One bin count > float32's exact integer limit; verify tiled integer accumulation.
    std::vector<unsigned char> large(4096*4097,255);
    large[0]=0;
    auto largeImage=mono(large,4096,4097);
    auto largeHist=histogram(largeImage,0,2);
    expect(largeHist[0]==1 && largeHist[1]==static_cast<int64_t>(large.size())-1,
        "Histogram count lost integer precision.");
}
}
int main() {
    try {
        pointwise(); filters(); thresholds_and_morphology(); edges_and_chain(); color_and_histogram();
        std::cout << "Native preprocessing truth checks passed (37 kinds, histogram, ROI, 8/16-bit, ownership)\n";
        return 0;
    } catch(const std::exception& e) {
        std::cerr << e.what() << '\n';
        return 1;
    }
}
