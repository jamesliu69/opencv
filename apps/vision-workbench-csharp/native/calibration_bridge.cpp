#include "bridge_support.h"
#include <opencv2/calib.hpp>
#include <opencv2/geometry.hpp>
#include <opencv2/objdetect.hpp>
#include <algorithm>
#include <cmath>
#include <cstdint>
#include <limits>
#include <vector>

namespace
{
    /// 將每個 QR 的角點與原始位元組同步交給呼叫端；kind 1 表示補充說明。
    using QrReceiver = void (*)(int kind, const float* corners, const unsigned char* bytes, int length, void* state);

    /// 拒絕超出 OpenCV 棋盤偵測範圍的內角點欄列數。
    void check_board(int columns, int rows)
    {
        if (columns < 3 || columns > 100 || rows < 3 || rows > 100)
            throw std::invalid_argument("棋盤內角點欄、列數須為 3–100 的整數。 ");
    }

    /// 將 homography 兩欄的正交或等長關係展開為六個內參約束。
    cv::Vec<double, 6> constraint(const cv::Vec3d& a, const cv::Vec3d& b)
    {
        return { a[0] * b[0], a[0] * b[1] + a[1] * b[0], a[1] * b[1],
            a[2] * b[0] + a[0] * b[2], a[2] * b[1] + a[1] * b[2], a[2] * b[2] };
    }

    /// 拒絕近重複照片及缺少獨立內參約束的平面視角，與 Python 核心使用相同門檻。
    void check_views(const std::vector<std::vector<cv::Point2f>>& points, int columns, int rows, cv::Size size)
    {
        std::vector<cv::Point2f> grid;
        for (int y = 0; y < rows; ++y)
            for (int x = 0; x < columns; ++x)
                grid.emplace_back(static_cast<float>(x), static_cast<float>(y));
        cv::Mat constraints(static_cast<int>(points.size()) * 2, 6, CV_64F);
        for (size_t view = 0; view < points.size(); ++view)
        {
            const auto& current = points[view];
            for (size_t previous = 0; previous < view; ++previous)
            {
                double direct = 0, reverse = 0;
                for (size_t i = 0; i < current.size(); ++i)
                {
                    cv::Point2d a = cv::Point2d(current[i]) - cv::Point2d(points[previous][i]);
                    cv::Point2d b = cv::Point2d(current[i]) - cv::Point2d(points[previous][current.size() - 1 - i]);
                    direct += a.dot(a);
                    reverse += b.dot(b);
                }
                if (std::sqrt(std::min(direct, reverse) / current.size()) < 1.0)
                    throw std::invalid_argument("照片包含重複或幾乎相同的棋盤視角，請移除後重新校正。 ");
            }
            std::vector<cv::Point2d> normalized;
            for (const auto& p : current)
                normalized.emplace_back((p.x - size.width / 2.0) / std::max(size.width, size.height),
                    (p.y - size.height / 2.0) / std::max(size.width, size.height));
            cv::Mat homography = cv::findHomography(grid, normalized, 0);
            if (homography.empty() || !cv::checkRange(homography))
                throw std::invalid_argument("棋盤角點退化，無法計算校正視角。 ");
            cv::Vec3d first(homography.at<double>(0, 0), homography.at<double>(1, 0), homography.at<double>(2, 0));
            cv::Vec3d second(homography.at<double>(0, 1), homography.at<double>(1, 1), homography.at<double>(2, 1));
            cv::Vec<double, 6> equations[] = { constraint(first, second), constraint(first, first) - constraint(second, second) };
            for (int row = 0; row < 2; ++row)
            {
                double length = cv::norm(equations[row]);
                if (!std::isfinite(length) || length == 0)
                    throw std::invalid_argument("棋盤角點退化，無法計算校正視角。 ");
                for (int i = 0; i < 6; ++i)
                    constraints.at<double>(static_cast<int>(view) * 2 + row, i) = equations[row][i] / length;
            }
        }
        cv::Mat singular;
        cv::SVD::compute(constraints, singular);
        if (singular.at<double>(4) < singular.at<double>(0) * 1e-4)
            throw std::invalid_argument("棋盤視角退化，請加入不同傾角與距離的照片。 ");
    }

