"""共用 AOI 檢測配方、缺陷比對與原圖座標量測。"""

from dataclasses import asdict, dataclass
import json
from math import atan2, degrees, hypot, isfinite
from pathlib import Path

import cv2 as cv
import numpy as np

from aoi import align_translation, as_bgr
from image_io import write_csv, write_text


@dataclass(frozen=True)
class InspectionRecipe:
    """描述待測區、分割和判定規則。rois 為空時檢測能配準的全圖範圍。"""

    mode: str = "difference"
    rois: tuple[tuple[int, int, int, int], ...] = ()
    threshold: int = 30
    min_area: int = 20
    min_count: int = 0
    max_count: int | None = 0
    max_item_area: int | None = None
    pixels_per_mm: float | None = None
    morphology: str = "none"
    kernel_size: int = 3
    alignment: str = "translation"

    def __post_init__(self):
        """拒絕不完整的設定、非法座標及前後矛盾的允收區間。"""
        if self.mode not in ("difference", "bright", "dark"):
            raise ValueError("配方檢測模式無效。")
        if self.alignment not in ("translation", "rigid", "none"):
            raise ValueError("配方對齊設定無效。")
        if self.morphology not in ("none", "open", "close"):
            raise ValueError("配方形態學設定無效。")
        for text, value, minimum, maximum in (
            ("分割門檻", self.threshold, 0, 255),
            ("最小區域面積", self.min_area, 1, None),
            ("最少允收件數", self.min_count, 0, None),
            ("運算核大小", self.kernel_size, 3, 31),
        ):
            _check_integer(text, value, minimum, maximum)
        if self.kernel_size % 2 == 0:
            raise ValueError("運算核須為 3 至 31 的奇數。")
        if self.max_count is not None:
            _check_integer("最多允收件數", self.max_count, self.min_count)
        if self.max_item_area is not None:
            _check_integer("單件允收面積上限", self.max_item_area, self.min_area)
        check_scale(self.pixels_per_mm)
        if not isinstance(self.rois, tuple):
            raise ValueError("配方檢區須為有序的矩形。")
        for roi in self.rois:
            if not isinstance(roi, tuple) or len(roi) != 4:
                raise ValueError("檢區須包含 X、Y、寬、高。")
            for label, value, minimum in zip(("X", "Y", "寬", "高"), roi, (0, 0, 1, 1)):
                _check_integer(f"檢區{label}", value, minimum)
        for index, zone in enumerate(self.rois):
            if any(zones_overlap(zone, other) for other in self.rois[:index]):
                raise ValueError("檢區彼此重疊，請移除重疊範圍以避免重複計數。")


@dataclass(frozen=True)
class Finding:
    """保存檢區序號、原圖外框與真實連通像素數，按可選比例換算尺寸。"""

    roi: int
    x: int
    y: int
    width: int
    height: int
    area: int
    pixels_per_mm: float | None

    @property
    def width_mm(self):
        """回傳外框寬度的毫米值。"""
        return self.width / self.pixels_per_mm if self.pixels_per_mm else None

    @property
    def height_mm(self):
        """回傳外框高度的毫米值。"""
        return self.height / self.pixels_per_mm if self.pixels_per_mm else None

    @property
    def area_mm2(self):
        """回傳連通區面積的平方毫米值。"""
        return self.area / self.pixels_per_mm**2 if self.pixels_per_mm else None


@dataclass(frozen=True)
class InspectionResult:
    """保存同一組配方的標記影像、獨立檢區結果與合格判定。"""

    overlay: np.ndarray
    passed: bool
    items: tuple[Finding, ...]
    note: str


def _check_integer(name, value, minimum, maximum=None):
    """拒絕會讓配方欄位隱式截斷的型別與不支援的整數值。"""
    if type(value) is not int or value < minimum or (maximum is not None and value > maximum):
        limit = f"{minimum} 至 {maximum}" if maximum is not None else f"至少 {minimum}"
        raise ValueError(f"{name}須為{limit}的整數。")


def zones_overlap(first, second):
    """判斷兩個檢區是否共享像素，邊線相接不構成重疊。"""
    x, y, w, h = first
    a, b, c, d = second
    return max(x, a) < min(x + w, a + c) and max(y, b) < min(y + h, b + d)


def check_scale(value):
    """允許留空或設定有限、正值的 px/mm，保留合理浮點換算範圍。"""
    if value is not None and (
        type(value) not in (float, int) or not 1e-9 <= value <= 1e9
    ):
        raise ValueError("比例須為 10⁻⁹ 至 10⁹ 之間的 px/mm 數值。")


