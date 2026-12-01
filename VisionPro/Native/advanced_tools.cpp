#include "advanced_tools.h"
#include "measurement_tools.h"
#include "bridge_support.h"
#include <opencv2/geometry.hpp>
#include <algorithm>
#include <climits>
#include <cmath>
#include <limits>
#include <vector>

namespace {
void require(bool condition, const char* message) {
    if (!condition) throw std::invalid_argument(message);
}

const cv::Mat& checked_image(const void* handle) {
    const auto& image = vw::matrix(handle);
    require((image.depth() == CV_8U || image.depth() == CV_16U) &&
        (image.channels() == 1 || image.channels() == 3), "Expected 8/16-bit unsigned gray or BGR image.");
    return image;
}

cv::Rect checked_roi(const VpRect* roi, cv::Size size) {
    const VpRect r = roi ? *roi : VpRect{0, 0, size.width, size.height};
    require(r.x >= 0 && r.y >= 0 && r.width > 0 && r.height > 0 &&
        static_cast<int64_t>(r.x) + r.width <= size.width &&
        static_cast<int64_t>(r.y) + r.height <= size.height, "ROI must be completely inside the image.");
    require(static_cast<int64_t>(r.width) * r.height <= 40000000, "ROI exceeds 40 million pixels.");
    return {r.x, r.y, r.width, r.height};
}

struct Components {
    cv::Rect roi;
    cv::Mat labels, stats, centroids;
    int count = 0, total = 0, largest = 0;
};

// 依原始 DN 與連通元件面積建立共用候選集合；上限未指定時保留既有量測行為。
Components segment(const void* handle, const VpRect* roi, double threshold, int dark, int minimum_area,
    int maximum_area = INT_MAX) {
    const auto& source = checked_image(handle);
    require(std::isfinite(threshold) && threshold >= 0 &&
        threshold <= (source.depth() == CV_16U ? 65535 : 255) &&
        (dark == 0 || dark == 1) && minimum_area > 0 && maximum_area >= minimum_area,
        "Invalid segmentation threshold, polarity or area range.");
    Components result;
    result.roi = checked_roi(roi, source.size());
    // 浮點門檻比較採原始 DN，不使用顯示影像或 8-bit 降階。
    cv::Mat gray, mask;
    vw::gray(source(result.roi)).convertTo(gray, CV_32F);
    cv::compare(gray, threshold, mask, dark ? cv::CMP_LE : cv::CMP_GT);
    const int labels = cv::connectedComponentsWithStats(mask, result.labels, result.stats,
        result.centroids, 8, CV_32S);
    for (int i = 1; i < labels; ++i) {
        const int area = result.stats.at<int>(i, cv::CC_STAT_AREA);
        if (area < minimum_area || area > maximum_area) continue;
        ++result.count;
        result.total += area;
        if (!result.largest || area > result.stats.at<int>(result.largest, cv::CC_STAT_AREA) ||
            (area == result.stats.at<int>(result.largest, cv::CC_STAT_AREA) &&
             (result.stats.at<int>(i, cv::CC_STAT_TOP) < result.stats.at<int>(result.largest, cv::CC_STAT_TOP) ||
              (result.stats.at<int>(i, cv::CC_STAT_TOP) == result.stats.at<int>(result.largest, cv::CC_STAT_TOP) &&
               result.stats.at<int>(i, cv::CC_STAT_LEFT) < result.stats.at<int>(result.largest, cv::CC_STAT_LEFT)))))
            result.largest = i;
    }
    return result;
}

cv::Rect bounds(const Components& c) {
    const int i = c.largest;
    return {c.stats.at<int>(i, cv::CC_STAT_LEFT), c.stats.at<int>(i, cv::CC_STAT_TOP),
        c.stats.at<int>(i, cv::CC_STAT_WIDTH), c.stats.at<int>(i, cv::CC_STAT_HEIGHT)};
}
cv::Mat component_mask(const Components& c, const cv::Rect& box) {
    cv::Mat mask;
    cv::compare(c.labels(box), c.largest, mask, cv::CMP_EQ);
    return mask;
}

// 以與量測相同的連通元件面積條件建立 ROI 遮罩，保留孔洞與物件間的空白。
cv::Mat filtered_mask(const Components& c, int minimum_area, int maximum_area = INT_MAX) {
    std::vector<unsigned char> included(static_cast<size_t>(c.stats.rows), 0);
    for (int i = 1; i < c.stats.rows; ++i)
        included[i] = c.stats.at<int>(i, cv::CC_STAT_AREA) >= minimum_area &&
            c.stats.at<int>(i, cv::CC_STAT_AREA) <= maximum_area ? 255 : 0;
    cv::Mat mask(c.labels.size(), CV_8UC1);
    for (int y = 0; y < c.labels.rows; ++y) {
        const auto* labels = c.labels.ptr<int>(y);
        auto* row = mask.ptr<unsigned char>(y);
        for (int x = 0; x < c.labels.cols; ++x) row[x] = included[labels[x]];
    }
    return mask;
}

struct Contour {
    std::vector<cv::Point> points;
    int holes = 0;
};
Contour outer_contour(const cv::Mat& mask) {
    std::vector<std::vector<cv::Point>> contours;
    std::vector<cv::Vec4i> hierarchy;
    cv::findContours(mask, contours, hierarchy, cv::RETR_CCOMP, cv::CHAIN_APPROX_NONE);
    int outer = -1;
    for (size_t i = 0; i < contours.size(); ++i) {
        if (hierarchy[i][3] == -1) {
            require(outer == -1, "Component has ambiguous outer contours.");
            outer = static_cast<int>(i);
        }
    }
    require(outer >= 0 && !contours[outer].empty(), "No exterior contour.");
    Contour result;
    for (int child = hierarchy[outer][2]; child != -1; child = hierarchy[child][0]) ++result.holes;
    result.points = std::move(contours[outer]);
    return result;
}

double direction_degrees(double x, double y) {
    double angle = std::atan2(y, x) * 180.0 / CV_PI;
    if (angle < 0) angle += 180.0;
    if (angle >= 180.0) angle -= 180.0;
    return angle;
}

VpShapeMeasurement line_measure(const cv::Mat& mask, cv::Point origin) {
    // 前景像素中心的正交最小平方法；不把兩側邊緣當成單一線段。
    const auto m = cv::moments(mask, true);
    require(m.m00 >= 2, "Line requires at least two foreground pixels.");
    const double xx = m.mu20 / m.m00, yy = m.mu02 / m.m00, xy = m.mu11 / m.m00;
    const double spread = std::hypot(xx - yy, 2 * xy);
    const double major = (xx + yy + spread) / 2, minor = std::max(0.0, (xx + yy - spread) / 2);
    require(major > 0 && minor / major < 0.99, "Line direction is ambiguous.");
    const double angle = 0.5 * std::atan2(2 * xy, xx - yy);
    const double dx = std::cos(angle), dy = std::sin(angle);
    double lo = std::numeric_limits<double>::infinity(), hi = -lo;
    const double cx = m.m10 / m.m00, cy = m.m01 / m.m00;
    for (int y = 0; y < mask.rows; ++y) {
        const auto* row = mask.ptr<unsigned char>(y);
        for (int x = 0; x < mask.cols; ++x) if (row[x]) {
            const double p = (x-cx)*dx + (y-cy)*dy;
            lo = std::min(lo, p); hi = std::max(hi, p);
        }
    }
    return {origin.x+cx, origin.y+cy, hi-lo, 0, direction_degrees(dx,dy), std::sqrt(minor)};
}

VpShapeMeasurement circle_measure(const std::vector<cv::Point>& points, cv::Point origin) {
    require(points.size() >= 5, "Circle requires at least five contour points.");
    std::vector<VpPoint> input;
    input.reserve(points.size());
    for (const auto& p : points) input.push_back({static_cast<float>(p.x), static_cast<float>(p.y)});
    VpCircleFit fit{};
    if (vp_fit_circle(input.data(), static_cast<int>(input.size()), &fit) != 0)
        throw std::invalid_argument(vp_error());
    return {origin.x + fit.x, origin.y + fit.y, 2 * fit.radius, 2 * fit.radius, 0, fit.rms};
}

VpShapeMeasurement ellipse_measure(const std::vector<cv::Point>& points, cv::Point origin) {
    require(points.size() >= 5 && cv::contourArea(points) > 0, "Ellipse requires a nondegenerate contour.");
    const auto fit = cv::fitEllipse(points);
    double major = fit.size.width, minor = fit.size.height, angle = fit.angle;
    if (minor > major) { std::swap(major, minor); angle += 90; }
    require(std::isfinite(major) && std::isfinite(minor) && minor > 0 &&
        std::isfinite(fit.center.x) && std::isfinite(fit.center.y) && std::isfinite(angle),
        "Invalid fitted ellipse.");
    const double radians = angle * CV_PI / 180;
    const double dx = std::cos(radians), dy = std::sin(radians);
    double squared = 0;
    // RMS 徑向殘差：沿每個點與中心的射線量測至擬合橢圓，不宣稱最短距離。
    for (const auto& p : points) {
        const double x = p.x - static_cast<double>(fit.center.x), y = p.y - static_cast<double>(fit.center.y);
        const double u = x*dx + y*dy, v = -x*dy + y*dx;
        const double norm = std::hypot(2*u/major, 2*v/minor);
        require(norm > 0 && std::isfinite(norm), "Ellipse contour intersects its center.");
        const double residual = std::hypot(u,v) * (1-1/norm);
        squared += residual*residual;
    }
    return {origin.x + static_cast<double>(fit.center.x), origin.y + static_cast<double>(fit.center.y),
        major, minor, direction_degrees(dx,dy), std::sqrt(squared / static_cast<double>(points.size()))};
}

// 標準 sRGB -> CIE Lab (D65)，以 double 避免 OpenCV 8-bit Lab 與浮點 LUT 量化 16-bit DN。
std::vector<double> srgb_table(int depth) {
    const int maximum = depth == CV_16U ? 65535 : 255;
    std::vector<double> table(static_cast<size_t>(maximum) + 1);
    for (int i = 0; i <= maximum; ++i) {
        const double s = static_cast<double>(i) / maximum;
        table[i] = s <= 0.04045 ? s / 12.92 : std::pow((s + 0.055) / 1.055, 2.4);
    }
    return table;
}

double lab_curve(double t) {
    constexpr double delta = 6.0/29.0;
    return t > delta*delta*delta ? std::cbrt(t) : t/(3*delta*delta) + 4.0/29.0;
}
template<typename T>
cv::Vec3d lab(const T* pixel, const std::vector<double>& table) {
    const double b = table[pixel[0]], g = table[pixel[1]], r = table[pixel[2]];
    const double x = lab_curve((0.4124564*r + 0.3575761*g + 0.1804375*b)/0.95047);
    const double y = lab_curve(0.2126729*r + 0.7151522*g + 0.0721750*b);
    const double z = lab_curve((0.0193339*r + 0.1191920*g + 0.9503041*b)/1.08883);
    return {116*y-16, 500*(x-y), 200*(y-z)};
}

template<typename T>
VpColorDifference color_difference(const cv::Mat& a, const cv::Mat& b, const std::vector<double>& table) {
    double sum = 0, maximum = 0;
    for (int y = 0; y < a.rows; ++y) {
        const T* first = a.ptr<T>(y);
        const T* second = b.ptr<T>(y);
        for (int x = 0; x < a.cols; ++x, first += 3, second += 3) {
            const auto d = lab(first, table) - lab(second, table);
            const double distance = std::sqrt(d.dot(d));
            sum += distance; maximum = std::max(maximum, distance);
        }
    }
    return {sum / static_cast<double>(a.total()), maximum};
}
}