    /// 驗證一般零偏斜針孔相機矩陣與 OpenCV 支援的畸變向量。
    void check_parameters(const double* matrix, int matrix_count, const double* distortion, int distortion_count)
    {
        if (!matrix || matrix_count != 9 || !distortion ||
            (distortion_count != 4 && distortion_count != 5 && distortion_count != 8 && distortion_count != 12 && distortion_count != 14))
            throw std::invalid_argument("相機矩陣或畸變係數長度不符。 ");
        if (!std::all_of(matrix, matrix + 9, [](double v) { return std::isfinite(v); }) ||
            !std::all_of(distortion, distortion + distortion_count, [](double v) { return std::isfinite(v); }) ||
            matrix[0] <= 0 || matrix[4] <= 0 || matrix[1] != 0 || matrix[3] != 0 ||
            std::abs(matrix[6]) > 1e-12 || std::abs(matrix[7]) > 1e-12 || std::abs(matrix[8] - 1) > 1e-12)
            throw std::invalid_argument("相機參數須為有限數值且符合零偏斜針孔模型。 ");
    }
}

/// 偵測所有 QR 框，再解碼原始 bytes；解碼失敗仍逐框回傳角點。
VW_API int vw_qr_scan(const void* input, QrReceiver receiver, void* state)
{
    return vw::guard([&]
    {
        if (!receiver)
            throw std::invalid_argument("QR 接收函式不可為空。 ");
        const auto& source = vw::image(input);
        cv::QRCodeDetector detector;
        cv::Mat points;
        bool multiple = detector.detectMulti(source, points);
        if (!multiple && !detector.detect(source, points))
            return;
        std::vector<std::string> decoded;
        try
        {
            if (multiple)
                detector.decodeMulti(source, points, decoded);
            else
                decoded.push_back(detector.decode(source, points));
        }
        catch (const cv::Exception& error)
        {
            std::string note = std::string("QR 解碼失敗：") + error.what();
            receiver(1, nullptr, reinterpret_cast<const unsigned char*>(note.data()), static_cast<int>(note.size()), state);
        }
        if (points.type() != CV_32FC2 || points.total() % 4 != 0)
            throw std::runtime_error("QR 偵測器傳回不合法的角點格式。 ");
        cv::Mat flat = points.reshape(2, 1);
        const auto* corners = flat.ptr<cv::Point2f>();
        for (size_t i = 0; i < flat.total() / 4; ++i)
        {
            const std::string text = i < decoded.size() ? decoded[i] : std::string();
            if (text.size() > static_cast<size_t>(std::numeric_limits<int>::max()))
                throw std::runtime_error("QR 文字超出可處理範圍。 ");
            float xy[8];
            for (int p = 0; p < 4; ++p)
            {
                xy[p * 2] = corners[i * 4 + p].x;
                xy[p * 2 + 1] = corners[i * 4 + p].y;
            }
            receiver(0, xy, reinterpret_cast<const unsigned char*>(text.data()), static_cast<int>(text.size()), state);
        }
    });
}

/// 偵測並細化完整棋盤內角點；找不到時成功回傳 found 0。
VW_API int vw_calibration_detect(const void* input, int columns, int rows, float* xy, int capacity, int* found)
{
    return vw::guard([&]
    {
        check_board(columns, rows);
        if (!xy || capacity < columns * rows * 2 || !found)
            throw std::invalid_argument("棋盤角點輸出緩衝區不足。 ");
        *found = 0;
        cv::Mat gray = vw::gray(vw::image(input));
        std::vector<cv::Point2f> corners;
        if (!cv::findChessboardCorners(gray, cv::Size(columns, rows), corners,
            cv::CALIB_CB_ADAPTIVE_THRESH | cv::CALIB_CB_NORMALIZE_IMAGE))
            return;
        cv::cornerSubPix(gray, corners, cv::Size(5, 5), cv::Size(-1, -1),
            cv::TermCriteria(cv::TermCriteria::EPS | cv::TermCriteria::COUNT, 40, 0.001));
        for (size_t i = 0; i < corners.size(); ++i)
        {
            xy[i * 2] = corners[i].x;
            xy[i * 2 + 1] = corners[i].y;
        }
        *found = 1;
    });
}

/// 在來源副本繪製已確認的棋盤角點，輸出獨立的影像 handle。
VW_API int vw_calibration_draw(const void* input, int columns, int rows, const float* xy, int count, void** output)
{
    return vw::guard([&]
    {
        check_board(columns, rows);
        if (!output || (count != 0 && (!xy || count != columns * rows * 2)))
            throw std::invalid_argument("棋盤角點數量或輸出指標不符。 ");
        *output = nullptr;
        cv::Mat result = vw::bgr(vw::image(input)).clone();
        if (count)
        {
            std::vector<cv::Point2f> points;
            for (int i = 0; i < count; i += 2)
            {
                if (!std::isfinite(xy[i]) || !std::isfinite(xy[i + 1]) || xy[i] < 0 || xy[i + 1] < 0 || xy[i] >= result.cols || xy[i + 1] >= result.rows)
                    throw std::invalid_argument("棋盤角點超出影像範圍。 ");
                points.emplace_back(xy[i], xy[i + 1]);
            }
            cv::drawChessboardCorners(result, cv::Size(columns, rows), points, true);
        }
        *output = new cv::Mat(std::move(result));
    });
}

