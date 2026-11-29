#include "composite_measurements.h"
#include "bridge_support.h"
#include <opencv2/geometry.hpp>
#include <algorithm>
#include <cmath>
#include <memory>
#include <vector>

namespace {
void require(bool condition, const char* message) {
    if (!condition) throw std::invalid_argument(message);
}

using Contour = std::vector<cv::Point>;
using Contours = std::vector<Contour>;

Contours segment_contours(const void* handle, const VpRect* roi, double threshold, int dark,
    int minimum_area, int approximation) {
    const auto& source = vw::matrix(handle);
    require((source.depth() == CV_8U || source.depth() == CV_16U) &&
        (source.channels() == 1 || source.channels() == 3) &&
        source.cols <= 16384 && source.rows <= 16384 && source.total() <= 40000000,
        "Unsupported composite measurement image.");
    require(std::isfinite(threshold) && threshold >= 0 &&
        threshold <= (source.depth() == CV_16U ? 65535 : 255) &&
        (dark == 0 || dark == 1) && minimum_area > 0,
        "Invalid composite threshold, polarity or minimum area.");
    const VpRect r = roi ? *roi : VpRect{0,0,source.cols,source.rows};
    require(r.x >= 0 && r.y >= 0 && r.width > 0 && r.height > 0 &&
        static_cast<int64_t>(r.x) + r.width <= source.cols &&
        static_cast<int64_t>(r.y) + r.height <= source.rows,
        "ROI must be completely inside the image.");
    const cv::Rect zone(r.x,r.y,r.width,r.height);
    cv::Mat gray, mask, labels, stats, centroids;
    vw::gray(source(zone)).convertTo(gray,CV_32F);
    cv::compare(gray,threshold,mask,dark ? cv::CMP_LE : cv::CMP_GT);
    const int label_count = cv::connectedComponentsWithStats(mask,labels,stats,centroids,8,CV_32S);
    int selected=0;
    for(int i=1;i<label_count;++i) {
        if(stats.at<int>(i,cv::CC_STAT_AREA)<minimum_area) continue;
        require(selected==0,"Composite measurement requires exactly one qualifying component.");
        selected=i;
    }
    require(selected!=0,"No qualifying component.");
    const cv::Rect box(stats.at<int>(selected,cv::CC_STAT_LEFT),
        stats.at<int>(selected,cv::CC_STAT_TOP),stats.at<int>(selected,cv::CC_STAT_WIDTH),
        stats.at<int>(selected,cv::CC_STAT_HEIGHT));
    require(box.x>0 && box.y>0 && box.br().x<zone.width && box.br().y<zone.height,
        "Composite measurement component touches ROI boundary.");
    cv::compare(labels(box),selected,mask,cv::CMP_EQ);
    Contours found;
    std::vector<cv::Vec4i> hierarchy;
    cv::findContours(mask,found,hierarchy,cv::RETR_CCOMP,approximation,zone.tl()+box.tl());
    int outer=-1;
    for(size_t i=0;i<found.size();++i) if(hierarchy[i][3]==-1) {
        require(outer==-1,"Ambiguous exterior contour.");
        outer=static_cast<int>(i);
    }
    require(outer>=0,"Missing exterior contour.");
    Contours result;
    result.push_back(std::move(found[outer]));
    for(int child=hierarchy[outer][2];child!=-1;child=hierarchy[child][0]) {
        require(hierarchy[child][3]==outer && hierarchy[child][2]==-1,
            "Ambiguous hole hierarchy.");
        result.push_back(std::move(found[child]));
    }
    require(result.size()==found.size(),"Unaccounted contour.");
    for(const auto& contour:result)
        require(contour.size()>=3 && cv::contourArea(contour)>0,"Degenerate measurement contour.");
    return result;
}

VpCircleFit fit_circle(const Contour& contour,double maximum_rms) {
    require(contour.size()>=5 && contour.size()<=1000000,"Unsupported circle contour point count.");
    std::vector<VpPoint> points;
    points.reserve(contour.size());
    for(auto p:contour) points.push_back({static_cast<float>(p.x),static_cast<float>(p.y)});
    VpCircleFit fit{};
    if(vp_fit_circle(points.data(),static_cast<int>(points.size()),&fit)!=0)
        throw std::invalid_argument(vp_error());
    require(std::isfinite(fit.x) && std::isfinite(fit.y) && std::isfinite(fit.radius) &&
        std::isfinite(fit.rms) && fit.radius>0 && fit.rms>=0 && fit.rms<=maximum_rms,
        "Circle fit exceeds maximum radial RMS.");
    // Closed contours must enclose their fitted center; otherwise an arc or
    // crescent is not a ring boundary even if an algebraic fit exists.
    require(cv::pointPolygonTest(contour,cv::Point2f(static_cast<float>(fit.x),static_cast<float>(fit.y)),false)>0,
        "Fitted circle center is not enclosed by its contour.");
    return fit;
}

const Contour& contour_at(const void* handle,int index) {
    require(handle!=nullptr,"Missing contour handle.");
    const auto& contours=*static_cast<const Contours*>(handle);
    require(index>=0 && static_cast<size_t>(index)<contours.size(),"Invalid contour index.");
    return contours[static_cast<size_t>(index)];
}
}

