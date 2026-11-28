"""批次套用 AOI 配方，保留量測明細並產生不含原圖的統計圖。"""

from dataclasses import dataclass
import json
from pathlib import Path

import cv2 as cv
import numpy as np

from image_io import IMAGE_EXTENSIONS, read_image, write_csv
from inspection import Finding, InspectionRecipe, inspect_image


@dataclass(frozen=True)
class BatchResult:
    """保存單檔判定、配方 ROI 與量測；不保存原圖或標註影像。"""

    path: Path
    status: str
    rois: tuple[tuple[int, int, int, int], ...]
    items: tuple[Finding, ...] = ()
    note: str = ""
    error: str = ""


def inspect_folder(folder, recipe: InspectionRecipe, reference_path=None):
    """依檔名處理待測 PNG/JPEG。排除基準圖，並為單檔失敗保留 Error 列。"""
    if recipe.mode == "difference" and reference_path is None:
        raise ValueError("差異配方需要選擇基準圖。")
    reference_source = Path(reference_path).resolve() if recipe.mode == "difference" else None
    reference = read_image(reference_source) if reference_source is not None else None
    paths = sorted(
        (path for path in Path(folder).iterdir()
         if path.is_file() and path.suffix.lower() in IMAGE_EXTENSIONS
         and (reference_source is None or path.resolve() != reference_source)),
        key=lambda path: (path.name.casefold(), path.name),
    )
    results = []
    for path in paths:
        try:
            result = inspect_image(read_image(path), recipe, reference)
            results.append(BatchResult(path, "OK" if result.passed else "NG",
                                       recipe.rois, tuple(result.items), result.note))
        except (OSError, ValueError, cv.error) as exc:
            results.append(BatchResult(path, "Error", recipe.rois, error=str(exc)))
    return results


def preview_result(result: BatchResult, recipe: InspectionRecipe, reference_path=None):
    """重算選取檔的標註；量測已改變時拒絕把新影像配上舊批次資料。"""
    if result.status == "Error":
        raise ValueError(result.error or "此檔案未完成檢測。")
    if recipe.mode == "difference" and reference_path is None:
        raise ValueError("差異配方需要選擇基準圖。")
    reference = read_image(reference_path) if recipe.mode == "difference" else None
    current = inspect_image(read_image(result.path), recipe, reference)
    if ("OK" if current.passed else "NG", tuple(current.items), current.note) != (
        result.status, result.items, result.note,
    ):
        raise ValueError("來源影像的檢測結果已改變，請重新執行批次。")
    return current.overlay


def summarize(results):
    """分別計數 OK、NG 與 Error，錯誤不計入良品或異常品。"""
    return {status: sum(item.status == status for item in results)
            for status in ("OK", "NG", "Error")}


def _export_results(destination, results, sources):
    """固定匯出資料並拒絕覆寫候選圖、配方或基準圖。"""
    results = tuple(results)
    inputs = [result.path for result in results] + list(sources)
    if any(Path(destination).resolve() == Path(source).resolve() for source in inputs):
        raise ValueError("輸出不可覆寫批次使用的來源檔案。")
    return results


def export_summary(destination, results, *, sources=()):
    """原子匯出每檔一列的判定、區域數、總面積與錯誤資訊。"""
    results = _export_results(destination, results, sources)
    rows = []
    for result in results:
        areas_mm2 = [item.area_mm2 for item in result.items]
        area_mm2 = (sum(areas_mm2) if areas_mm2 and all(value is not None for value in areas_mm2)
                    else "")
        rows.append((str(result.path), result.status,
                     len(result.items) if result.status != "Error" else "",
                     sum(item.area for item in result.items) if result.status != "Error" else "",
                     area_mm2, json.dumps(result.rois), result.note, result.error))
    write_csv(destination,
              ("檔案路徑", "狀態", "區域數", "總面積_px2", "總面積_mm2",
               "ROI_xywh_空陣列表示全圖", "判定說明", "錯誤"),
              rows, protected=(0, 6, 7))


def export_details(destination, results, *, sources=()):
    """逐區域匯出座標與面積；沒有區域或失敗的圖片仍保留一列。"""
    results = _export_results(destination, results, sources)
    rows = []
    for result in results:
        for index, item in enumerate(result.items or (None,), 1):
            values = ((index, item.roi, item.x, item.y, item.width, item.height, item.area,
                       item.width_mm if item.width_mm is not None else "",
                       item.height_mm if item.height_mm is not None else "",
                       item.area_mm2 if item.area_mm2 is not None else "")
                      if item is not None else ("",) * 10)
            rows.append((str(result.path), result.status, *values, json.dumps(result.rois),
                         result.note, result.error))
    write_csv(destination,
              ("檔案路徑", "狀態", "區域序號", "ROI序號", "X_px", "Y_px", "寬_px", "高_px",
               "面積_px2", "寬_mm", "高_mm", "面積_mm2", "ROI_xywh_空陣列表示全圖", "判定說明", "錯誤"),
              rows, protected=(0, 13, 14))