/// 由至少五個有效視角計算相機矩陣、畸變係數及整體與逐張重投影 RMS。
VW_API int vw_calibration_solve(const float* xy, int xy_count, int views, int columns, int rows, int width, int height,
    double square, double* matrix, int matrix_count, double* distortion, int distortion_capacity,
    int* distortion_count, double* rms, double* errors, int errors_count)
{
    return vw::guard([&]
    {
        check_board(columns, rows);
        if (views < 5)
            throw std::invalid_argument("至少需要 5 張可用且不同視角的棋盤照片；建議拍攝 10–20 張。 ");
        if (!xy || static_cast<int64_t>(views) * columns * rows * 2 != xy_count || width <= 0 || height <= 0 ||
            !matrix || matrix_count != 9 || !distortion || distortion_capacity < 5 || !distortion_count || !rms || !errors || errors_count != views)
            throw std::invalid_argument("校正輸入或輸出資料的數量不符。 ");
        if (!std::isfinite(square) || square <= 0)
            throw std::invalid_argument("棋盤格長須為有限的正數。 ");
        int count = columns * rows;
        std::vector<std::vector<cv::Point2f>> points(views);
        for (int view = 0; view < views; ++view)
            for (int point = 0; point < count; ++point)
            {
                size_t offset = (static_cast<size_t>(view) * count + point) * 2;
                float x = xy[offset], y = xy[offset + 1];
                if (!std::isfinite(x) || !std::isfinite(y) || x < 0 || y < 0 || x >= width || y >= height)
                    throw std::invalid_argument("棋盤角點超出影像範圍。 ");
                points[view].emplace_back(x, y);
            }
        check_views(points, columns, rows, cv::Size(width, height));
        std::vector<cv::Point3f> grid;
        for (int y = 0; y < rows; ++y)
            for (int x = 0; x < columns; ++x)
            {
                float gx = static_cast<float>(x * square), gy = static_cast<float>(y * square);
                if (!std::isfinite(gx) || !std::isfinite(gy) || (x == 1 && gx <= 0))
                    throw std::invalid_argument("棋盤格長超出可計算範圍。 ");
                grid.emplace_back(gx, gy, 0.0f);
            }
        std::vector<std::vector<cv::Point3f>> objects(views, grid);
        cv::Mat camera, coefficients;
        std::vector<cv::Mat> rotations, translations;
        double result_rms = cv::calibrateCamera(objects, points, cv::Size(width, height), camera, coefficients, rotations, translations);
        if (!std::isfinite(result_rms) || coefficients.total() != 5)
            throw std::runtime_error("校正未得到有效的針孔模型或重投影誤差。 ");
        check_parameters(camera.ptr<double>(), 9, coefficients.ptr<double>(), 5);
        for (int view = 0; view < views; ++view)
        {
            std::vector<cv::Point2f> projected;
            cv::projectPoints(grid, rotations[view], translations[view], camera, coefficients, projected);
            double squared = 0;
            for (int point = 0; point < count; ++point)
            {
                cv::Point2d delta = cv::Point2d(projected[point]) - cv::Point2d(points[view][point]);
                squared += delta.dot(delta);
            }
            errors[view] = std::sqrt(squared / count);
            if (!std::isfinite(errors[view]))
                throw std::runtime_error("校正未得到有限的逐張重投影誤差。 ");
        }
        std::copy(camera.ptr<double>(), camera.ptr<double>() + 9, matrix);
        std::copy(coefficients.ptr<double>(), coefficients.ptr<double>() + 5, distortion);
        *distortion_count = 5;
        *rms = result_rms;
    });
}

/// 以原相機矩陣去畸變並保留尺寸，拒絕對不同解析度誤用相機參數。
VW_API int vw_calibration_undistort(const void* input, int width, int height, const double* matrix, int matrix_count,
    const double* distortion, int distortion_count, void** output)
{
    return vw::guard([&]
    {
        check_parameters(matrix, matrix_count, distortion, distortion_count);
        if (!output)
            throw std::invalid_argument("輸出影像指標不可為空。 ");
        *output = nullptr;
        const auto& source = vw::image(input);
        if (source.cols != width || source.rows != height)
            throw std::invalid_argument("待校正影像須與參數解析度相同。 ");
        cv::Mat result;
        cv::undistort(source, result, cv::Mat(3, 3, CV_64F, const_cast<double*>(matrix)),
            cv::Mat(1, distortion_count, CV_64F, const_cast<double*>(distortion)));
        *output = new cv::Mat(std::move(result));
    });
}