// 將實際分割與面積篩選步驟輸出為原圖座標的獨立 8-bit 遮罩影像。
int vp_segmentation_preview(const void* image, const VpRect* roi, double threshold,
    int dark, int minimum_area, int maximum_area, int stage, VpRect* detected_roi, void** output) {
    return vw::guard([&] {
        require(output, "Missing segmentation preview output.");
        *output = nullptr;
        if (detected_roi) *detected_roi = {};
        require(stage >= 0 && stage <= 2, "Invalid segmentation preview stage.");
        const auto c = segment(image, roi, threshold, dark, minimum_area, maximum_area);
        cv::Mat mask;
        if (stage == 0) cv::compare(c.labels, 0, mask, cv::CMP_GT);
        else mask = filtered_mask(c, minimum_area, maximum_area);
        if (detected_roi) {
            cv::Rect detected;
            for (int i = 1; i < c.stats.rows; ++i) {
                const int area = c.stats.at<int>(i, cv::CC_STAT_AREA);
                if (area < minimum_area || area > maximum_area) continue;
                const cv::Rect box(c.stats.at<int>(i, cv::CC_STAT_LEFT), c.stats.at<int>(i, cv::CC_STAT_TOP),
                    c.stats.at<int>(i, cv::CC_STAT_WIDTH), c.stats.at<int>(i, cv::CC_STAT_HEIGHT));
                detected |= box;
            }
            if (detected.empty()) detected = c.roi;
            else {
                detected += c.roi.tl();
                detected = cv::Rect(detected.x - 1, detected.y - 1, detected.width + 2, detected.height + 2) & c.roi;
            }
            *detected_roi = {detected.x, detected.y, detected.width, detected.height};
        }
        cv::Mat preview(checked_image(image).size(), CV_8UC1, cv::Scalar(0));
        if (stage == 2) {
            std::vector<std::vector<cv::Point>> contours;
            cv::findContours(mask, contours, cv::RETR_LIST, cv::CHAIN_APPROX_SIMPLE);
            cv::drawContours(preview, contours, -1, cv::Scalar(255), 1, cv::LINE_8,
                cv::noArray(), INT_MAX, c.roi.tl());
        } else mask.copyTo(preview(c.roi));
        *output = new cv::Mat(std::move(preview));
    });
}

