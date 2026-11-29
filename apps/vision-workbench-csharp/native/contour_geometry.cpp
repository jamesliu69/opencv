#include "bridge_support.h"
#include <opencv2/geometry.hpp>
#include <algorithm>
#include <cmath>
#include <cstdint>
#include <iterator>
#include <limits>
#include <vector>

namespace
{
    /// 與 C# 入口共用頂點上限，避免不受限的橋接配置。
    constexpr int maximum_points = 1000000;
    /// Float32 可逐一精確表示的非負整數上界。
    constexpr int maximum_span = 1 << 24;

    /// 驗證交錯 Int32 座標，先用 Int64 核對跨度再移除共同偏移。
    std::vector<cv::Point> read_points(const int* xy, int xy_count, cv::Point& origin)
    {
        if (xy_count < 0 || xy_count % 2 != 0 || xy_count / 2 > maximum_points || (xy_count != 0 && !xy))
            throw std::invalid_argument("頂點須為不超過 1,000,000 點的交錯 Int32 座標。");
        origin = cv::Point();
        if (xy_count == 0)
            return {};
        int min_x = xy[0], max_x = xy[0], min_y = xy[1], max_y = xy[1];
        for (int index = 2; index < xy_count; index += 2)
        {
            min_x = std::min(min_x, xy[index]);
            max_x = std::max(max_x, xy[index]);
            min_y = std::min(min_y, xy[index + 1]);
            max_y = std::max(max_y, xy[index + 1]);
        }
        if (static_cast<int64_t>(max_x) - min_x > maximum_span || static_cast<int64_t>(max_y) - min_y > maximum_span)
            throw std::invalid_argument("每軸頂點跨度不可超過 16,777,216，以保留整數像素精度。");
        origin = cv::Point(min_x, min_y);
        std::vector<cv::Point> points;
        points.reserve(xy_count / 2);
        for (int index = 0; index < xy_count; index += 2)
            points.emplace_back(static_cast<int>(static_cast<int64_t>(xy[index]) - min_x),
                static_cast<int>(static_cast<int64_t>(xy[index + 1]) - min_y));
        return points;
    }

    /// 在運算前核對輸出容量與指標，失敗時不寫入呼叫端緩衝。
    void check_output(const void* output, int capacity, int required)
    {
        if (capacity < required || (required != 0 && !output))
            throw std::invalid_argument("幾何輸出緩衝容量不足。");
    }

    /// 將原始頂點加回共同 Int32 偏移，避免在加法過程溢位。
    template<typename Point>
    void write_points(const std::vector<Point>& points, cv::Point origin, int* output)
    {
        for (size_t index = 0; index < points.size(); ++index)
        {
            output[index * 2] = static_cast<int>(static_cast<int64_t>(points[index].x) + origin.x);
            output[index * 2 + 1] = static_cast<int>(static_cast<int64_t>(points[index].y) + origin.y);
        }
    }
}

/// 以相對 Float32 頂點近似開放或封閉輪廓，再回傳原始整數座標。
VW_API int vw_contour_approx(const int* xy, int xy_count, double epsilon, int closed,
    int* output, int capacity, int* count) noexcept
{
    return vw::guard([&]
    {
        if (!count || (closed != 0 && closed != 1) || !std::isfinite(epsilon) || epsilon < 0 || epsilon >= 1e30)
            throw std::invalid_argument("近似須指定開放或封閉，epsilon 須為 [0, 1e30) 的有限值。");
        *count = 0;
        cv::Point origin;
        const auto points = read_points(xy, xy_count, origin);
        check_output(output, capacity, xy_count);
        if (points.empty())
            return;
        // CV_32S 分支有先以 int 相乘的距離運算，使用精確整數相對 float 避免溢位。
        std::vector<cv::Point2f> curve(points.begin(), points.end()), polygon;
        cv::approxPolyDP(curve, polygon, epsilon, closed != 0);
        write_points(polygon, origin, output);
        *count = static_cast<int>(polygon.size());
    });
}

/// 以指定方向產生整數凸包頂點或仍對應原輸入的索引。
VW_API int vw_contour_hull(const int* xy, int xy_count, int clockwise, int indices,
    int* output, int capacity, int* count) noexcept
{
    return vw::guard([&]
    {
        if (!count || (clockwise != 0 && clockwise != 1) || (indices != 0 && indices != 1))
            throw std::invalid_argument("凸包須指定有效的方向及頂點或索引輸出模式。");
        *count = 0;
        cv::Point origin;
        const auto points = read_points(xy, xy_count, origin);
        check_output(output, capacity, indices ? xy_count / 2 : xy_count);
        if (points.empty())
            return;
        if (indices)
        {
            std::vector<int> hull;
            cv::convexHull(points, hull, clockwise != 0, false);
            std::copy(hull.begin(), hull.end(), output);
            *count = static_cast<int>(hull.size());
        }
        else
        {
            std::vector<cv::Point> hull;
            cv::convexHull(points, hull, clockwise != 0, true);
            write_points(hull, origin, output);
            *count = static_cast<int>(hull.size());
        }
    });
}