def ruler_length(first, last, pixels_per_mm=None):
    """量測兩點間原圖直線距離，設定比例時同時回傳毫米值。"""
    check_scale(pixels_per_mm)
    pixels = hypot(last[0] - first[0], last[1] - first[1])
    return pixels, pixels / pixels_per_mm if pixels_per_mm else None


def _rigid_alignment(reference, candidate):
    """補償小角度剛體變換，檢查配準強度及插值有效重疊。"""
    height, width = reference.shape[:2]
    first = cv.cvtColor(reference, cv.COLOR_BGR2GRAY)
    second = cv.cvtColor(candidate, cv.COLOR_BGR2GRAY)
    if min(width, height) < 16 or first.std() == 0 or second.std() == 0:
        raise ValueError("旋轉配準需要至少 16×16 且具有紋理的圖片。")
    shape = (width, height)
    criteria = (cv.TERM_CRITERIA_EPS | cv.TERM_CRITERIA_COUNT, 150, 1e-5)
    guess = np.eye(2, 3, dtype=np.float32)
    try:
        confidence, matrix = cv.findTransformECC(first, second, guess, cv.MOTION_EUCLIDEAN, criteria)
    except cv.error as error:
        raise ValueError("旋轉配準無法收斂，請檢查基準圖與視角。") from error
    if not isfinite(confidence) or confidence < 0.8 or not np.isfinite(matrix).all():
        raise ValueError("旋轉配準相似度不足。")
    angle = degrees(atan2(matrix[1, 0], matrix[0, 0]))
    center = np.array([width / 2, height / 2])
    dx, dy = matrix[:, :2] @ center + matrix[:, 2] - center
    if abs(angle) > 10 or abs(dx) > width / 4 or abs(dy) > height / 4:
        raise ValueError("旋轉配準超出 10° 或單軸四分之一圖幅。")
    flags = cv.INTER_LINEAR | cv.WARP_INVERSE_MAP
    aligned = cv.warpAffine(candidate, matrix, shape, flags=flags)
    full = np.ones((height, width), dtype=np.float32)
    valid = cv.warpAffine(full, matrix, shape, flags=flags) == 1.0
    return aligned, valid, f"旋轉 {angle:+.2f}°，ECC {confidence:.3f}"


def _difference(candidate, reference, method):
    """依指定方法取得原圖座標差值及遮蔽未配準區的有效範圍。"""
    if reference is None:
        raise ValueError("基準差異模式需要基準圖。")
    first = as_bgr(reference, "基準圖")
    if first.shape != candidate.shape:
        raise ValueError("基準圖和待測圖的寬高須相同。")
    height, width = first.shape[:2]
    if method == "rigid":
        aligned, valid, note = _rigid_alignment(first, candidate)
        aligned[~valid] = first[~valid]
    else:
        valid = np.ones((height, width), dtype=np.bool_)
        if method == "translation":
            result = align_translation(first, candidate)
            left, top, right, bottom = result.bounds
            valid.fill(False)
            valid[top:bottom, left:right] = True
            aligned = result.image
            x, y = result.shift
            note = f"平移 ({x:+d}, {y:+d}) px，配準回應 {result.response:.2f}"
        else:
            aligned = candidate.copy()
            note = "固定位置比對"
    if not np.any(valid):
        raise ValueError("兩張影像沒有有效重疊。")
    return cv.absdiff(first, aligned).max(axis=2), aligned, valid, note


