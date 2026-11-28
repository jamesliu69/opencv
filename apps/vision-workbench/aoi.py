"""以整數平移補償及像素差異提供雙圖 AOI 檢查。"""

from dataclasses import dataclass
from math import isfinite
from numbers import Integral
from pathlib import Path

import cv2 as cv
import numpy as np

from image_io import write_csv


@dataclass(frozen=True)
class Region:
    """保存參考圖座標的差異外框與連通像素數。"""

    x: int
    y: int
    width: int
    height: int
    area: int


@dataclass(frozen=True)
class Comparison:
    """保存候選圖標註、參考到候選的整數位移、phase response 及區域。

    overlay 使用參考圖座標，無有效對應的邊界保留參考圖像素；response
    為裁到 0～1 的 phaseCorrelate 訊號強度，regions 為不可變 tuple。
    """

    overlay: np.ndarray
    shift: tuple[int, int]
    response: float
    regions: tuple[Region, ...]


def as_bgr(image: np.ndarray, name: str) -> np.ndarray:
    """驗證 uint8 灰階或 BGR 影像，灰階轉為三通道供差異與標註共用。"""
    if not isinstance(image, np.ndarray) or image.dtype != np.uint8:
        raise ValueError(f"{name} must be a uint8 grayscale or BGR image")
    if image.size == 0:
        raise ValueError(f"{name} must be a non-empty image")
    if image.ndim == 2:
        return cv.cvtColor(image, cv.COLOR_GRAY2BGR)
    if image.ndim == 3 and image.shape[2] == 3:
        return image
    raise ValueError(f"{name} must be a uint8 grayscale or BGR image")


@dataclass(frozen=True)
class TranslationAlignment:
    """保存配準後影像、有效區界線及參考圖到候選圖的位移。"""

    image: np.ndarray
    bounds: tuple[int, int, int, int]
    shift: tuple[int, int]
    response: float


def align_translation(reference: np.ndarray, candidate: np.ndarray) -> TranslationAlignment:
    """以相位相關估計整數平移，取得候選圖及相對參考圖的有效重疊。"""
    reference_bgr = as_bgr(reference, "reference")
    candidate_bgr = as_bgr(candidate, "candidate")
    height, width = reference_bgr.shape[:2]
    if candidate_bgr.shape[:2] != (height, width):
        raise ValueError("reference and candidate must have the same image size")
    if min(height, width) < 16:
        raise ValueError("images must be at least 16 pixels wide and high")

    reference_gray = cv.cvtColor(reference_bgr, cv.COLOR_BGR2GRAY)
    candidate_gray = cv.cvtColor(candidate_bgr, cv.COLOR_BGR2GRAY)
    if reference_gray.std() == 0 or candidate_gray.std() == 0:
        raise ValueError("alignment requires textured images; a constant image is unsupported")
    first = reference_gray.astype(np.float32)
    second = candidate_gray.astype(np.float32)
    first -= first.mean()
    second -= second.mean()
    shift, response = cv.phaseCorrelate(
        first, second, cv.createHanningWindow((width, height), cv.CV_32F)
    )
    if not all(isfinite(value) for value in (*shift, response)) or response < 0.5:
        raise ValueError("alignment confidence is too weak for a reliable translation")
    dx, dy = (round(value) for value in shift)
    if abs(dx) > width // 4 or abs(dy) > height // 4:
        raise ValueError(
            "alignment exceeds the supported translation range "
            "(one quarter of each dimension)"
        )

    left, top = max(0, -dx), max(0, -dy)
    right, bottom = min(width, width - dx), min(height, height - dy)
    reference_overlap = reference_gray[top:bottom, left:right]
    candidate_overlap = candidate_gray[top + dy:bottom + dy, left + dx:right + dx]
    if reference_overlap.std() == 0 or candidate_overlap.std() == 0:
        raise ValueError("alignment has no textured matching overlap")
    correlation = float(
        cv.matchTemplate(reference_overlap, candidate_overlap, cv.TM_CCOEFF_NORMED)[0, 0]
    )
    if not isfinite(correlation) or correlation < 0.8:
        raise ValueError("alignment is unsupported or has insufficient matching overlap")

    overlay = reference_bgr.copy()
    overlay[top:bottom, left:right] = candidate_bgr[
        top + dy:bottom + dy, left + dx:right + dx
    ]
    return TranslationAlignment(
        overlay, (left, top, right, bottom), (dx, dy), min(float(response), 1.0)
    )


