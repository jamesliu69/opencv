#include "roi_mask.h"
#include "bridge_support.h"
#include <algorithm>
#include <cmath>
#include <vector>

namespace {
constexpr double epsilon = 1e-9;
constexpr int max_shapes = 64, max_vertices = 256, max_points = 4096;
constexpr int64_t max_work = 400000000;

void require(bool condition, const char* message) {
    if (!condition) throw std::invalid_argument(message);
}
struct Bounds { double left, top, right, bottom; };
double cross(cv::Point2d a, cv::Point2d b, cv::Point2d p) {
    return (b.x-a.x)*(p.y-a.y)-(b.y-a.y)*(p.x-a.x);
}
bool on_segment(cv::Point2d a, cv::Point2d b, cv::Point2d p) {
    return std::abs(cross(a,b,p)) <= epsilon &&
        p.x >= std::min(a.x,b.x)-epsilon && p.x <= std::max(a.x,b.x)+epsilon &&
        p.y >= std::min(a.y,b.y)-epsilon && p.y <= std::max(a.y,b.y)+epsilon;
}
bool intersects(cv::Point2d a, cv::Point2d b, cv::Point2d c, cv::Point2d d) {
    if (on_segment(a,b,c) || on_segment(a,b,d) || on_segment(c,d,a) || on_segment(c,d,b)) return true;
    return ((cross(a,b,c)>0) != (cross(a,b,d)>0)) &&
           ((cross(c,d,a)>0) != (cross(c,d,b)>0));
}
void validate_polygon(const std::vector<cv::Point2d>& pts) {
    const size_t n = pts.size();
    double area = 0;
    for (size_t i=0; i<n; ++i) {
        const auto a=pts[i], b=pts[(i+1)%n], c=pts[(i+2)%n];
        require(cv::norm(a-b)>epsilon && std::abs(cross(a,b,c))>epsilon,
            "Polygon has repeated or collinear consecutive vertices.");
        area += a.x*b.y-a.y*b.x;
        for (size_t j=i+1; j<n; ++j) {
            if (j==i+1 || (i==0 && j==n-1)) continue;
            require(!intersects(a,b,pts[j],pts[(j+1)%n]), "Polygon edges self-intersect.");
        }
    }
    require(std::abs(area)>epsilon, "Polygon has zero area.");
}
bool polygon_contains(const std::vector<cv::Point2d>& pts, cv::Point2d p) {
    bool inside = false;
    for (size_t i=0,j=pts.size()-1; i<pts.size(); j=i++) {
        const auto a=pts[j], b=pts[i];
        if (on_segment(a,b,p)) return true;
        if ((a.y>p.y)!=(b.y>p.y) && p.x < (b.x-a.x)*(p.y-a.y)/(b.y-a.y)+a.x)
            inside = !inside;
    }
    return inside;
}
struct Shape {
    VpRoiShape spec;
    std::vector<cv::Point2d> pts;
    double c=1,s=0;
    Bounds bounds{};
    bool contains(int x,int y) const {
        const auto& p=spec;
        double dx=x-p.x,dy=y-p.y;
        double u=c*dx-s*dy,v=s*dx+c*dy;
        const double rx=p.width*.5,ry=p.height*.5;
        switch(p.kind) {
        case 0: case 1:
            return std::abs(u)<=rx+epsilon && std::abs(v)<=ry+epsilon;
        case 2:
            return std::hypot(dx,dy)<=rx+epsilon;
        case 3:
            return std::hypot(u/rx,v/ry)<=1+epsilon;
        case 4:
            return polygon_contains(pts,{static_cast<double>(x),static_cast<double>(y)});
        case 5: {
            const auto a=pts[0], d=pts[1]-a;
            const auto q=cv::Point2d(x,y)-a;
            const double t=std::clamp(q.dot(d)/d.dot(d),0.0,1.0);
            return cv::norm(q-t*d)<=rx+epsilon;
        }
        case 6:
            return x==p.x && y==p.y;
        case 7: {
            const double distance=std::hypot(dx,dy);
            return distance<=rx+epsilon && distance>=ry-epsilon;
        }
        default: return false;
        }
    }
};
Shape prepare(const VpRoiShape& p,const VpRoiVertex* points,int point_count,int width,int height,int& used) {
    require(p.kind>=0 && p.kind<=7 && (p.exclude==0 || p.exclude==1) &&
        std::isfinite(p.x) && std::isfinite(p.y) && std::isfinite(p.width) &&
        std::isfinite(p.height) && std::isfinite(p.angle_degrees) &&
        std::abs(p.x)<=16384 && std::abs(p.y)<=16384 &&
        p.width>=0 && p.width<=32768 && p.height>=0 && p.height<=32768 &&
        p.angle_degrees>=-180 && p.angle_degrees<=180,
        "Invalid ROI geometry values.");
    const bool polygon=p.kind==4,line=p.kind==5,point=p.kind==6;
    require(p.point_offset==used && p.point_count>=0 && p.point_count<=max_vertices &&
        p.point_count<=point_count-used, "Invalid ROI vertex range.");
    require(polygon ? p.point_count>=3 : line ? p.point_count==2 : p.point_count==0,
        "Unexpected ROI vertex count.");
    Shape result{};
    result.spec=p;
    for (int i=0;i<p.point_count;++i) {
        const auto pt=points[used+i];
        require(std::isfinite(pt.x) && std::isfinite(pt.y) && pt.x>=-.5 && pt.x<=width-.5 &&
            pt.y>=-.5 && pt.y<=height-.5, "ROI vertex is outside image.");
        result.pts.emplace_back(pt.x,pt.y);
    }
    used+=p.point_count;
    if (polygon || line) {
        require(p.x==0 && p.y==0 && p.height==0 && p.angle_degrees==0 &&
            (polygon ? p.width==0 : p.width>0), "Unexpected polygon/line parameters.");
        if (polygon) validate_polygon(result.pts);
        else require(cv::norm(result.pts[0]-result.pts[1])>epsilon, "Line endpoints coincide.");
        const auto first=result.pts.front();
        result.bounds={first.x,first.y,first.x,first.y};
        for (const auto& pt:result.pts) {
            auto& b=result.bounds;
            b.left=std::min(b.left,pt.x); b.right=std::max(b.right,pt.x);
            b.top=std::min(b.top,pt.y); b.bottom=std::max(b.bottom,pt.y);
        }
        if (line) {
            const double r=p.width*.5;
            result.bounds.left-=r; result.bounds.right+=r;
            result.bounds.top-=r; result.bounds.bottom+=r;
        }
    } else {
        const bool rotating=p.kind==1 || p.kind==3;
        require(rotating || p.angle_degrees==0, "Unexpected ROI angle.");
        const double radians=p.angle_degrees*CV_PI/180;
        result.c=std::cos(radians); result.s=std::sin(radians);
        double hx=p.width*.5,hy=p.height*.5;
        if (point) {
            require(p.width==0 && p.height==0 && p.x==std::trunc(p.x) && p.y==std::trunc(p.y),
                "Point ROI requires an integer pixel center.");
        } else {
            require(hx>0, "ROI width or diameter must be positive.");
            if (p.kind==2) {
                require(p.height==0,"Circle has no second dimension."); hy=hx;
            } else if (p.kind==7) {
                require(hy>0 && hy<hx,"Annulus inner diameter must be positive and smaller than outer."); hy=hx;
            } else {
                require(hy>0,"ROI height must be positive.");
                if (p.kind==3) {
                    const double ex=std::hypot(result.c*hx,result.s*hy);
                    hy=std::hypot(result.s*hx,result.c*hy); hx=ex;
                } else if (p.kind==1) {
                    const double ex=std::abs(result.c)*hx+std::abs(result.s)*hy;
                    hy=std::abs(result.s)*hx+std::abs(result.c)*hy; hx=ex;
                }
            }
        }
        result.bounds={p.x-hx,p.y-hy,p.x+hx,p.y+hy};
    }
    const auto b=result.bounds;
    require(b.left>=-.5-epsilon && b.top>=-.5-epsilon &&
        b.right<=width-.5+epsilon && b.bottom<=height-.5+epsilon,
        "ROI geometry must fit completely inside image.");
    return result;
}
void validate_inputs(const VpRoiShape* shapes,int shape_count,const VpRoiVertex* points,int point_count) {
    require(shapes && shape_count>0 && shape_count<=max_shapes &&
        point_count>=0 && point_count<=max_points && (point_count==0 || points),
        "Invalid ROI shape or point count.");
}
}

