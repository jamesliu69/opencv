#include "calibration_boards.h"
#include "bridge_support.h"
#include <opencv2/calib.hpp>
#include <opencv2/geometry.hpp>
#include <opencv2/objdetect.hpp>
#include <algorithm>
#include <cmath>
#include <vector>

namespace {
void require(bool ok,const char* text) { if (!ok) throw std::invalid_argument(text); }
void check(const VpCalibrationBoard& b) {
    require(b.kind>=1 && b.kind<=3 && b.columns>=3 && b.columns<=100 && b.rows>=3 && b.rows<=100 &&
        std::isfinite(b.square) && b.square>0 && b.square<=100000 && static_cast<float>(b.square)>0,
        "Invalid calibration board geometry.");
    if (b.kind==3) {
        require(b.dictionary>=0 && b.dictionary<=15 && std::isfinite(b.marker) && b.marker>0 &&
            b.marker<b.square && static_cast<float>(b.marker)>0 &&
            static_cast<float>(b.marker)<static_cast<float>(b.square),
            "Invalid ChArUco dictionary or marker length.");
        const int capacities[]={50,100,250,1000};
        require((b.columns+1)*(b.rows+1)/2<=capacities[b.dictionary%4],
            "ChArUco board has more markers than its dictionary.");
    } else require(b.dictionary==-1 && b.marker==0,"Circle grid must not specify marker settings.");
}
cv::aruco::CharucoBoard charuco(const VpCalibrationBoard& b) {
    return cv::aruco::CharucoBoard({b.columns+1,b.rows+1},static_cast<float>(b.square),
        static_cast<float>(b.marker),cv::aruco::getPredefinedDictionary(b.dictionary));
}
std::vector<cv::Point3f> object_grid(const VpCalibrationBoard& b) {
    if (b.kind==3) return charuco(b).getChessboardCorners();
    std::vector<cv::Point3f> result;
    for (int y=0;y<b.rows;++y)
        for (int x=0;x<b.columns;++x)
            result.emplace_back(static_cast<float>((b.kind==2 ? 2*x+y%2 : x)*b.square),
                static_cast<float>(y*b.square),0.0f);
    return result;
}
void check_point(cv::Point2f p,cv::Size size) {
    require(std::isfinite(p.x) && std::isfinite(p.y) && p.x>=0 && p.y>=0 && p.x<size.width && p.y<size.height,
        "Calibration point is outside image.");
}
// OpenCV's asymmetric finder traverses two interleaved sub-grids. For an even
// number of rows its ordering can start on the wrong parity after a 180-degree
// view change. Validate actual correspondences against the planar board rather
// than accepting an incorrectly interleaved array as calibration observations.
double ordering_error(const std::vector<cv::Point2f>& points,const VpCalibrationBoard& b) {
    std::vector<cv::Point2f> grid;
    for(const auto& p:object_grid(b)) grid.emplace_back(p.x,p.y);
    const cv::Mat homography=cv::findHomography(grid,points,0);
    if(homography.empty() || !cv::checkRange(homography)) return 1e100;
    std::vector<cv::Point2f> projected;
    cv::perspectiveTransform(grid,projected,homography);
    double maximum=0;
    double pitch=1e100;
    for(size_t i=0;i<points.size();++i) {
        const double residual=cv::norm(projected[i]-points[i]);
        if(!std::isfinite(residual)) return 1e100;
        maximum=std::max(maximum,residual);
        if(i%static_cast<size_t>(b.columns)!=0) pitch=std::min(pitch,cv::norm(points[i]-points[i-1]));
    }
    return pitch>0 && std::isfinite(maximum) ? maximum/pitch : 1e100;
}
cv::Vec<double,6> constraint(const cv::Vec3d& a,const cv::Vec3d& b) {
    return {a[0]*b[0],a[0]*b[1]+a[1]*b[0],a[1]*b[1],a[2]*b[0]+a[0]*b[2],
        a[2]*b[1]+a[1]*b[2],a[2]*b[2]};
}
void check_views(const std::vector<std::vector<cv::Point2f>>& points,
    const std::vector<cv::Point3f>& grid,double square,cv::Size size) {
    std::vector<cv::Point2d> object;
    for (const auto& p:grid) object.emplace_back(p.x/square,p.y/square);
    cv::Mat constraints(static_cast<int>(points.size())*2,6,CV_64F);
    for (size_t v=0;v<points.size();++v) {
        const auto& current=points[v];
        for (size_t previous=0;previous<v;++previous) {
            double direct=0, reverse=0;
            for (size_t i=0;i<current.size();++i) {
                const cv::Point2d a=cv::Point2d(current[i])-cv::Point2d(points[previous][i]);
                const cv::Point2d b=cv::Point2d(current[i])-cv::Point2d(points[previous][current.size()-1-i]);
                direct+=a.dot(a); reverse+=b.dot(b);
            }
            require(std::sqrt(std::min(direct,reverse)/current.size())>=1,
                "Repeated or nearly identical calibration views.");
        }
        std::vector<cv::Point2d> normalized;
        for (const auto& p:current) normalized.emplace_back((p.x-size.width*.5)/std::max(size.width,size.height),
            (p.y-size.height*.5)/std::max(size.width,size.height));
        cv::Mat h=cv::findHomography(object,normalized,0);
        require(!h.empty() && cv::checkRange(h),"Degenerate calibration view.");
        const cv::Vec3d a(h.at<double>(0,0),h.at<double>(1,0),h.at<double>(2,0));
        const cv::Vec3d b(h.at<double>(0,1),h.at<double>(1,1),h.at<double>(2,1));
        const cv::Vec<double,6> equations[]={constraint(a,b),constraint(a,a)-constraint(b,b)};
        for(int row=0;row<2;++row) {
            const double length=cv::norm(equations[row]);
            require(std::isfinite(length) && length>0,"Degenerate calibration constraints.");
            for(int i=0;i<6;++i) constraints.at<double>(static_cast<int>(v)*2+row,i)=equations[row][i]/length;
        }
    }
    cv::Mat singular;
    cv::SVD::compute(constraints,singular);
    require(singular.at<double>(4)>=singular.at<double>(0)*1e-4,"Calibration views need different tilts and distances.");
}
}

