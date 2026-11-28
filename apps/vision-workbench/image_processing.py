"""工作台的串接式影像處理；每次回傳新像素，不改寫傳入影像。"""

import math

import cv2 as cv
import numpy as np


def _image(image):
    """限制處理器輸入為非空的 8 位元灰階或 BGR 影像。"""
    if (not isinstance(image, np.ndarray) or image.dtype != np.uint8
            or image.ndim not in (2, 3) or not image.size
            or (image.ndim == 3 and image.shape[2] != 3)):
        raise ValueError("請使用非空的 8 位元灰階或 BGR 影像。")
    return image


def _value(parameters, name, default, low, high, *, integer=False, odd=False):
    """解析表單數值並檢查有限值、整數與核心尺寸限制。"""
    raw = parameters.get(name, default)
    try:
        value = float(raw)
    except (TypeError, ValueError, OverflowError) as exc:
        raise ValueError(f"{name} 須為 {low} 到 {high} 之間的數值。") from exc
    if (isinstance(raw, (bool, np.bool_)) or not math.isfinite(value)
            or not low <= value <= high or (integer and not value.is_integer())
            or (odd and int(value) % 2 != 1)):
        suffix = "，且須為奇數" if odd else ""
        kind = "整數" if integer else "數值"
        raise ValueError(f"{name} 須為 {low} 到 {high} 之間的{kind}{suffix}。")
    return int(value) if integer else value


def grayscale(image):
    """將 BGR 轉為灰階；灰階輸入也會複製，供後續安全串接。"""
    image = _image(image)
    return cv.cvtColor(image, cv.COLOR_BGR2GRAY) if image.ndim == 3 else image.copy()


def process(image, operation, **parameters):
    """套用單一幾何、色調、濾波、二值化或形態學處理並驗證參數。"""
    image = _image(image)
    if operation == "crop":
        x = _value(parameters, "x", 0, 0, image.shape[1] - 1, integer=True)
        y = _value(parameters, "y", 0, 0, image.shape[0] - 1, integer=True)
        width = _value(parameters, "width", image.shape[1], 1, image.shape[1] - x, integer=True)
        height = _value(parameters, "height", image.shape[0], 1, image.shape[0] - y, integer=True)
        return image[y:y + height, x:x + width].copy()
    if operation == "resize":
        width = _value(parameters, "width", image.shape[1], 1, 16384, integer=True)
        height = _value(parameters, "height", image.shape[0], 1, 16384, integer=True)
        if width * height > 40_000_000:
            raise ValueError("縮放後不可超過 4,000 萬像素。")
        interpolation = cv.INTER_AREA if width < image.shape[1] and height < image.shape[0] else cv.INTER_LINEAR
        return cv.resize(image, (width, height), interpolation=interpolation)
    if operation in ("rotate_right", "rotate_left", "rotate_180"):
        rotation = {"rotate_right": cv.ROTATE_90_CLOCKWISE,
                    "rotate_left": cv.ROTATE_90_COUNTERCLOCKWISE,
                    "rotate_180": cv.ROTATE_180}[operation]
        return cv.rotate(image, rotation)
    if operation in ("flip_horizontal", "flip_vertical"):
        return cv.flip(image, 1 if operation == "flip_horizontal" else 0)
    if operation == "grayscale":
        return grayscale(image)
    if operation == "invert":
        return cv.bitwise_not(image)
    if operation == "adjust":
        brightness = _value(parameters, "brightness", 0, -255, 255)
        contrast = _value(parameters, "contrast", 1, 0, 5)
        return np.clip(image.astype(np.float32) * contrast + brightness, 0, 255).astype(np.uint8)
    if operation == "gamma":
        gamma = _value(parameters, "gamma", 1, 0.05, 10)
        lookup = np.round((np.arange(256, dtype=np.float64) / 255) ** (1 / gamma) * 255).astype(np.uint8)
        return cv.LUT(image, lookup)
    if operation in ("gaussian", "median"):
        kernel = _value(parameters, "kernel", 3, 3, 99, integer=True, odd=True)
        return cv.GaussianBlur(image, (kernel, kernel), 0) if operation == "gaussian" else cv.medianBlur(image, kernel)
    if operation == "canny":
        low = _value(parameters, "low", 100, 0, 255)
        high = _value(parameters, "high", 200, 0, 255)
        if low > high:
            raise ValueError("Canny 低門檻不可大於高門檻。")
        return cv.Canny(grayscale(image), low, high)
    if operation in ("threshold", "otsu", "adaptive"):
        gray = grayscale(image)
        if operation == "adaptive":
            block = _value(parameters, "block", 11, 3, 99, integer=True, odd=True)
            offset = _value(parameters, "offset", 2, -255, 255)
            return cv.adaptiveThreshold(gray, 255, cv.ADAPTIVE_THRESH_GAUSSIAN_C,
                                        cv.THRESH_BINARY, block, offset)
        value = _value(parameters, "threshold", 127, 0, 255) if operation == "threshold" else 0
        mode = cv.THRESH_BINARY | (cv.THRESH_OTSU if operation == "otsu" else 0)
        return cv.threshold(gray, value, 255, mode)[1]
    if operation in ("erode", "dilate", "open", "close"):
        kernel = _value(parameters, "kernel", 3, 1, 99, integer=True, odd=True)
        iterations = _value(parameters, "iterations", 1, 1, 20, integer=True)
        mode = {"erode": cv.MORPH_ERODE, "dilate": cv.MORPH_DILATE,
                "open": cv.MORPH_OPEN, "close": cv.MORPH_CLOSE}[operation]
        return cv.morphologyEx(image, mode, np.ones((kernel, kernel), np.uint8), iterations=iterations)
    raise ValueError(f"未知的影像處理：{operation}")