int vp_roi_validate(const VpRoiShape* shapes,int shape_count,const VpRoiVertex* points,int point_count) {
    return vw::guard([&] {
        validate_inputs(shapes,shape_count,points,point_count);
        int used=0;
        bool has_include=false;
        for (int i=0;i<shape_count;++i) {
            auto shape=prepare(shapes[i],points,point_count,16384,16384,used);
            if (!shape.spec.exclude) has_include=true;
        }
        require(used==point_count && has_include,"ROI requires included shapes and exact vertex data.");
    });
}

int vp_roi_rasterize(int width,int height,const VpRoiShape* shapes,int shape_count,
    const VpRoiVertex* points,int point_count,void** output) {
    return vw::guard([&] {
        require(output,"Missing ROI mask output."); *output=nullptr;
        require(width>0 && height>0 && width<=16384 && height<=16384 &&
            int64_t(width)*height<=40000000, "Invalid ROI mask dimensions.");
        validate_inputs(shapes,shape_count,points,point_count);
        cv::Mat included=cv::Mat::zeros(height,width,CV_8U),excluded=included.clone();
        int used=0;
        int64_t work=0;
        bool has_include=false;
        for (int i=0;i<shape_count;++i) {
            auto shape=prepare(shapes[i],points,point_count,width,height,used);
            const auto b=shape.bounds;
            const int left=std::max(0,static_cast<int>(std::ceil(b.left-epsilon)));
            const int right=std::min(width-1,static_cast<int>(std::floor(b.right+epsilon)));
            const int top=std::max(0,static_cast<int>(std::ceil(b.top-epsilon)));
            const int bottom=std::min(height-1,static_cast<int>(std::floor(b.bottom+epsilon)));
            require(left<=right && top<=bottom,"ROI has no pixel centers.");
            const int64_t cost=int64_t(right-left+1)*(bottom-top+1)*
                (shape.spec.kind==4 ? shape.spec.point_count : 1);
            require(cost<=max_work-work,"ROI raster work limit exceeded.");
            work+=cost;
            auto& mask=shape.spec.exclude ? excluded : included;
            if (!shape.spec.exclude) has_include=true;
            int count=0;
            for (int y=top;y<=bottom;++y) {
                auto* row=mask.ptr<unsigned char>(y);
                for (int x=left;x<=right;++x)
                    if (shape.contains(x,y)) { row[x]=255; ++count; }
            }
            require(count>0,"ROI has no pixel centers.");
        }
        require(used==point_count && has_include,"ROI requires included shapes and exact vertex data.");
        cv::bitwise_not(excluded,excluded);
        cv::bitwise_and(included,excluded,included);
        require(cv::countNonZero(included)>0,"ROI union minus exclusions is empty.");
        *output=new cv::Mat(std::move(included));
    });
}
