#include "feature_location.h"
#include <opencv2/core.hpp>
#include <opencv2/imgproc.hpp>
#include <opencv2/geometry.hpp>
#include <cmath>
#include <iostream>
#include <memory>
#include <stdexcept>
#include <vector>
namespace {
using Image=std::unique_ptr<void,decltype(&vp_image_release)>;
void expect(bool ok,const char* msg) {if(!ok) throw std::runtime_error(msg);}
void check(int code) {if(code) throw std::runtime_error(vp_error());}
Image mono(const cv::Mat& source) {
    cv::Mat pixels=source.clone();
    void* p=nullptr;
    check(vp_samples(pixels.data,static_cast<int>(pixels.total()*pixels.elemSize()),pixels.cols,pixels.rows,
        static_cast<int>(pixels.step),pixels.depth()==CV_16U?1:0,&p));
    return Image(p,vp_image_release);
}
cv::Mat texture(int seed) {
    cv::Mat m(240,300,CV_8U,cv::Scalar(100));
    cv::RNG rng(seed);
    for(int i=0;i<350;++i) {
        const cv::Point center(rng.uniform(10,m.cols-10),rng.uniform(10,m.rows-10));
        const int size=rng.uniform(3,12);
        const cv::Scalar color(rng.uniform(0,255));
        if(i%2) cv::circle(m,center,size,color,cv::FILLED,cv::LINE_AA);
        else cv::rectangle(m,cv::Rect(center.x-size/2,center.y-size/2,size,size),color,cv::FILLED);
    }
    cv::GaussianBlur(m,m,{3,3},.6);
    return m;
}
void paste(cv::Mat& dest,const cv::Mat& pattern,const cv::Mat& h) {
    cv::Mat warped,mask;
    cv::warpPerspective(pattern,warped,h,dest.size(),cv::INTER_LINEAR,cv::BORDER_CONSTANT);
    cv::warpPerspective(cv::Mat(pattern.size(),CV_8U,cv::Scalar(255)),mask,h,dest.size(),cv::INTER_NEAREST);
    warped.copyTo(dest,mask);
}
void near(double x,double y,double limit=3) {
    if(!std::isfinite(x)||std::abs(x-y)>limit) {
        std::cerr<<"expected "<<y<<" got "<<x<<'\n';
        throw std::runtime_error("Feature geometry truth failed.");
    }
}
void reject(const Image& candidate,const Image& reference,const VpRect& search,const VpRect& pattern,
    const VpFeatureOptions& o,const char* msg) {
    VpFeatureLocation result{}; result.center_x=123;
    expect(vp_feature_locate(candidate.get(),reference.get(),&search,&pattern,&o,&result)!=0,msg);
    expect(result.center_x==0 && result.inliers==0,"Failed call returned stale result.");
}
void test() {
    const auto pattern=texture(144);
    cv::Mat ref(280,340,CV_8U,cv::Scalar(100));
    const VpRect pr{17,19,300,240};
    pattern.copyTo(ref(cv::Rect(pr.x,pr.y,pr.width,pr.height)));
    auto golden=mono(ref);
    const VpRect sr{11,13,740,510};
    cv::Mat scene(550,780,CV_8U,cv::Scalar(100));
    const std::vector<cv::Point2f> from={{0,0},{299,0},{299,239},{0,239}};
    const std::vector<cv::Point2f> to={{139,86},{430,115},{397,349},{116,307}};
    const cv::Mat truth=cv::getPerspectiveTransform(from,to);
    paste(scene,pattern,truth);
    auto source=mono(scene);
    const VpFeatureOptions options[]={{0,0,2400,18,.8,.5,3},{1,0,2400,18,.8,.5,3},{1,1,2400,18,.8,.5,3}};
    for(auto o:options) {
        VpFeatureLocation r{};
        check(vp_feature_locate(source.get(),golden.get(),&sr,&pr,&o,&r));
        std::cout<<"detector "<<o.detector<<" matcher "<<o.matcher<<" inliers "<<r.inliers
            <<" ratio "<<r.inlier_ratio<<" rms "<<r.rms_error_px<<" coverage "<<r.reference_coverage<<'\n';
        expect(r.inliers>=18 && r.matches>=r.inliers && r.inlier_ratio>=.5 && r.rms_error_px<=3 &&
            r.reference_coverage>=.15 && r.candidate_coverage>=.15,"Invalid matching confidence.");
        std::vector<cv::Point2f> samples={{-.5f,-.5f},{299.5f,-.5f},{299.5f,239.5f},{-.5f,239.5f},{149.5f,119.5f}}, expected;
        cv::perspectiveTransform(samples,expected,truth);
        const double xs[]={r.x0,r.x1,r.x2,r.x3,r.center_x},ys[]={r.y0,r.y1,r.y2,r.y3,r.center_y};
        for(size_t i=0;i<samples.size();++i) {
            near(xs[i],expected[i].x); near(ys[i],expected[i].y);
            double x=samples[i].x+pr.x,y=samples[i].y+pr.y,d=r.h20*x+r.h21*y+r.h22;
            near((r.h00*x+r.h01*y+r.h02)/d,expected[i].x);
            near((r.h10*x+r.h11*y+r.h12)/d,expected[i].y);
        }
        auto blank=mono(cv::Mat(scene.size(),CV_8U,cv::Scalar(100)));
        reject(blank,golden,sr,pr,o,"Flat image accepted");
        cv::Mat unrelated(scene.size(),CV_8U,cv::Scalar(100));
        texture(824).copyTo(unrelated(cv::Rect(139,86,300,240)));
        reject(mono(unrelated),golden,sr,pr,o,"Unrelated object accepted");
        cv::Mat duplicate(scene.size(),CV_8U,cv::Scalar(100));
        pattern.copyTo(duplicate(cv::Rect(35,60,300,240)));
        pattern.copyTo(duplicate(cv::Rect(410,130,300,240)));
        reject(mono(duplicate),golden,sr,pr,o,"Duplicate objects accepted");
        // One exact match and one transformed copy. The primary match can be
        // unique by descriptor distance even though the second object exists.
        if(o.detector==1 && o.matcher==0) {
            cv::Mat ambiguous(scene.size(),CV_8U,cv::Scalar(100));
            pattern.copyTo(ambiguous(cv::Rect(35,60,300,240)));
            const std::vector<cv::Point2f> alternate={{417,115},{715,136},{682,378},{395,354}};
            paste(ambiguous,pattern,cv::getPerspectiveTransform(from,alternate));
            auto twin=mono(ambiguous);
            VpFeatureLocation rejected{};
            expect(vp_feature_locate(twin.get(),golden.get(),&sr,&pr,&o,&rejected)!=0,
                "Distinct second homography accepted");
            const std::string reason=vp_error();
            std::cout<<"Competing pose rejection: "<<reason<<'\n';
            expect(reason.find("competing homography")!=std::string::npos,
                "Second-homography rejection gate was not reached");
        }
        cv::Mat clipped(scene.size(),CV_8U,cv::Scalar(100));
        const cv::Matx33d shift(1,0,-30,0,1,110,0,0,1);
        paste(clipped,pattern,cv::Mat(shift));
        reject(mono(clipped),golden,sr,pr,o,"Clipped geometry accepted");
        cv::Mat mirror(scene.size(),CV_8U,cv::Scalar(100)), reflected;
        cv::flip(pattern,reflected,1);
        reflected.copyTo(mirror(cv::Rect(139,86,300,240)));
        reject(mono(mirror),golden,sr,pr,o,"Reflected geometry accepted");
    }
    auto o=options[0]; o.matcher=1;
    reject(source,golden,sr,pr,o,"ORB FLANN accepted");
    o=options[0]; o.maximum_reprojection_error=NAN;
    reject(source,golden,sr,pr,o,"Nonfinite option accepted");
    o=options[0]; VpRect tiny{0,0,32,32};
    reject(source,golden,sr,tiny,o,"Tiny template accepted");
    auto sixteen=mono(cv::Mat(scene.size(),CV_16U,cv::Scalar(100)));
    reject(sixteen,golden,sr,pr,o,"16-bit input accepted");
}
}
int main() {
    try {test();std::cout<<"Feature matching truth checks passed\n";return 0;}
    catch(const std::exception& e){std::cerr<<e.what()<<'\n';return 1;}
}