int vp_measure_ring(const void* image,const VpRect* roi,double threshold,int dark,
    int minimum_area,double maximum_rms_px,VpRingMeasurement* output) {
    return vw::guard([&] {
        require(output!=nullptr,"Missing ring output.");
        *output={};
        require(std::isfinite(maximum_rms_px) && maximum_rms_px>0 && maximum_rms_px<=16384,
            "Invalid ring maximum RMS.");
        const auto contours=segment_contours(image,roi,threshold,dark,minimum_area,cv::CHAIN_APPROX_NONE);
        require(contours.size()==2,"Ring measurement requires exactly one enclosed hole.");
        const auto outer=fit_circle(contours[0],maximum_rms_px);
        const auto inner=fit_circle(contours[1],maximum_rms_px);
        const double distance=std::hypot(outer.x-inner.x,outer.y-inner.y);
        const double minimum=outer.radius-inner.radius-distance;
        const double maximum=outer.radius-inner.radius+distance;
        require(std::isfinite(distance) && std::isfinite(minimum) && std::isfinite(maximum) && minimum>0,
            "Fitted inner circle is not strictly contained by the outer circle.");
        *output={outer,inner,distance,minimum,maximum};
    });
}

int vp_composite_contours(const void* image,const VpRect* roi,double threshold,int dark,
    int minimum_area,void** output,int* contour_count) {
    return vw::guard([&] {
        require(output && contour_count,"Missing contour output.");
        *output=nullptr;
        *contour_count=0;
        auto contours=segment_contours(image,roi,threshold,dark,minimum_area,cv::CHAIN_APPROX_SIMPLE);
        require(contours.size()<=65,"Too many contour holes (maximum 64).");
        size_t total=0;
        double net=cv::contourArea(contours[0]);
        for(size_t i=0;i<contours.size();++i) {
            require(contours[i].size()<=2048,"Contour exceeds 2048 vertices.");
            total+=contours[i].size();
            if(i>0) net-=cv::contourArea(contours[i]);
        }
        require(total<=8192 && std::isfinite(net) && net>0,"Contour size or net polygon area invalid.");
        auto owned=std::make_unique<Contours>(std::move(contours));
        *contour_count=static_cast<int>(owned->size());
        *output=owned.release();
    });
}

int vp_composite_contour_info(const void* handle,int index,int* point_count,double* area_px2) {
    return vw::guard([&] {
        require(point_count && area_px2,"Missing contour info.");
        *point_count=0;
        *area_px2=0;
        const auto& contour=contour_at(handle,index);
        *point_count=static_cast<int>(contour.size());
        *area_px2=cv::contourArea(contour);
    });
}

int vp_composite_contour_copy(const void* handle,int index,VpPoint* points,int capacity) {
    return vw::guard([&] {
        const auto& contour=contour_at(handle,index);
        require(points && capacity>=0 && static_cast<size_t>(capacity)==contour.size(),"Contour capacity mismatch.");
        for(int i=0;i<capacity;++i) points[i]={static_cast<float>(contour[i].x),static_cast<float>(contour[i].y)};
    });
}

void vp_composite_contours_release(void* handle) { delete static_cast<Contours*>(handle); }