def compare(
    reference: np.ndarray,
    candidate: np.ndarray,
    roi: tuple[int, int, int, int] | None,
    threshold: int,
    min_area: int,
) -> Comparison:
    """對齊雙圖後，列出 ROI 內任一通道差異大於 threshold 的連通區域。

    ROI 為參考圖原始座標的 x、y、width、height，必須完整位於圖內；
    檢測與紅色外框再裁到雙圖有效重疊區，area 使用實際連通像素數。
    phaseCorrelate 以全圖估位移，四捨五入到整數後直接取像素，保留原值。
    僅支援同尺寸且至少 16×16、有足夠紋理、同角度／比例／照明的圖片；
    各方向位移限該邊長四分之一，response 低於 0.5 或重疊相關性低於 0.8
    時拒絕配準。亞像素、旋轉、縮放與照明變化可能留下差異，未進行補償。
    """
    for value, name, lower, upper in (
        (threshold, "threshold", 0, 255),
        (min_area, "min_area", 1, None),
    ):
        if (
            isinstance(value, bool)
            or not isinstance(value, Integral)
            or value < lower
            or (upper is not None and value > upper)
        ):
            limit = f" through {upper}" if upper is not None else " or greater"
            raise ValueError(f"{name} must be an integer {lower}{limit}")

    reference_bgr = as_bgr(reference, "reference")
    candidate_bgr = as_bgr(candidate, "candidate")
    height, width = reference_bgr.shape[:2]
    if candidate_bgr.shape[:2] != (height, width):
        raise ValueError("reference and candidate must have the same image size")
    if min(height, width) < 16:
        raise ValueError("images must be at least 16 pixels wide and high")

    if roi is None:
        roi = (0, 0, width, height)
    if (
        not isinstance(roi, tuple)
        or len(roi) != 4
        or any(
            isinstance(value, bool) or not isinstance(value, Integral)
            for value in roi
        )
    ):
        raise ValueError("ROI must be an integer tuple (x, y, width, height)")
    rx, ry, rw, rh = map(int, roi)
    if rx < 0 or ry < 0 or rw <= 0 or rh <= 0 or rx + rw > width or ry + rh > height:
        raise ValueError(
            "ROI must have positive dimensions and fit inside the reference image"
        )

    alignment = align_translation(reference_bgr, candidate_bgr)
    overlay = alignment.image
    left, top, right, bottom = alignment.bounds
    left, top = max(left, rx), max(top, ry)
    right, bottom = min(right, rx + rw), min(bottom, ry + rh)
    if left >= right or top >= bottom:
        raise ValueError("ROI does not intersect the valid matching overlap")
    difference = cv.absdiff(
        reference_bgr[top:bottom, left:right],
        overlay[top:bottom, left:right],
    ).max(axis=2)
    _, _, stats, _ = cv.connectedComponentsWithStats(
        (difference > threshold).astype(np.uint8), connectivity=8
    )
    regions = []
    inspection_overlay = overlay[top:bottom, left:right]
    for x, y, w, h, area in stats[1:]:
        if area >= min_area:
            region = Region(int(left + x), int(top + y), int(w), int(h), int(area))
            regions.append(region)
            cv.rectangle(
                inspection_overlay,
                (int(x), int(y)),
                (int(x + w - 1), int(y + h - 1)),
                (0, 0, 255),
                1,
            )
    return Comparison(overlay, alignment.shift, alignment.response, tuple(regions))


def export_regions(destination: Path, result: Comparison) -> None:
    """經共用的安全檔案寫入流程，匯出參考座標的差異外框與像素面積。"""
    write_csv(
        destination,
        ("x", "y", "width", "height", "area"),
        (
            (region.x, region.y, region.width, region.height, region.area)
            for region in result.regions
        ),
    )