int vp_analyze_blobs(const void* image, const VpRect* roi, double threshold,
    int dark, int minimum_area, VpBlobAnalysis* output) {
    return vw::guard([&] {
        require(output, "Missing blob output.");
        *output = {};
        const auto c = segment(image, roi, threshold, dark, minimum_area);
        if (!c.count) return;
        const auto box = bounds(c);
        const auto contour = outer_contour(component_mask(c,box));
        const double area = cv::contourArea(contour.points);
        const double perimeter = cv::arcLength(contour.points, true);
        std::vector<cv::Point> hull;
        cv::convexHull(contour.points, hull);
        const double hull_area = cv::contourArea(hull);
        const auto rectangle = cv::minAreaRect(contour.points);
        const double rect_area = static_cast<double>(rectangle.size.width)*rectangle.size.height;
        *output = {c.count, c.total, c.stats.at<int>(c.largest, cv::CC_STAT_AREA),
            c.roi.x+box.x, c.roi.y+box.y, box.width, box.height, contour.holes,
            c.roi.x+c.centroids.at<double>(c.largest,0), c.roi.y+c.centroids.at<double>(c.largest,1),
            perimeter, perimeter > 0 ? std::min(1.0, 4*CV_PI*area/(perimeter*perimeter)) : 0,
            rect_area > 0 ? std::min(1.0, area/rect_area) : 0,
            hull_area > 0 ? std::min(1.0, area/hull_area) : 0,
            static_cast<double>(box.width)/box.height};
    });
}

