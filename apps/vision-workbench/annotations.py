"""影像標註資料、歷程及 PNG 像素渲染。"""

from dataclasses import dataclass
import os
from pathlib import Path

import cv2 as cv
import numpy as np


@dataclass(frozen=True)
class Annotation:
    """以原圖像素座標描述一個可重繪的標註。"""

    kind: str
    points: tuple
    color: tuple
    width: int
    fill: bool = False
    text: str = ""


class AnnotationDocument:
    """保留原圖與可復原的標註狀態。"""

    def __init__(self, image):
        """複製合法的 8 位元影像，作為所有標註重繪的來源。"""
        if not isinstance(image, np.ndarray) or image.size == 0 or image.dtype != np.uint8:
            raise ValueError("標註影像須為非空的 8 位元影像")
        if not (image.ndim == 2 or image.ndim == 3 and image.shape[2] in (1, 3, 4)):
            raise ValueError("標註影像須為灰階、BGR 或 BGRA 格式")
        self.original = image.copy()
        self._history = [()]
        self._index = 0

    @property
    def annotations(self):
        """回傳目前歷程狀態中的標註。"""
        return self._history[self._index]

    @property
    def can_undo(self):
        """指出目前狀態前是否有可復原的變更。"""
        return self._index > 0

    @property
    def can_redo(self):
        """指出目前狀態後是否有可重做的變更。"""
        return self._index + 1 < len(self._history)

    def add(self, annotation):
        """新增一個標註並移除目前狀態後方的重做歷程。"""
        annotation = _validated(annotation)
        self._history = self._history[:self._index + 1]
        self._history.append(self.annotations + (annotation,))
        self._index += 1

    def clear(self):
        """把目前標註清空成一個可復原的歷程狀態。"""
        if self.annotations:
            self._history = self._history[:self._index + 1]
            self._history.append(())
            self._index += 1

    def undo(self):
        """退回上一個標註狀態，沒有上一個狀態時回傳 False。"""
        if not self.can_undo:
            return False
        self._index -= 1
        return True

    def redo(self):
        """前進到下一個標註狀態，沒有下一個狀態時回傳 False。"""
        if not self.can_redo:
            return False
        self._index += 1
        return True

    def render(self):
        """從原圖重繪目前全部標註，不修改原始像素。"""
        image = self.original.copy()
        for annotation in self.annotations:
            draw_annotation(image, annotation)
        return image


def create_blank_image(width, height):
    """建立尺寸受限的黑色 BGR 影像。"""
    if (isinstance(width, bool) or isinstance(height, bool)
            or not isinstance(width, (int, np.integer))
            or not isinstance(height, (int, np.integer))
            or width <= 0 or height <= 0 or width * height > 40_000_000):
        raise ValueError("空白影像尺寸須為正整數，且總像素不可超過 4,000 萬")
    return np.zeros((int(height), int(width), 3), dtype=np.uint8)


