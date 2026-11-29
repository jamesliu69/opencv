#include "planar_calibration.h"
#include "bridge_support.h"
#include <algorithm>
#include <cmath>
#include <vector>

namespace {
void require(bool condition, const char* message) {
    if (!condition) throw std::invalid_argument(message);
}

struct Normalized {
    std::vector<cv::Point2d> points;
    cv::Matx33d transform;
};

// Hartley normalization：中心平移、平均距離 sqrt(2)，改善 DLT 的條件數。
Normalized normalize(const std::vector<cv::Point2d>& points) {
    cv::Point2d center;
    for (auto p : points) center += p;
    center *= 1.0 / static_cast<double>(points.size());
    double average = 0;
    for (auto p : points) average += cv::norm(p-center);
    average /= static_cast<double>(points.size());
    require(std::isfinite(average) && average > 1e-8, "Degenerate calibration point extent.");
    const double scale = std::sqrt(2.0)/average;
    Normalized result;
    result.transform = cv::Matx33d(scale,0,-scale*center.x,0,scale,-scale*center.y,0,0,1);
    for (auto p : points) result.points.push_back((p-center)*scale);
    for (size_t i=0; i<result.points.size(); ++i)
        for(size_t j=0; j<i; ++j)
            require(cv::norm(result.points[i]-result.points[j]) > 1e-7, "Duplicate or indistinguishable calibration points.");
    return result;
}

cv::Point2d project(const cv::Matx33d& matrix, cv::Point2d p) {
    const cv::Vec3d q = matrix * cv::Vec3d(p.x,p.y,1);
    const double bound = std::abs(matrix(2,0)*p.x)+std::abs(matrix(2,1)*p.y)+std::abs(matrix(2,2));
    require(std::isfinite(q[2]) && std::abs(q[2]) > 1e-9 * bound && bound > 0,
        "Calibration projection is singular.");
    cv::Point2d result(q[0]/q[2],q[1]/q[2]);
    require(std::isfinite(result.x) && std::isfinite(result.y), "Nonfinite calibration projection.");
    return result;
}

cv::Matx33d solve_dlt(const Normalized& pixel, const Normalized& world) {
    const int n = static_cast<int>(pixel.points.size());
    cv::Mat design(2*n,9,CV_64F);
    for (int i=0; i<n; ++i) {
        const auto p=pixel.points[i], q=world.points[i];
        const double row1[] = {-p.x,-p.y,-1,0,0,0,q.x*p.x,q.x*p.y,q.x};
        const double row2[] = {0,0,0,-p.x,-p.y,-1,q.y*p.x,q.y*p.y,q.y};
        std::copy_n(row1,9,design.ptr<double>(2*i));
        std::copy_n(row2,9,design.ptr<double>(2*i+1));
    }
    cv::Mat singular,u,vt;
    // N=4 有 8 rows / 9 columns，需要完整 Vt；其他使用薄 SVD，避免大型 U。
    cv::SVD::compute(design,singular,u,vt,n==4 ? cv::SVD::FULL_UV : 0);
    require(vt.rows==9 && vt.cols==9 && singular.total()>=8 &&
        singular.at<double>(7)>singular.at<double>(0)*1e-6,
        "Calibration points are collinear, nearly collinear or otherwise rank deficient.");
    cv::Matx33d normalized;
    std::copy_n(vt.ptr<double>(8),9,normalized.val);
    cv::Mat sv;
    cv::SVD::compute(cv::Mat(normalized),sv);
    require(sv.at<double>(2)>sv.at<double>(0)*1e-8, "Calibration homography is ill-conditioned.");
    auto matrix=world.transform.inv()*normalized*pixel.transform;
    double maxAbs=0;
    for (double value : matrix.val) {
        require(std::isfinite(value),"Nonfinite homography coefficient.");
        maxAbs=std::max(maxAbs,std::abs(value));
    }
    require(maxAbs>0,"Empty homography.");
    matrix *= 1.0/maxAbs;
    // 定義固定全域符號，便於版本保存；符號以絕對值最大元素決定。
    for (double value : matrix.val) if (std::abs(value)>=1.0-1e-14) {
        if(value<0) matrix *= -1;
        break;
    }
    return matrix;
}
}

int vp_planar_solve(int width, int height, const VpPlanarPair* points, int count, VpPlanarFit* output) {
    return vw::guard([&] {
        require(output != nullptr, "Missing planar calibration output.");
        *output={};
        require(width>=2 && height>=2 && width<=16384 && height<=16384 &&
            static_cast<int64_t>(width)*height<=40000000, "Invalid calibration image size.");
        require(points && count>=4 && count<=512, "Planar calibration requires 4-512 paired points.");
        std::vector<cv::Point2d> pixels, world;
        for (int i=0; i<count; ++i) {
            const auto& p=points[i];
            require(std::isfinite(p.pixel_x) && std::isfinite(p.pixel_y) &&
                p.pixel_x>=0 && p.pixel_x<=width-1 && p.pixel_y>=0 && p.pixel_y<=height-1,
                "Calibration pixel point is outside the image.");
            require(std::isfinite(p.world_x) && std::isfinite(p.world_y) &&
                std::abs(p.world_x)<=1e6 && std::abs(p.world_y)<=1e6, "Invalid world point (mm).");
            pixels.emplace_back(p.pixel_x,p.pixel_y);
            world.emplace_back(p.world_x,p.world_y);
        }
        const auto matrix=solve_dlt(normalize(pixels),normalize(world));
        // 齊次分母在所有對應點同號 => 在其 convex hull 內不會穿越無窮遠。
        const double first=matrix(2,0)*pixels[0].x+matrix(2,1)*pixels[0].y+matrix(2,2);
        double sum=0, maximum=0;
        for (int i=0;i<count;++i) {
            const auto p=pixels[i];
            const auto projected=project(matrix,p);
            const double denominator=matrix(2,0)*p.x+matrix(2,1)*p.y+matrix(2,2);
            require((denominator>0)==(first>0), "Homography horizon crosses the calibration region.");
            const double error=cv::norm(projected-world[i]);
            require(std::isfinite(error),"Invalid planar residual.");
            sum+=error*error;
            maximum=std::max(maximum,error);
        }
        VpPlanarFit result{};
        std::copy_n(matrix.val,9,result.matrix);
        result.rms_mm=std::sqrt(sum/count);
        result.maximum_error_mm=maximum;
        *output=result;
    });
}
