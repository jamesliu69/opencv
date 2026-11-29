#include "pixel_access.h"
#include "bridge_support.h"

namespace {
const cv::Mat& samples(const void* handle) {
    const auto& mat = vw::matrix(handle);
    if ((mat.depth() != CV_8U && mat.depth() != CV_16U) ||
        (mat.channels() != 1 && mat.channels() != 3))
        throw std::invalid_argument("Expected unsigned 8/16-bit mono or BGR image.");
    return mat;
}
}

int vp_image_retain(const void* handle, void** output) {
    return vw::guard([&] {
        if (!output) throw std::invalid_argument("Missing retained image output.");
        *output = nullptr;
        *output = new cv::Mat(samples(handle));
    });
}

int vp_read_pixel(const void* handle, int x, int y, int* depth, int* channels,
    uint16_t* b, uint16_t* g, uint16_t* r) {
    return vw::guard([&] {
        if (!depth || !channels || !b || !g || !r)
            throw std::invalid_argument("Missing pixel output.");
        const auto& mat = samples(handle);
        if (x < 0 || y < 0 || x >= mat.cols || y >= mat.rows)
            throw std::out_of_range("Pixel outside image.");
        const int n = mat.channels();
        const auto index = static_cast<size_t>(x) * n;
        if (mat.depth() == CV_8U) {
            const auto* p = mat.ptr<uint8_t>(y) + index;
            *b = p[0]; *g = n == 1 ? p[0] : p[1]; *r = n == 1 ? p[0] : p[2];
            *depth = 8;
        } else {
            const auto* p = mat.ptr<uint16_t>(y) + index;
            *b = p[0]; *g = n == 1 ? p[0] : p[1]; *r = n == 1 ? p[0] : p[2];
            *depth = 16;
        }
        *channels = n;
    });
}