/// 在相對整數頂點計算最小面積矩形，以 double 加回絕對中心而保留原生邊長和角度。
VW_API int vw_contour_min_area_rect(const int* xy, int xy_count, double* output, int capacity) noexcept
{
    return vw::guard([&]
    {
        cv::Point origin;
        const auto points = read_points(xy, xy_count, origin);
        if (points.empty())
            throw std::invalid_argument("最小面積旋轉矩形至少需要一個頂點。");
        check_output(output, capacity, 5);
        const auto rectangle = cv::minAreaRect(points);
        output[0] = static_cast<double>(rectangle.center.x) + origin.x;
        output[1] = static_cast<double>(rectangle.center.y) + origin.y;
        output[2] = rectangle.size.width;
        output[3] = rectangle.size.height;
        output[4] = rectangle.angle;
    });
}

/// 用 4×2 Mat 接收零中心 cv::boxPoints，再以 double 加回絕對中心。
VW_API int vw_contour_box_points(double center_x, double center_y, double width, double height, double angle,
    double* output, int capacity) noexcept
{
    return vw::guard([&]
    {
        if (!std::isfinite(center_x) || !std::isfinite(center_y) || !std::isfinite(width) || !std::isfinite(height)
            || width < 0 || height < 0 || width > maximum_span * 2 || height > maximum_span * 2
            || !std::isfinite(angle) || std::abs(angle) > std::numeric_limits<float>::max())
            throw std::invalid_argument("旋轉矩形須有有限中心、0–33,554,432 的邊長及有限 Float32 角度。");
        check_output(output, capacity, 8);
        const cv::RotatedRect rectangle(cv::Point2f(), cv::Size2f(static_cast<float>(width), static_cast<float>(height)),
            static_cast<float>(angle));
        cv::Mat corners;
        cv::boxPoints(rectangle, corners);
        for (int index = 0; index < 4; ++index)
        {
            output[index * 2] = center_x + corners.at<float>(index, 0);
            output[index * 2 + 1] = center_y + corners.at<float>(index, 1);
        }
    });
}

/// 將以相對座標計算的 moments 平移回原圖，並同時保留平移不變的中心與正規化矩。
VW_API int vw_contour_moments(const int* xy, int xy_count,
    double* raw, int raw_capacity, double* central, int central_capacity,
    double* normalized, int normalized_capacity, double* hu, int hu_capacity) noexcept
{
    return vw::guard([&]
    {
        check_output(raw, raw_capacity, 10);
        check_output(central, central_capacity, 7);
        check_output(normalized, normalized_capacity, 7);
        check_output(hu, hu_capacity, 7);
        cv::Point origin;
        const auto points = read_points(xy, xy_count, origin);
        cv::Moments value;
        if (!points.empty())
            value = cv::moments(points);

        const double ox = origin.x, oy = origin.y;
        const double ox2 = ox * ox, oy2 = oy * oy;
        const double m00 = value.m00;
        const double m10 = value.m10 + ox * m00;
        const double m01 = value.m01 + oy * m00;
        const double m20 = value.m20 + 2 * ox * value.m10 + ox2 * m00;
        const double m11 = value.m11 + ox * value.m01 + oy * value.m10 + ox * oy * m00;
        const double m02 = value.m02 + 2 * oy * value.m01 + oy2 * m00;
        const double m30 = value.m30 + 3 * ox * value.m20 + 3 * ox2 * value.m10 + ox2 * ox * m00;
        const double m21 = value.m21 + oy * value.m20 + 2 * ox * value.m11 + 2 * ox * oy * value.m10
            + ox2 * value.m01 + ox2 * oy * m00;
        const double m12 = value.m12 + ox * value.m02 + 2 * oy * value.m11 + 2 * ox * oy * value.m01
            + oy2 * value.m10 + ox * oy2 * m00;
        const double m03 = value.m03 + 3 * oy * value.m02 + 3 * oy2 * value.m01 + oy2 * oy * m00;
        const double raw_values[10] = { m00, m10, m01, m20, m11, m02, m30, m21, m12, m03 };
        const double central_values[7] = {
            value.mu20, value.mu11, value.mu02, value.mu30, value.mu21, value.mu12, value.mu03
        };
        const double normalized_values[7] = {
            value.nu20, value.nu11, value.nu02, value.nu30, value.nu21, value.nu12, value.nu03
        };
        double hu_values[7]{};
        cv::HuMoments(value, hu_values);
        for (double sample : raw_values)
            if (!std::isfinite(sample)) throw std::overflow_error("輪廓原始矩超出有限數值範圍。");
        for (double sample : central_values)
            if (!std::isfinite(sample)) throw std::overflow_error("輪廓中心矩超出有限數值範圍。");
        for (double sample : normalized_values)
            if (!std::isfinite(sample)) throw std::overflow_error("輪廓正規化矩超出有限數值範圍。");
        for (double sample : hu_values)
            if (!std::isfinite(sample)) throw std::overflow_error("輪廓 Hu 矩超出有限數值範圍。");
        std::copy(std::begin(raw_values), std::end(raw_values), raw);
        std::copy(std::begin(central_values), std::end(central_values), central);
        std::copy(std::begin(normalized_values), std::end(normalized_values), normalized);
        std::copy(std::begin(hu_values), std::end(hu_values), hu);
    });
}