// 由通過面積篩選的共用遮罩取得完整輪廓階層，並量測最大元件的幾何細節。
int vp_analyze_contour_details(const void* image, const VpRect* roi, double threshold,
    int dark, int minimum_area, VpContourDetails* output) {
    return vw::guard([&] {
        require(output, "Missing contour detail output.");
        *output = {};
        const auto c = segment(image, roi, threshold, dark, minimum_area);
        if (!c.count) return;
        cv::Mat filtered = filtered_mask(c, minimum_area);
        std::vector<std::vector<cv::Point>> contours;
        std::vector<cv::Vec4i> hierarchy;
        cv::findContours(filtered, contours, hierarchy, cv::RETR_TREE, cv::CHAIN_APPROX_SIMPLE);
        require(contours.size() <= 1000000, "Too many contours.");
        output->contour_count=static_cast<int>(contours.size());
        // Compute depth with memoization; parent chains cannot cause quadratic traversal.
        std::vector<int> depths(contours.size(), 0), chain;
        for (int i=0; i<output->contour_count; ++i) {
            int current=i;
            chain.clear();
            while (current >= 0 && depths[current] == 0) {
                chain.push_back(current); current=hierarchy[current][3];
            }
            int depth=current < 0 ? 0 : depths[current];
            for (auto j=chain.rbegin(); j!=chain.rend(); ++j) depths[*j]=++depth;
            output->hierarchy_depth=std::max(output->hierarchy_depth, depths[i]);
        }
        const auto box=bounds(c);
        if (box.x==0 || box.y==0 || box.br().x==c.roi.width || box.br().y==c.roi.height) return;
        const auto contour=outer_contour(component_mask(c,box));
        if (contour.points.size()<3 || cv::contourArea(contour.points)<=0) return;
        const auto rectangle=cv::minAreaRect(contour.points);
        double major=rectangle.size.width, minor=rectangle.size.height, angle=rectangle.angle;
        if (minor>major) { std::swap(major,minor); angle+=90; }
        if (!(minor>0 && std::isfinite(major) && std::isfinite(minor))) return;
        angle=std::fmod(angle,180.0); if (angle<0) angle+=180.0;
        std::vector<int> hull_indices;
        cv::convexHull(contour.points,hull_indices,false,false);
        std::vector<cv::Point> hull, polygon;
        for (const auto index : hull_indices) hull.push_back(contour.points[index]);
        cv::approxPolyDP(contour.points, polygon, 1.0, true); // fixed 1 px, original image coordinates
        std::vector<cv::Vec4i> defects;
        if (hull_indices.size()>=3 && contour.points.size()>3)
            cv::convexityDefects(contour.points,hull_indices,defects);
        double depth=0;
        for (const auto& defect : defects) depth=std::max(depth,defect[3]/256.0);
        output->geometry_valid=1;
        // A nearly square minimum-area box has no unique long-axis direction.
        output->angle_valid=(major-minor)>std::max(1e-5,major*1e-3) ? 1 : 0;
        output->hull_vertices=static_cast<int>(hull.size());
        output->approximation_vertices=static_cast<int>(polygon.size());
        output->defect_count=static_cast<int>(defects.size());
        output->hull_area_px=cv::contourArea(hull);
        output->hull_perimeter_px=cv::arcLength(hull,true);
        output->rotated_center_x=c.roi.x+box.x+rectangle.center.x;
        output->rotated_center_y=c.roi.y+box.y+rectangle.center.y;
        output->rotated_major_px=major;
        output->rotated_minor_px=minor;
        output->rotated_angle_degrees=angle;
        output->maximum_defect_depth_px=depth;
    });
}

