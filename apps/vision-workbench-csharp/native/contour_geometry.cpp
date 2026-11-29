#include "bridge_support.h"
#include <opencv2/geometry.hpp>
#include <algorithm>
#include <cmath>
#include <cstdint>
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