def draw_annotation(image, annotation):
    """依標註型別在影像上繪製 OpenCV 圖形或 Pillow 文字。"""
    shape = _validated(annotation)
    points = shape.points
    color = shape.color
    thickness = -1 if shape.fill and shape.kind in ("rectangle", "ellipse", "polygon") else shape.width

    if shape.kind == "freehand":
        if len(points) == 1:
            cv.circle(image, points[0], max(1, (shape.width + 1) // 2), color, -1)
        else:
            cv.polylines(image, [np.asarray(points, dtype=np.int32)], False, color, shape.width)
    elif shape.kind in ("line", "arrow"):
        if shape.kind == "arrow":
            cv.arrowedLine(image, points[0], points[1], color, shape.width, tipLength=0.2)
        else:
            cv.line(image, points[0], points[1], color, shape.width)
    elif shape.kind == "rectangle":
        first, second = points
        cv.rectangle(image, first, second, color, thickness)
    elif shape.kind == "ellipse":
        first, second = points
        center = ((first[0] + second[0]) // 2, (first[1] + second[1]) // 2)
        axes = (max(1, abs(second[0] - first[0]) // 2),
                max(1, abs(second[1] - first[1]) // 2))
        cv.ellipse(image, center, axes, 0, 0, 360, color, thickness)
    elif shape.kind == "polygon":
        polygon = np.asarray(points, dtype=np.int32)
        if shape.fill:
            cv.fillPoly(image, [polygon], color)
        else:
            cv.polylines(image, [polygon], True, color, shape.width)
    elif shape.kind == "text":
        _draw_text(image, points[0], shape.text, color, max(8, shape.width * 8))
    return image


def _validated(annotation):
    """檢查標註形狀並複製座標與顏色，避免歷程保存可變資料。"""
    if not isinstance(annotation, Annotation):
        raise ValueError("標註資料格式錯誤")
    counts = {"freehand": (1, None), "line": (2, 2), "arrow": (2, 2),
              "rectangle": (2, 2), "ellipse": (2, 2), "polygon": (3, None), "text": (1, 1)}
    if not isinstance(annotation.kind, str) or annotation.kind not in counts:
        raise ValueError("不支援的標註工具")
    try:
        points = tuple(tuple(point) for point in annotation.points)
    except TypeError as exc:
        raise ValueError("標註座標格式錯誤") from exc
    minimum, maximum = counts[annotation.kind]
    if (len(points) < minimum or maximum is not None and len(points) > maximum
            or any(len(point) != 2 or any(
                isinstance(value, bool) or not isinstance(value, (int, np.integer))
                for value in point
            ) for point in points)):
        raise ValueError("標註座標數量或格式錯誤")
    if (isinstance(annotation.width, bool) or not isinstance(annotation.width, int)
            or not 1 <= annotation.width <= 100):
        raise ValueError("標註寬度須介於 1 到 100")
    try:
        color = tuple(annotation.color)
    except TypeError as exc:
        raise ValueError("標註顏色格式錯誤") from exc
    if (len(color) != 3 or any(isinstance(channel, bool)
                               or not isinstance(channel, (int, np.integer))
                               or not 0 <= channel <= 255 for channel in color)):
        raise ValueError("標註顏色須為 BGR 三通道整數")
    if annotation.kind == "text" and not isinstance(annotation.text, str):
        raise ValueError("文字標註內容格式錯誤")
    return Annotation(annotation.kind, points, color, annotation.width,
                      bool(annotation.fill), annotation.text)


def _draw_text(image, point, text, color, size):
    """使用系統中文字型繪製文字，並轉回原影像的通道順序。"""
    try:
        from PIL import Image, ImageDraw, ImageFont
    except ImportError as exc:
        raise ValueError("文字標註需要安裝 Pillow") from exc

    font = _load_font(ImageFont, size, text)
    if image.ndim == 2 or image.ndim == 3 and image.shape[2] == 1:
        source = image if image.ndim == 2 else image[:, :, 0]
        output = Image.fromarray(source.copy())
        fill = round(color[0] * 0.114 + color[1] * 0.587 + color[2] * 0.299)
        mode = "gray"
    elif image.shape[2] == 4:
        output = Image.fromarray(cv.cvtColor(image, cv.COLOR_BGRA2RGBA))
        fill = (*reversed(color), 255)
        mode = "bgra"
    else:
        output = Image.fromarray(cv.cvtColor(image, cv.COLOR_BGR2RGB))
        fill = tuple(reversed(color))
        mode = "bgr"
    ImageDraw.Draw(output).multiline_text(point, text, font=font, fill=fill)
    pixels = np.asarray(output)
    if mode == "gray":
        if image.ndim == 2:
            image[:] = pixels
        else:
            image[:, :, 0] = pixels
    elif mode == "bgra":
        image[:] = cv.cvtColor(pixels, cv.COLOR_RGBA2BGRA)
    else:
        image[:] = cv.cvtColor(pixels, cv.COLOR_RGB2BGR)


def _load_font(image_font, size, text):
    """依序使用 Windows 或 Linux 常見的繁體中文字型。"""
    windows = Path(os.environ.get("WINDIR", r"C:\Windows")) / "Fonts"
    candidates = (
        windows / "msjh.ttc", windows / "msjhbd.ttc", windows / "msyh.ttc",
        windows / "simsun.ttc", windows / "mingliu.ttc",
        Path("/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc"),
        Path("/usr/share/fonts/truetype/noto/NotoSansCJK-Regular.ttc"),
    )
    for path in candidates:
        if path.is_file():
            try:
                return image_font.truetype(str(path), size, index=0)
            except OSError:
                continue
    if any(ord(character) > 127 for character in text):
        raise ValueError("找不到支援中文字的系統字型，請安裝 Microsoft JhengHei 或 Noto Sans CJK")
    return image_font.load_default(size=size)