def inspect_image(candidate, recipe: InspectionRecipe, reference=None) -> InspectionResult:
    """逐檢區分割差異或亮暗區，量測可見連通元件並依配方判定。"""
    image = as_bgr(candidate, "待測圖")
    height, width = image.shape[:2]
    if recipe.mode == "difference":
        values, overlay, valid, note = _difference(image, reference, recipe.alignment)
    else:
        values = cv.cvtColor(image, cv.COLOR_BGR2GRAY)
        overlay = image.copy()
        valid = np.ones((height, width), dtype=np.bool_)
        note = "亮區分割" if recipe.mode == "bright" else "暗區分割"

    _, mask = cv.threshold(values, recipe.threshold, 255,
                           cv.THRESH_BINARY_INV if recipe.mode == "dark" else cv.THRESH_BINARY)
    zones = recipe.rois or ((0, 0, width, height),)
    items = []
    for number, (x, y, w, h) in enumerate(zones, 1):
        if x + w > width or y + h > height:
            raise ValueError(f"第 {number} 個檢區超出影像範圍。")
        valid_region = valid[y:y + h, x:x + w]
        if recipe.rois and not valid_region.all():
            raise ValueError(f"第 {number} 個檢區落在配準無效邊界，請縮小檢區。")
        marked = mask[y:y + h, x:x + w].copy()
        marked[~valid_region] = 0
        if recipe.morphology != "none":
            operation = cv.MORPH_OPEN if recipe.morphology == "open" else cv.MORPH_CLOSE
            kernel = cv.getStructuringElement(cv.MORPH_RECT, (recipe.kernel_size, recipe.kernel_size))
            marked = cv.morphologyEx(marked, operation, kernel)
            marked[~valid_region] = 0
        _, _, stats, _ = cv.connectedComponentsWithStats(marked, connectivity=8)
        if recipe.rois:
            cv.rectangle(overlay, (x, y), (x + w - 1, y + h - 1), (193, 192, 45), 1)
        for left, top, item_width, item_height, area in stats[1:].tolist():
            if area < recipe.min_area:
                continue
            finding = Finding(number, x + left, y + top, item_width, item_height, area, recipe.pixels_per_mm)
            items.append(finding)
            cv.rectangle(overlay, (finding.x, finding.y),
                         (finding.x + item_width - 1, finding.y + item_height - 1),
                         (27, 62, 235), 1)
    ordered = tuple(sorted(items, key=lambda item: (item.roi, item.y, item.x)))
    count = len(ordered)
    passes_count = count >= recipe.min_count and (recipe.max_count is None or count <= recipe.max_count)
    passes_area = recipe.max_item_area is None or all(item.area <= recipe.max_item_area for item in ordered)
    if not passes_count:
        note += "，件數超出允收範圍"
    if not passes_area:
        note += "，有區域超過面積上限"
    return InspectionResult(overlay, passes_count and passes_area, ordered, note)


def _unique_fields(pairs):
    """阻止 JSON 同名欄位被後面的值覆蓋。"""
    fields = {}
    for name, value in pairs:
        if name in fields:
            raise ValueError(f"配方包含重複欄位：{name}")
        fields[name] = value
    return fields


def load_recipe(path):
    """讀取第 1 版 JSON 配方，驗證所有欄位後才交給檢測。"""
    try:
        content = json.loads(Path(path).read_text(encoding="utf-8-sig"), object_pairs_hook=_unique_fields)
        if not isinstance(content, dict) or type(content.get("version")) is not int or content.pop("version") != 1:
            raise ValueError("配方版本須為 1。")
        if "rois" in content:
            content["rois"] = tuple(tuple(roi) for roi in content["rois"])
        return InspectionRecipe(**content)
    except (TypeError, UnicodeError, json.JSONDecodeError) as error:
        raise ValueError(f"無法讀取 AOI 配方：{error}") from error


def save_recipe(path, recipe):
    """將已驗證的配方另存成可重載與批次共用的 UTF-8 JSON。"""
    fields = {"version": 1, **asdict(recipe)}
    write_text(path, json.dumps(fields, ensure_ascii=False, indent=2, allow_nan=False) + "\n")


def export_findings(path, result):
    """匯出判定與原圖量測值，沒有區域時仍保留該次判定。"""
    verdict = "OK" if result.passed else "NG"
    measurements = (
        (verdict, item.roi, item.x, item.y, item.width, item.height,
         item.area, item.width_mm, item.height_mm, item.area_mm2, result.note)
        for item in result.items
    )
    rows = measurements if result.items else [(verdict, "", "", "", "", "", 0, "", "", "", result.note)]
    write_csv(path, ("判定", "檢區", "X", "Y", "寬(px)", "高(px)", "面積(px²)",
                     "寬(mm)", "高(mm)", "面積(mm²)", "說明"), rows)


def export_ruler(path, first, last, pixels_per_mm=None):
    """匯出標尺兩端的原圖座標與像素、毫米長度。"""
    pixels, millimetres = ruler_length(first, last, pixels_per_mm)
    write_csv(path, ("起點 X", "起點 Y", "終點 X", "終點 Y", "長度(px)", "長度(mm)", "比例(px/mm)"),
              [(*first, *last, pixels, millimetres, pixels_per_mm)])