int vp_calibration_board_detect(const void* image,const VpCalibrationBoard* board,float* xy,int capacity,int* found) {
    return vw::guard([&] {
        require(found,"Missing detection status."); *found=0;
        require(board,"Missing calibration board."); const auto& b=*board; check(b);
        const int count=b.columns*b.rows;
        require(xy && capacity>=count*2,"Insufficient detection output capacity.");
        const cv::Mat gray=vw::gray(vw::image(image));
        require(gray.cols<=16384 && gray.rows<=16384 && gray.total()<=40000000,
            "Calibration image exceeds size limit.");
        std::vector<cv::Point2f> points;
        if (b.kind==3) {
            auto target=charuco(b);
            cv::aruco::CharucoDetector detector(target);
            std::vector<cv::Point2f> detected;
            std::vector<int> ids;
            detector.detectBoard(gray,detected,ids);
            if (ids.size()!=static_cast<size_t>(count) || detected.size()!=ids.size()) return;
            points.resize(count);
            std::vector<bool> seen(count,false);
            for (size_t i=0;i<ids.size();++i) {
                require(ids[i]>=0 && ids[i]<count && !seen[ids[i]],"Invalid or duplicate ChArUco corner ID.");
                seen[ids[i]]=true; points[ids[i]]=detected[i];
            }
        } else {
            cv::SimpleBlobDetector::Params parameters;
            parameters.filterByColor=true; parameters.blobColor=0;
            parameters.filterByArea=true; parameters.minArea=5;
            parameters.maxArea=static_cast<float>(gray.total())/4;
            parameters.filterByCircularity=false;
            parameters.filterByConvexity=true; parameters.minConvexity=.8f;
            parameters.filterByInertia=true; parameters.minInertiaRatio=.1f;
            const auto detector=cv::SimpleBlobDetector::create(parameters);
            const int flags=b.kind==1 ? cv::CALIB_CB_SYMMETRIC_GRID : cv::CALIB_CB_ASYMMETRIC_GRID;
            if (!cv::findCirclesGrid(gray,{b.columns,b.rows},points,flags,detector)) return;
            if (points.size()!=static_cast<size_t>(count)) return;
            if (b.kind==2) {
                double best=ordering_error(points,b);
                if (b.rows%2==0) {
                    auto corrected=points;
                    for(int row=0;row<b.rows;row+=2)
                        std::swap_ranges(corrected.begin()+row*b.columns,
                            corrected.begin()+(row+1)*b.columns,corrected.begin()+(row+1)*b.columns);
                    const double alternative=ordering_error(corrected,b);
                    if(alternative<best) { points=std::move(corrected); best=alternative; }
                }
                if(best>.2) return;
            }
        }
        require(points.size()==static_cast<size_t>(count),"Calibration board detection count mismatch.");
        for(int i=0;i<count;++i) {
            check_point(points[i],gray.size()); xy[i*2]=points[i].x; xy[i*2+1]=points[i].y;
        }
        *found=1;
    });
}
int vp_calibration_board_solve(const VpCalibrationBoard* board,const float* xy,int xy_count,int views,
    int width,int height,double* matrix,double* distortion,double* rms,double* errors) {
    return vw::guard([&] {
        require(board,"Missing calibration board."); const auto& b=*board; check(b);
        const int count=b.columns*b.rows;
        require(views>=5 && views<=100 && width>0 && height>0 && width<=16384 && height<=16384 &&
            int64_t(width)*height<=40000000 && xy && int64_t(views)*count*2==xy_count &&
            matrix && distortion && rms && errors,"Invalid calibration solve dimensions or outputs.");
        const auto grid=object_grid(b);
        require(grid.size()==static_cast<size_t>(count),"Invalid physical board point count.");
        std::vector<std::vector<cv::Point3f>> objects(views,grid);
        std::vector<std::vector<cv::Point2f>> points(views);
        for(int v=0;v<views;++v)
            for(int i=0;i<count;++i) {
                const auto offset=(v*count+i)*2;
                cv::Point2f point(xy[offset],xy[offset+1]); check_point(point,{width,height});
                points[v].push_back(point);
            }
        check_views(points,grid,b.square,{width,height});
        cv::Mat camera,coefficients;
        std::vector<cv::Mat> rotations,translations;
        const double value=cv::calibrateCamera(objects,points,{width,height},camera,coefficients,rotations,translations);
        require(std::isfinite(value) && camera.total()==9 && coefficients.total()==5 &&
            cv::checkRange(camera) && cv::checkRange(coefficients) && camera.at<double>(0,0)>0 &&
            camera.at<double>(1,1)>0,"Calibration produced invalid pinhole model.");
        for(int v=0;v<views;++v) {
            std::vector<cv::Point2f> projected;
            cv::projectPoints(grid,rotations[v],translations[v],camera,coefficients,projected);
            double squared=0;
            for(int i=0;i<count;++i) {
                const cv::Point2d delta=cv::Point2d(projected[i])-cv::Point2d(points[v][i]);
                squared+=delta.dot(delta);
            }
            errors[v]=std::sqrt(squared/count);
            require(std::isfinite(errors[v]),"Invalid per-view reprojection RMS.");
        }
        std::copy(camera.ptr<double>(),camera.ptr<double>()+9,matrix);
        std::copy(coefficients.ptr<double>(),coefficients.ptr<double>()+5,distortion);
        *rms=value;
    });
}