def draw_chart(results, kind="area"):
    """繪製固定尺寸的面積直方圖或逐檔數量趨勢；Error 以叉號表示。"""
    if kind not in ("area", "count"):
        raise ValueError("圖表種類須為 area 或 count。")
    results = tuple(results)
    counts = summarize(results)
    image = np.full((600, 1000, 3), (249, 251, 252), np.uint8)
    ink = (65, 58, 39)

    def text(label, position, *, scale=0.55, color=ink):
        """使用 OpenCV 內建字型輸出可攜的 ASCII 圖表標籤。"""
        cv.putText(image, label, position, cv.FONT_HERSHEY_SIMPLEX,
                   scale, color, 1, cv.LINE_AA)

    text("AOI batch statistics", (35, 38), scale=0.9)
    text(f"Images: {len(results)}   OK: {counts['OK']}   NG: {counts['NG']}   Errors: {counts['Error']}",
         (35, 72), scale=0.65)
    text("Defect area distribution (px^2)" if kind == "area" else "Per-image defect count",
         (85, 118), scale=0.7)
    left, top, right, bottom = 85, 155, 945, 490
    values = ([item.area for result in results for item in result.items]
              if kind == "area" else [len(result.items) for result in results if result.status != "Error"])
    frequencies, edges = np.histogram(values, bins=min(10, len(values))) if values and kind == "area" else ([], [])
    maximum = max(1, max(frequencies) if kind == "area" and len(frequencies) else
                  max(values) if values else 0)

    def y_position(value):
        """將量測數值換算為共用繪圖區域的垂直像素位置。"""
        return bottom - round(value / maximum * (bottom - top))

    for value in sorted({round(maximum * step / 4) for step in range(5)}):
        y = y_position(value)
        cv.line(image, (left, y), (right, y), (220, 226, 230), 1)
        text(str(value), (25, y + 5), scale=0.45)
    cv.line(image, (left, top), (left, bottom), ink, 1)
    cv.line(image, (left, bottom), (right, bottom), ink, 1)
    text("Findings", (left, top - 13), scale=0.48)

    if kind == "area":
        for index, frequency in enumerate(frequencies):
            x1 = left + round(index * (right - left) / len(frequencies))
            x2 = left + round((index + 1) * (right - left) / len(frequencies))
            if frequency:
                cv.rectangle(image, (x1 + 2, y_position(frequency)), (x2 - 2, bottom - 1),
                             (132, 116, 24), cv.FILLED)
            label_y = max(top + 18, y_position(frequency) - 7)
            text(str(frequency), (x1 + 8, label_y), scale=0.45,
                 color=(255, 255, 255) if label_y > y_position(frequency) else ink)
            text(f"{edges[index]:.3g}", (x1, bottom + 23), scale=0.42)
        if len(edges):
            text(f"{edges[-1]:.3g}", (right - 35, bottom + 23), scale=0.42)
        text("Area (px^2); successfully inspected images only", (250, 555))
    else:
        previous = None
        stride = max(1, (len(results) + 9) // 10)
        for index, result in enumerate(results):
            x = left + round(index * (right - left) / max(1, len(results) - 1))
            if result.status == "Error":
                cv.drawMarker(image, (x, bottom), (45, 45, 210), cv.MARKER_TILTED_CROSS, 12, 2)
                previous = None
            else:
                point = (x, y_position(len(result.items)))
                if previous is not None:
                    cv.line(image, previous, point, (132, 116, 24), 2, cv.LINE_AA)
                cv.circle(image, point, 4, (60, 145, 55) if result.status == "OK" else (30, 105, 225), -1)
                previous = point
            if index % stride == 0 or index == len(results) - 1:
                text(str(index + 1), (x - 5, bottom + 23), scale=0.45)
        text("Image index (CSV order); red X = Error, not zero findings", (180, 555))
    if not values:
        text("No findings" if kind == "area" else "No successfully inspected images",
             (300, 315), scale=0.7)
    text("Counts depend on recipe and ROIs; verify thresholds with production samples.",
         (100, 585), scale=0.45)
    return image