/// 以原生 fitLine 的四個 Float32 係數輸出單位方向與線上點。
VW_API int vw_contour_fit_line(const int* xy, int xy_count, int distance,
    double param, double reps, double aeps, double* output, int capacity) noexcept
{
    return vw::guard([&]
    {
        check_output(output, capacity, 4);
        if (distance == cv::DIST_C)
            throw std::invalid_argument("本版 OpenCV fitLine 不支援 DIST_C (3)。");
        if (distance != cv::DIST_L1 && distance != cv::DIST_L2 && distance != cv::DIST_L12
            && distance != cv::DIST_FAIR && distance != cv::DIST_WELSCH && distance != cv::DIST_HUBER)
            throw std::invalid_argument("fitLine 距離型別須為 L1、L2、L12、Fair、Welsch 或 Huber。");
        const double float_limit = std::numeric_limits<float>::max();
        if (!std::isfinite(param) || param < 0 || param > float_limit
            || !std::isfinite(reps) || reps < 0 || reps > float_limit
            || !std::isfinite(aeps) || aeps < 0 || aeps > float_limit)
            throw std::invalid_argument("fitLine 的 param、reps 及 aeps 須為可表示的有限非負數值。");
        cv::Point origin;
        const auto integer_points = read_points(xy, xy_count, origin);
        if (integer_points.empty())
            throw std::invalid_argument("fitLine 至少需要一個頂點。");
        std::vector<cv::Point2f> points;
        points.reserve(integer_points.size());
        for (const auto& point : integer_points)
            points.emplace_back(static_cast<float>(point.x), static_cast<float>(point.y));
        std::vector<float> line;
        cv::fitLine(points, line, distance, param, reps, aeps);
        if (line.size() != 4)
            throw std::runtime_error("OpenCV fitLine 未回傳四個平面直線係數。");
        const double values[4] = { line[0], line[1], static_cast<double>(line[2]) + origin.x,
            static_cast<double>(line[3]) + origin.y };
        for (double sample : values)
            if (!std::isfinite(sample)) throw std::overflow_error("fitLine 回傳非有限座標。");
        std::copy(std::begin(values), std::end(values), output);
    });
}

/// 以相對座標分別呼叫 OpenCV 三種橢圓擬合，中心再加回原圖偏移。
VW_API int vw_contour_fit_ellipse(const int* xy, int xy_count, int method, double* output, int capacity) noexcept
{
    return vw::guard([&]
    {
        check_output(output, capacity, 5);
        if (method < 0 || method > 2)
            throw std::invalid_argument("橢圓擬合方法須為 fitEllipse、fitEllipseAMS 或 fitEllipseDirect。");
        cv::Point origin;
        const auto points = read_points(xy, xy_count, origin);
        if (points.size() < 5)
            throw std::invalid_argument("橢圓擬合至少需要五個頂點。");
        const cv::RotatedRect ellipse = method == 0 ? cv::fitEllipse(points)
            : method == 1 ? cv::fitEllipseAMS(points) : cv::fitEllipseDirect(points);
        const double values[5] = { static_cast<double>(ellipse.center.x) + origin.x,
            static_cast<double>(ellipse.center.y) + origin.y, ellipse.size.width, ellipse.size.height, ellipse.angle };
        for (double sample : values)
            if (!std::isfinite(sample)) throw std::overflow_error("橢圓擬合回傳非有限參數。");
        if (ellipse.size.width < 0 || ellipse.size.height < 0)
            throw std::runtime_error("橢圓擬合回傳負邊長。");
        std::copy(std::begin(values), std::end(values), output);
    });
}
