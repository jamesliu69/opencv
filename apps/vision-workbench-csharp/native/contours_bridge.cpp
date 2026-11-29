#include "bridge_support.h"
#include <opencv2/geometry.hpp>
#include <cstdint>
#include <limits>
#include <memory>
#include <vector>

namespace
{
    /// 保留 OpenCV 的點序與階層，由同一 DLL 配置及釋放，不向受控端暴露容器。
    struct ContourSet
    {
        std::vector<std::vector<cv::Point>> contours;
        std::vector<cv::Vec4i> hierarchy;
        cv::Point offset;
    };

    /// 使用固定整數與 double 傳遞階層、平移後外框及未平移的多邊形量測。
    struct ContourInfo
    {
        int next, previous, first_child, parent;
        int x, y, width, height;
        double area, perimeter;
    };

    /// 以工作台的圖幅限制控制掃描成本，並驗證擷取模式及標籤範圍。
    void check_input(const cv::Mat& source, int retrieval, int approximation, cv::Point offset, int link_runs)
    {
        if (retrieval < cv::RETR_EXTERNAL || retrieval > cv::RETR_FLOODFILL
            || approximation < cv::CHAIN_APPROX_NONE || approximation > cv::CHAIN_APPROX_TC89_KCOS
            || (link_runs != 0 && link_runs != 1))
            throw std::invalid_argument("輪廓擷取模式或近似方法不正確。");
        if (source.cols > 16384 || source.rows > 16384 || source.total() > 40000000)
            throw std::invalid_argument("輪廓輸入單邊不可超過 16384，且不可超過 4,000 萬像素。");
        if (link_runs)
        {
            if (source.type() != CV_8UC1 || retrieval != cv::RETR_CCOMP
                || approximation != cv::CHAIN_APPROX_SIMPLE || offset != cv::Point())
                throw std::invalid_argument("LinkRuns 只接受 8UC1、CComp、Simple 及零偏移。");
            return;
        }
        const bool labels = source.type() == CV_32SC1
            && (retrieval == cv::RETR_CCOMP || retrieval == cv::RETR_FLOODFILL);
        if (!labels && (source.type() != CV_8UC1 || retrieval == cv::RETR_FLOODFILL))
            throw std::invalid_argument("一般輪廓須使用 8UC1；CComp／FloodFill 可使用 32SC1 標籤圖。");
        if (labels)
        {
            // OpenCV 以最高兩位記錄掃描狀態；標籤值不可占用這兩位。
            double minimum, maximum;
            cv::minMaxLoc(source, &minimum, &maximum);
            if (minimum < 0 || maximum > 0x3fffffff)
                throw std::invalid_argument("輪廓標籤須介於 0 與 1073741823。");
        }
    }

    /// 核對結果控點與索引，讓讀取失敗回到共用錯誤通道。
    const ContourSet& contour_set(const void* pointer, int index)
    {
        if (!pointer)
            throw std::invalid_argument("輪廓結果指標不可為空。");
        const auto& value = *static_cast<const ContourSet*>(pointer);
        if (index < 0 || static_cast<size_t>(index) >= value.contours.size())
            throw std::invalid_argument("輪廓索引超出結果範圍。");
        return value;
    }
}

/// 擷取所有輪廓與階層；成功時轉移結果擁有權，失敗時由 RAII 釋放。
VW_API int vw_contours_find(const void* input, int retrieval, int approximation,
    int offset_x, int offset_y, int link_runs, void** output, int* count) noexcept
{
    return vw::guard([&]
    {
        if (!output || !count)
            throw std::invalid_argument("輪廓輸出參數不可為空。");
        *output = nullptr;
        *count = 0;
        const auto& source = vw::matrix(input);
        const cv::Point offset(offset_x, offset_y);
        check_input(source, retrieval, approximation, offset, link_runs);
        auto result = std::make_unique<ContourSet>();
        result->offset = offset;
        if (link_runs)
            cv::findContoursLinkRuns(source, result->contours, result->hierarchy);
        else
            cv::findContours(source, result->contours, result->hierarchy, retrieval, approximation);
        if (result->contours.size() != result->hierarchy.size())
            throw std::runtime_error("OpenCV 輪廓階層數量不符。");
        if (result->contours.size() > 10000)
            throw std::invalid_argument("每批最多 10,000 個輪廓；請縮小 ROI 或先去除雜點。");
        size_t total_points = 0;
        for (const auto& contour : result->contours)
        {
            if (contour.empty())
                throw std::runtime_error("OpenCV 輪廓點數不正確。");
            total_points += contour.size();
            if (total_points > 1000000)
                throw std::invalid_argument("每批最多 1,000,000 個輪廓頂點；請縮小 ROI 或改用 Simple 近似。");
            // 32SC1 的背景邊界可超出原圖，須以實際輪廓外框驗證偏移。
            const auto bounds = cv::boundingRect(contour);
            const auto left = static_cast<std::int64_t>(bounds.x) + offset.x;
            const auto top = static_cast<std::int64_t>(bounds.y) + offset.y;
            if (left < std::numeric_limits<int>::min() || top < std::numeric_limits<int>::min()
                || left + bounds.width > std::numeric_limits<int>::max()
                || top + bounds.height > std::numeric_limits<int>::max())
                throw std::invalid_argument("輪廓偏移超出整數座標或外框範圍。");
        }
        *count = static_cast<int>(result->contours.size());
        *output = result.release();
    });
}

/// 量測原座標的絕對多邊形面積與封閉周長，僅對輸出的外框加上偏移。
VW_API int vw_contour_info(const void* pointer, int index, ContourInfo* info, int* point_count) noexcept
{
    return vw::guard([&]
    {
        if (!info || !point_count)
            throw std::invalid_argument("輪廓資訊輸出參數不可為空。");
        const auto& result = contour_set(pointer, index);
        const auto& contour = result.contours[index];
        const auto& hierarchy = result.hierarchy[index];
        const auto bounds = cv::boundingRect(contour);
        *info = { hierarchy[0], hierarchy[1], hierarchy[2], hierarchy[3],
            bounds.x + result.offset.x, bounds.y + result.offset.y, bounds.width, bounds.height,
            cv::contourArea(contour, false), cv::arcLength(contour, true) };
        *point_count = static_cast<int>(contour.size());
    });
}

/// 依呼叫端容量複製交錯 x、y；保留 OpenCV 點序並安全加上已驗證偏移。
VW_API int vw_contour_copy_points(const void* pointer, int index, int* xy, int capacity) noexcept
{
    return vw::guard([&]
    {
        const auto& result = contour_set(pointer, index);
        const auto& contour = result.contours[index];
        if (!xy || capacity < 0 || static_cast<size_t>(capacity) < contour.size() * 2)
            throw std::invalid_argument("輪廓點輸出緩衝區不足。");
        for (size_t i = 0; i < contour.size(); ++i)
        {
            xy[i * 2] = contour[i].x + result.offset.x;
            xy[i * 2 + 1] = contour[i].y + result.offset.y;
        }
    });
}

/// 僅由結果擁有者呼叫，釋放點陣列與階層；空指標可安全略過。
VW_API void vw_contours_release(void* pointer) noexcept
{
    delete static_cast<ContourSet*>(pointer);
}