int vp_measure_shape(const void* image, const VpRect* roi, double threshold,
    int dark, int minimum_area, int kind, VpShapeMeasurement* output) {
    return vw::guard([&] {
        require(output, "Missing shape output.");
        *output = {};
        require(kind >= 0 && kind <= 2, "Invalid shape kind.");
        const auto c = segment(image, roi, threshold, dark, minimum_area);
        require(c.count == 1, "Shape measurement requires exactly one qualifying component.");
        const auto box = bounds(c);
        require(box.x > 0 && box.y > 0 && box.br().x < c.roi.width && box.br().y < c.roi.height,
            "Shape touches the ROI boundary.");
        const auto mask = component_mask(c,box);
        const cv::Point origin = c.roi.tl() + box.tl();
        if (kind == 0) *output = line_measure(mask, origin);
        else {
            const auto contour = outer_contour(mask);
            require(cv::contourArea(contour.points) > 0, "Shape contour is degenerate.");
            *output = kind == 1 ? circle_measure(contour.points, origin) : ellipse_measure(contour.points, origin);
        }
        require(std::isfinite(output->center_x) && std::isfinite(output->center_y) &&
            std::isfinite(output->major_px) && std::isfinite(output->minor_px) &&
            std::isfinite(output->angle_degrees) && std::isfinite(output->rms_error_px), "Nonfinite shape measurement.");
    });
}

int vp_color_difference(const void* candidate, const void* reference, const VpRect* roi,
    VpColorDifference* output) {
    return vw::guard([&] {
        require(output, "Missing color difference output.");
        *output = {};
        const auto& a = checked_image(candidate);
        const auto& b = checked_image(reference);
        require(a.channels() == 3 && b.channels() == 3 && a.type() == b.type() &&
            a.size() == b.size(), "Color difference requires equal-size, equal-depth BGR images.");
        const auto zone = checked_roi(roi, a.size());
        const auto table = srgb_table(a.depth());
        *output = a.depth() == CV_16U ? color_difference<uint16_t>(a(zone),b(zone),table) :
            color_difference<unsigned char>(a(zone),b(zone),table);
    });
}
