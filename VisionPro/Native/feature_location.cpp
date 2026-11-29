#include "feature_location.h"
#include "bridge_support.h"
#include <opencv2/features.hpp>
#include <opencv2/geometry.hpp>
#include <algorithm>
#include <array>
#include <cmath>
#include <numeric>
#include <vector>

namespace {
void require(bool ok,const char* text) { if(!ok) throw std::invalid_argument(text); }
cv::Rect region(const VpRect* r,cv::Size size) {
    cv::Rect result(0,0,size.width,size.height);
    if(r) {
        require(r->x>=0 && r->y>=0 && r->width>0 && r->height>0 &&
            int64_t(r->x)+r->width<=size.width && int64_t(r->y)+r->height<=size.height,"Feature ROI outside image.");
        result={r->x,r->y,r->width,r->height};
    }
    require(result.width>=64 && result.height>=64 && int64_t(result.width)*result.height<=4000000,
        "Feature ROI requires at least 64x64 and at most 4MP.");
    return result;
}
void validate(const VpFeatureOptions& o) {
    require(o.detector>=0 && o.detector<=1 && o.matcher>=0 && o.matcher<=1 &&
        !(o.detector==0 && o.matcher==1),"ORB requires BF Hamming; FLANN KD-tree requires SIFT.");
    require(o.maximum_features>=200 && o.maximum_features<=3000 && o.minimum_inliers>=12 &&
        o.minimum_inliers<=o.maximum_features &&
        std::isfinite(o.ratio_threshold) && o.ratio_threshold>=.5 && o.ratio_threshold<=.9 &&
        std::isfinite(o.minimum_inlier_ratio) && o.minimum_inlier_ratio>=.5 && o.minimum_inlier_ratio<=1 &&
        std::isfinite(o.maximum_reprojection_error) && o.maximum_reprojection_error>=.5 &&
        o.maximum_reprojection_error<=5,"Invalid feature matching configuration.");
}
struct Features { std::vector<cv::KeyPoint> points; cv::Mat descriptors; };
Features detect(const cv::Mat& gray,const VpFeatureOptions& o) {
    Features result;
    cv::Scalar mean,deviation;
    cv::meanStdDev(gray,mean,deviation);
    require(deviation[0]>=5,"Feature ROI has insufficient grayscale contrast.");
    cv::Ptr<cv::Feature2D> detector;
    if(o.detector==0) detector=cv::ORB::create(o.maximum_features,1.2f,8,16,0,2,cv::ORB::HARRIS_SCORE,31,20);
    else detector=cv::SIFT::create(o.maximum_features);
    detector->detectAndCompute(gray,cv::noArray(),result.points,result.descriptors);
    require(result.points.size()==static_cast<size_t>(result.descriptors.rows),"Invalid descriptors.");
    if(result.points.size()>static_cast<size_t>(o.maximum_features)) {
        std::vector<int> indices(result.points.size());
        std::iota(indices.begin(),indices.end(),0);
        std::stable_sort(indices.begin(),indices.end(),[&](int a,int b){return result.points[a].response>result.points[b].response;});
        Features limited;
        for(int i=0;i<o.maximum_features;++i) {
            limited.points.push_back(result.points[indices[i]]);
            limited.descriptors.push_back(result.descriptors.row(indices[i]));
        }
        return limited;
    }
    return result;
}
std::vector<int> ratio_matches(const cv::Mat& a,const cv::Mat& b,const VpFeatureOptions& o,bool exact) {
    std::vector<int> result(static_cast<size_t>(a.rows),-1);
    if(a.empty() || b.rows<2) return result;
    cv::Ptr<cv::DescriptorMatcher> matcher;
    if(o.matcher==1 && !exact) matcher=cv::FlannBasedMatcher::create();
    else matcher=cv::BFMatcher::create(o.detector==0?cv::NORM_HAMMING:cv::NORM_L2);
    std::vector<std::vector<cv::DMatch>> pairs;
    matcher->knnMatch(a,b,pairs,2);
    for(const auto& pair:pairs) {
        if(pair.size()!=2) continue;
        const auto& first=pair[0]; const auto& second=pair[1];
        if(first.queryIdx>=0 && first.queryIdx<a.rows && first.trainIdx>=0 && first.trainIdx<b.rows &&
            std::isfinite(first.distance) && std::isfinite(second.distance) &&
            second.distance>0 && first.distance<o.ratio_threshold*second.distance)
            result[first.queryIdx]=first.trainIdx;
    }
    return result;
}
struct Matches { std::vector<cv::Point2f> reference,candidate; };
Matches match(const Features& a,const Features& b,const VpFeatureOptions& o,bool exact) {
    auto forward=ratio_matches(a.descriptors,b.descriptors,o,exact);
    auto backward=ratio_matches(b.descriptors,a.descriptors,o,exact);
    // FLANN approximate matches must independently pass exact uniqueness.
    // No BF fallback is used to replace failed FLANN matches.
    if(o.matcher==1 && !exact) {
        const auto f=ratio_matches(a.descriptors,b.descriptors,o,true);
        const auto r=ratio_matches(b.descriptors,a.descriptors,o,true);
        for(size_t i=0;i<forward.size();++i) if(forward[i]!=f[i]) forward[i]=-1;
        for(size_t i=0;i<backward.size();++i) if(backward[i]!=r[i]) backward[i]=-1;
    }
    Matches result;
    for(size_t i=0;i<forward.size();++i) {
        const int j=forward[i];
        if(j<0 || backward[j]!=static_cast<int>(i)) continue;
        result.reference.push_back(a.points[i].pt); result.candidate.push_back(b.points[j].pt);
    }
    return result;
}
bool project(const cv::Matx33d& h,cv::Point2d p,cv::Point2d& q,double* denominator=nullptr) {
    double d=h(2,0)*p.x+h(2,1)*p.y+h(2,2);
    if(denominator) *denominator=d;
    if(!std::isfinite(d) || std::abs(d)<1e-9) return false;
    q={(h(0,0)*p.x+h(0,1)*p.y+h(0,2))/d,(h(1,0)*p.x+h(1,1)*p.y+h(1,2))/d};
    return std::isfinite(q.x) && std::isfinite(q.y);
}
double hull_area(const std::vector<cv::Point2f>& points) {
    if(points.size()<3) return 0;
    std::vector<cv::Point2f> hull;
    cv::convexHull(points,hull);
    return cv::contourArea(hull);
}
struct Pose {
    cv::Matx33d h;
    std::vector<cv::Point2f> corners;
    cv::Point2d center;
    int inliers=0;
    double ratio=0,rms=0,reference_coverage=0,candidate_coverage=0;
};
bool estimate(const Matches& matches,cv::Size reference,cv::Size candidate,const VpFeatureOptions& o,Pose& pose) {
    if(matches.reference.size()<static_cast<size_t>(o.minimum_inliers)) return false;
    cv::Mat mask;
    cv::Mat h=cv::findHomography(matches.reference,matches.candidate,cv::RANSAC,
        o.maximum_reprojection_error,mask,2000,.995);
    if(h.empty() || h.rows!=3 || h.cols!=3 || !cv::checkRange(h) ||
        mask.total()!=matches.reference.size() || std::abs(h.at<double>(2,2))<1e-9) return false;
    h/=h.at<double>(2,2);
    cv::Matx33d matrix;
    for(int y=0;y<3;++y) for(int x=0;x<3;++x) matrix(y,x)=h.at<double>(y,x);
    if(std::abs(cv::determinant(matrix))<1e-9) return false;
    const auto inverse=matrix.inv(cv::DECOMP_LU);
    if(!cv::checkRange(cv::Mat(inverse))) return false;
    const std::array<cv::Point2d,4> edges={cv::Point2d(-.5,-.5),
        cv::Point2d(reference.width-.5,-.5),cv::Point2d(reference.width-.5,reference.height-.5),
        cv::Point2d(-.5,reference.height-.5)};
    std::vector<cv::Point2f> corners;
    double low=1e100,high=0;
    for(const auto& edge:edges) {
        cv::Point2d q; double d;
        if(!project(matrix,edge,q,&d) || d<=0 || q.x<.5 || q.y<.5 ||
            q.x>candidate.width-1.5 || q.y>candidate.height-1.5) return false;
        low=std::min(low,d); high=std::max(high,d);
        corners.emplace_back(static_cast<float>(q.x),static_cast<float>(q.y));
    }
    if(high/low>2 || !cv::isContourConvex(corners)) return false;
    const double original_area=static_cast<double>(reference.width)*reference.height;
    const double projected_area=cv::contourArea(corners,true);
    if(projected_area<original_area*.25 || projected_area>original_area*4) return false;
    for(int i=0;i<4;++i) {
        const double length=cv::norm(corners[(i+1)%4]-corners[i]);
        const double initial=i%2==0?reference.width:reference.height;
        if(length/initial<.4 || length/initial>2.5) return false;
        const auto a=corners[(i+3)%4]-corners[i], b=corners[(i+1)%4]-corners[i];
        const double cosine=a.dot(b)/(cv::norm(a)*cv::norm(b));
        if(!std::isfinite(cosine) || std::abs(cosine)>.85) return false;
    }
    cv::Point2d center;
    if(!project(matrix,{(reference.width-1)*.5,(reference.height-1)*.5},center)) return false;
    std::vector<cv::Point2f> ref_inliers,cand_inliers;
    std::array<bool,4> quadrants{};
    double squared=0;
    for(size_t i=0;i<matches.reference.size();++i) {
        if(!mask.ptr<unsigned char>()[i]) continue;
        const auto a=matches.reference[i], b=matches.candidate[i];
        cv::Point2d projected,back;
        if(!project(matrix,a,projected) || !project(inverse,b,back)) continue;
        const double e=cv::norm(projected-cv::Point2d(b));
        if(e>o.maximum_reprojection_error || cv::norm(back-cv::Point2d(a))>o.maximum_reprojection_error*2.5) continue;
        // Multiple orientations at one point cannot inflate spatial support.
        bool duplicate=false;
        for(size_t j=0;j<ref_inliers.size();++j)
            if(cv::norm(ref_inliers[j]-a)<1 || cv::norm(cand_inliers[j]-b)<1) {duplicate=true;break;}
        if(duplicate) continue;
        ref_inliers.push_back(a); cand_inliers.push_back(b);
        squared+=e*e;
        quadrants[(a.x>=reference.width*.5?1:0)+(a.y>=reference.height*.5?2:0)]=true;
    }
    const int n=static_cast<int>(ref_inliers.size());
    const double ratio=static_cast<double>(n)/matches.reference.size();
    if(n<o.minimum_inliers || ratio<o.minimum_inlier_ratio ||
        !std::all_of(quadrants.begin(),quadrants.end(),[](bool v){return v;})) return false;
    const double ref_coverage=hull_area(ref_inliers)/original_area;
    const double cand_coverage=hull_area(cand_inliers)/projected_area;
    if(ref_coverage<.15 || cand_coverage<.15 || ref_coverage>1.000001 || cand_coverage>1.000001) return false;
    pose={matrix,corners,center,n,ratio,std::sqrt(squared/n),ref_coverage,cand_coverage};
    return true;
}
bool appearance(const cv::Mat& reference,const cv::Mat& candidate,const Pose& pose) {
    cv::Mat restored,score;
    cv::warpPerspective(candidate,restored,pose.h,reference.size(),cv::INTER_LINEAR|cv::WARP_INVERSE_MAP,cv::BORDER_CONSTANT);
    cv::Scalar mean,deviation;
    cv::meanStdDev(restored,mean,deviation);
    if(deviation[0]<5) return false;
    cv::matchTemplate(restored,reference,score,cv::TM_CCOEFF_NORMED);
    return cv::checkRange(score) && score.at<float>(0,0)>=.65;
}
Features outside_pose(const Features& all,const Pose& pose) {
    Features outside;
    for(size_t i=0;i<all.points.size();++i) {
        if(cv::pointPolygonTest(pose.corners,all.points[i].pt,false)>=0) continue;
        outside.points.push_back(all.points[i]);
        outside.descriptors.push_back(all.descriptors.row(static_cast<int>(i)));
    }
    return outside;
}
}
int vp_feature_locate(const void* candidate_handle,const void* reference_handle,
    const VpRect* search_roi,const VpRect* reference_roi,const VpFeatureOptions* options,VpFeatureLocation* output) {
    return vw::guard([&] {
        require(output,"Missing feature location output."); *output={};
        require(options,"Missing feature matching configuration."); const auto& o=*options; validate(o);
        const auto& candidate=vw::image(candidate_handle); const auto& reference=vw::image(reference_handle);
        const auto search=region(search_roi,candidate.size()), pattern=region(reference_roi,reference.size());
        const cv::Mat image=vw::gray(candidate(search)), templ=vw::gray(reference(pattern));
        const auto a=detect(templ,o), b=detect(image,o);
        require(a.points.size()>=static_cast<size_t>(o.minimum_inliers) &&
            b.points.size()>=static_cast<size_t>(o.minimum_inliers),"Insufficient feature keypoints.");
        const auto matches=match(a,b,o,false);
        Pose pose;
        require(estimate(matches,templ.size(),image.size(),o,pose),"Insufficient unique inliers, support or valid geometry.");
        require(appearance(templ,image,pose),"Feature homography failed whole-pattern grayscale consistency.");
        const auto alternate=outside_pose(b,pose);
        Pose competitor;
        require(!estimate(match(a,alternate,o,true),templ.size(),image.size(),o,competitor),
            "Ambiguous feature location: competing homography.");
        const cv::Matx33d from_global(1,0,-pattern.x,0,1,-pattern.y,0,0,1);
        const cv::Matx33d to_global(1,0,search.x,0,1,search.y,0,0,1);
        cv::Matx33d h=to_global*pose.h*from_global;
        require(std::isfinite(h(2,2)) && std::abs(h(2,2))>=1e-9,"Global homography cannot be normalized.");
        h*=1/h(2,2);
        require(cv::checkRange(cv::Mat(h)),"Invalid global homography.");
        for(auto& p:pose.corners) p+=cv::Point2f(static_cast<float>(search.x),static_cast<float>(search.y));
        *output={static_cast<int>(a.points.size()),static_cast<int>(b.points.size()),
            static_cast<int>(matches.reference.size()),pose.inliers,pose.ratio,pose.rms,
            pose.reference_coverage,pose.candidate_coverage,pose.center.x+search.x,pose.center.y+search.y,
            pose.corners[0].x,pose.corners[0].y,pose.corners[1].x,pose.corners[1].y,
            pose.corners[2].x,pose.corners[2].y,pose.corners[3].x,pose.corners[3].y,
            h(0,0),h(0,1),h(0,2),h(1,0),h(1,1),h(1,2),h(2,0),h(2,1),h(2,2)};
    });
}
