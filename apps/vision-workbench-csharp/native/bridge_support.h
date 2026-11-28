#pragma once

#include <opencv2/core.hpp>
#include <opencv2/imgproc.hpp>
#include <stdexcept>
#include <string>
#include <utility>

#ifdef _WIN32
#define VW_API extern "C" __declspec(dllexport)
#else
#define VW_API extern "C" __attribute__((visibility("default")))
#endif

namespace vw
{
    /// 各執行緒分開保留最後一次橋接錯誤，直到下一次受保護呼叫。
    inline thread_local std::string last_error;

    /// 將 OpenCV 與 C++ 例外轉為狀態碼，避免例外跨過 P/Invoke 邊界。
    template <typename Function>
    int guard(Function&& function) noexcept
    {
        try
        {
            last_error.clear();
            std::forward<Function>(function)();
            return 0;
        }
        catch (const cv::Exception& error)
        {
            last_error = error.what();
        }
        catch (const std::exception& error)
        {
            last_error = error.what();
        }
        catch (...)
        {
            last_error = "未知的原生影像處理錯誤。";
        }
        return -1;
    }

    /// 取得非空的二維矩陣，供保留深度與通道的樣本存取。
    inline const cv::Mat& matrix(const void* pointer)
    {
        if (!pointer)
            throw std::invalid_argument("影像指標不可為空。 ");
        const auto& value = *static_cast<const cv::Mat*>(pointer);
        if (value.empty() || value.dims != 2)
            throw std::invalid_argument("請使用非空的二維影像。");
        return value;
    }

    /// 限定既有處理、Bitmap 及 AOI 入口使用 8 位元灰階或 BGR。
    inline const cv::Mat& image(const void* pointer)
    {
        const auto& value = matrix(pointer);
        if (value.depth() != CV_8U || (value.channels() != 1 && value.channels() != 3))
            throw std::invalid_argument("請使用非空的 8 位元灰階或 BGR 影像。 ");
        return value;
    }

    /// 將灰階轉為 BGR；BGR 輸入保留共用像素，修改前須自行複製。
    inline cv::Mat bgr(const cv::Mat& source)
    {
        if (source.channels() == 3)
            return source;
        cv::Mat result;
        cv::cvtColor(source, result, cv::COLOR_GRAY2BGR);
        return result;
    }

    /// 將 BGR 轉為灰階；灰階輸入保留共用像素，修改前須自行複製。
    inline cv::Mat gray(const cv::Mat& source)
    {
        if (source.channels() == 1)
            return source;
        cv::Mat result;
        cv::cvtColor(source, result, cv::COLOR_BGR2GRAY);
        return result;
    }
}