def histogram(image, mode="灰階"):
    """回傳每個亮度的像素數；RGB 模式依 R、G、B 順序排列。"""
    image = _image(image)
    if mode == "灰階":
        return {"Gray": np.histogram(grayscale(image), bins=256, range=(0, 256))[0]}
    if mode != "RGB":
        raise ValueError("直方圖模式須為灰階或 RGB。")
    color = cv.cvtColor(image, cv.COLOR_GRAY2BGR) if image.ndim == 2 else image
    # 整數分箱保留大量同值像素的精確數量，避免 float32 統計的精度限制。
    return {name: np.histogram(color[:, :, channel], bins=256, range=(0, 256))[0]
            for name, channel in (("R", 2), ("G", 1), ("B", 0))}


def histogram_image(counts):
    """將完整 0–255 直方圖繪成可供 Tk 顯示的 BGR 圖表。"""
    chart = np.full((160, 540, 3), 245, np.uint8)
    maximum = max(int(values.max()) for values in counts.values())
    colors = {"Gray": (65, 65, 65), "R": (45, 45, 210), "G": (60, 140, 45), "B": (210, 80, 45)}
    cv.line(chart, (28, 130), (538, 130), (120, 120, 120), 1)
    for index, (name, values) in enumerate(counts.items()):
        points = np.column_stack((28 + np.arange(256) * 2,
                                  130 - np.rint(values / max(1, maximum) * 108))).astype(np.int32)
        cv.polylines(chart, [points], False, colors[name], 1, cv.LINE_AA)
        cv.putText(chart, name, (35 + index * 65, 17), cv.FONT_HERSHEY_SIMPLEX, 0.4, colors[name], 1)
    cv.putText(chart, "0", (25, 150), cv.FONT_HERSHEY_SIMPLEX, 0.4, (65, 65, 65), 1)
    cv.putText(chart, "255", (510, 150), cv.FONT_HERSHEY_SIMPLEX, 0.4, (65, 65, 65), 1)
    return chart
