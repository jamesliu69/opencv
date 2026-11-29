#include "inspector.h"
#include <algorithm>
#include <cstdint>
#include <iostream>
#include <memory>
#include <random>
#include <stdexcept>
#include <vector>

namespace {
using Image = std::unique_ptr<void, decltype(&vp_image_release)>;
using Result = std::unique_ptr<void, decltype(&vp_result_release)>;
void expect(bool condition, const char* message) {
    if (!condition) throw std::runtime_error(message);
}
void check(int status) {
    if (status != 0) throw std::runtime_error(vp_error());
}
Image raw(const std::vector<unsigned char>& data, int w, int h, int stride, int format) {
    void* handle = nullptr;
    check(vp_samples(data.data(), static_cast<int>(data.size()), w, h, stride, format, &handle));
    return Image(handle, vp_image_release);
}
Result inspect(const Image& candidate, const Image* reference, const VpOptions& p, const VpRect* roi = nullptr, bool render = false) {
    void* handle = nullptr;
    check(vp_inspect(candidate.get(), reference ? reference->get() : nullptr, &p, roi, render ? 1 : 0, &handle));
    return Result(handle, vp_result_release);
}
std::vector<VpFinding> findings(const Result& result, bool expected_pass) {
    int passed = -1, count = -1;
    check(vp_result_info(result.get(), &passed, &count));
    expect(passed == (expected_pass ? 1 : 0), "Incorrect pass decision");
    std::vector<VpFinding> items(count);
    check(vp_result_findings(result.get(), items.data(), count));
    return items;
}
void rejects(const Image& candidate, const Image* reference, const VpOptions& p, const VpRect* roi = nullptr) {
    void* handle = nullptr;
    expect(vp_inspect(candidate.get(), reference ? reference->get() : nullptr, &p, roi, 0, &handle) != 0 && !handle,
        "Invalid inspection unexpectedly succeeded");
}

void mono16() {
    // Odd stride, values differ by 1 inside the same 8-bit preview bucket.
    auto image = raw({0x00, 0x80, 0x01, 0x80, 0xff, 0, 0, 0, 0}, 2, 2, 5, 1);
    int w, h, depth, channels, stride;
    check(vp_image_info(image.get(), &w, &h, &depth, &channels, &stride));
    expect(w == 2 && h == 2 && depth == 16 && channels == 1 && stride == 4, "Wrong Mono16 metadata");
    expect(vp_image_info(image.get(), &w, &h, &depth, &channels, nullptr) != 0, "Null stride output accepted");
    VpOptions p{0,32768,1,1,1,1,0,0,3};
    auto result = inspect(image, nullptr, p, nullptr, true);
    auto items = findings(result, true);
    expect(items.size() == 1 && items[0].x == 1 && items[0].y == 0 && items[0].area == 1, "Mono16 raw threshold lost precision");
    void* overlay = nullptr;
    check(vp_result_overlay(result.get(), &overlay));
    Image bitmap(overlay, vp_image_release);
    check(vp_image_info(bitmap.get(), &w, &h, &depth, &channels, &stride));
    expect(depth == 8 && channels == 3 && stride == w * 3, "Wrong overlay metadata");
    p.threshold = 65536;
    rejects(image, nullptr, p);
    p.kind = 1; p.threshold = 0; p.max_item_area = 1;
    expect(findings(inspect(image, nullptr, p), false).at(0).area == 2, "Dark segmentation or area gate failed");
}
void color() {
    const std::vector<unsigned char> bgr{10,20,30, 40,50,60, 0,0};
    auto a = raw(bgr, 2, 1, 8, 2);
    auto rgb = raw({30,20,10,60,50,40}, 2, 1, 6, 3);
    auto bgra = raw({10,20,30,0,40,50,60,255}, 2, 1, 8, 4);
    std::vector<unsigned char> bytes(8, 0);
    for (const auto* image : {&a, &rgb, &bgra}) {
        int w, h, depth, channels, stride;
        check(vp_image_info(image->get(), &w, &h, &depth, &channels, &stride));
        expect(w == 2 && h == 1 && depth == 8 && channels == 3 && stride == 6, "Wrong normalized color metadata");
        check(vp_preview(image->get(), bytes.data(), static_cast<int>(bytes.size()), 8));
        expect(bytes == bgr, "Color layout incorrect");
    }
    auto changed = raw({10,20,30,40,50,61}, 2, 1, 6, 2);
    VpOptions p{2,0,1,0,0,-1,0,0,3};
    expect(findings(inspect(a, &rgb, p), true).empty(), "Identical RGB/BGR golden mismatch");
    expect(findings(inspect(changed, &a, p), false).at(0).area == 1, "Color difference missed");
    auto mono = raw({10,40}, 2, 1, 2, 0);
    rejects(mono, &a, p);
    rejects(a, nullptr, p);
    VpRect outside{1,0,2,1};
    rejects(a, &rgb, p, &outside);
    void* output = nullptr;
    expect(vp_samples(bgr.data(), 5, 2, 1, 6, 2, &output) != 0 && !output, "Short buffer accepted");
    expect(vp_open(bgr.data(), static_cast<int>(bgr.size()), &output) != 0 && !output, "Invalid encoding accepted");
}
void encoded() {
    // PGM stores 16-bit unsigned samples in big-endian order.
    const std::vector<unsigned char> bytes{'P','5','\n','2',' ','1','\n','6','5','5','3','5','\n',
        0x80, 0x00, 0x80, 0x01};
    void* handle = nullptr;
    check(vp_open(bytes.data(), static_cast<int>(bytes.size()), &handle));
    Image image(handle, vp_image_release);
    int w, h, depth, channels, stride;
    check(vp_image_info(image.get(), &w, &h, &depth, &channels, &stride));
    expect(w == 2 && h == 1 && depth == 16 && channels == 1 && stride == 4, "Encoded 16-bit data lost metadata");
    VpOptions p{0,32768,1,1,1,1,0,0,3};
    const auto items = findings(inspect(image, nullptr, p), true);
    expect(items.size() == 1 && items[0].x == 1 && items[0].area == 1, "Encoded sample precision lost");
    std::vector<unsigned char> preview(6);
    check(vp_preview(image.get(), preview.data(), static_cast<int>(preview.size()), 6));
    expect(std::all_of(preview.begin(), preview.end(), [](unsigned char value) { return value == 128; }),
        "16-bit preview scaling incorrect");
}
void translated() {
    constexpr int n = 64, dx = 4, dy = -3;
    std::vector<unsigned char> reference(n*n), candidate(n*n);
    std::mt19937 random(42);
    for (auto& value : reference) value = static_cast<unsigned char>(random() % 200 + 20);
    for (int y = 0; y < n; ++y) for (int x = 0; x < n; ++x)
        if (x+dx >= 0 && x+dx < n && y+dy >= 0 && y+dy < n)
            candidate[(y+dy)*n+x+dx] = reference[y*n+x];
    auto a = raw(reference, n, n, n, 0);
    auto b = raw(candidate, n, n, n, 0);
    VpOptions p{2,0,1,0,0,-1,1,0,3};
    VpRect interior{8,8,48,48};
    expect(findings(inspect(b, &a, p, &interior), true).empty(), "Translated matching ROI failed");
    rejects(b, &a, p); // whole frame has invalid coverage
    VpRect border{0,0,12,12};
    rejects(b, &a, p, &border);
    candidate[(22+dy)*n+20+dx] ^= 0xff;
    auto changed = raw(candidate, n, n, n, 0);
    auto items = findings(inspect(changed, &a, p, &interior), false);
    expect(items.size() == 1 && items[0].x == 20 && items[0].y == 22 && items[0].area == 1,
        "Translation finding coordinate or sample incorrect");
    auto blank = raw(std::vector<unsigned char>(n*n), n, n, n, 0);
    rejects(blank, &a, p, &interior);
}
void morphology() {
    std::vector<unsigned char> pixels(9*9, 0);
    pixels[4*9+4] = 255;
    auto image = raw(pixels, 9, 9, 9, 0);
    VpOptions p{0,127,1,0,0,-1,0,1,3};
    expect(findings(inspect(image, nullptr, p), true).empty(), "Opening failed to remove isolated pixel");
    p.morphology = 0;
    expect(findings(inspect(image, nullptr, p), false).at(0).area == 1, "Unfiltered pixel missing");
}
}
int main() {
    try {
        expect(vp_abi_version() == 2, "Unexpected ABI");
        mono16(); color(); encoded(); translated(); morphology();
        std::cout << "Native AOI checks passed\n";
        return 0;
    } catch (const std::exception& error) {
        std::cerr << error.what() << '\n';
        return 1;
    }
}
