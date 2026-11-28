"""掃描資料夾內的 QR Code、標示位置並匯出逐碼結果。"""

import json
from collections.abc import Callable, Iterable
from dataclasses import dataclass
from pathlib import Path

import cv2 as cv
import numpy as np

from image_io import IMAGE_EXTENSIONS, read_image, write_csv


@dataclass(frozen=True)
class QRHit:
    """保存一個 QR 框；OpenCV 未提供可解讀的 UTF-8 文字時保留 None。"""

    text: str | None
    corners: tuple[
        tuple[float, float], tuple[float, float],
        tuple[float, float], tuple[float, float],
    ]


@dataclass(frozen=True)
class QRResult:
    """保存單張圖片的狀態、所有 QR 框與讀取或解碼補充資訊。"""

    path: Path
    status: str
    hits: tuple[QRHit, ...]
    detail: str = ""


def _scan_image(image: np.ndarray, path: Path, detector) -> QRResult:
    """優先偵測多碼；僅在未找到框時使用單碼偵測，保留未解碼的框。"""
    multiple, points = detector.detectMulti(image)
    if not multiple:
        found, points = detector.detect(image)
        if not found:
            return QRResult(path, "not_detected", ())

    decoded = ()
    notes = []
    try:
        if multiple:
            _, decoded, _ = detector.decodeBytesMulti(image, points)
        else:
            payload, _ = detector.decodeBytes(image, points)
            decoded = (payload,)
    except cv.error as exc:
        notes.append(f"QR 解碼失敗：{exc}")

    hits = []
    unsupported = 0
    for index, corners in enumerate(np.asarray(points).reshape(-1, 4, 2)):
        text = None
        if index < len(decoded) and decoded[index]:
            try:
                text = decoded[index].decode("utf-8")
            except UnicodeDecodeError:
                unsupported += 1
        hits.append(QRHit(text, tuple(tuple(float(value) for value in p) for p in corners)))

    readable = sum(hit.text is not None for hit in hits)
    if unsupported:
        notes.append(f"{unsupported} 個 QR 內容不是有效 UTF-8，未轉換或替換原始文字。")
    if readable < len(hits):
        notes.append("部分框未傳回文字；空項也可能是 Structured Append 的非首碼。")
    status = "decoded" if readable == len(hits) else "partial" if readable else "detected"
    return QRResult(path, status, tuple(hits), " ".join(notes))


def scan_folder(
    folder: Path, *, on_progress: Callable[[int, int], None] | None = None
) -> list[QRResult]:
    """依檔名掃描目前層 PNG/JPG/JPEG，逐張回報結果與已完成／總數。

    損壞或無法讀取的圖片保留 read_error 結果，其餘圖片繼續掃描。
    decoded 表示所有框都有 UTF-8 文字；partial 表示只有部分框有文字。
    detected 表示有框但無文字，not_detected 表示未找到框。空白內容與
    Structured Append 非首碼無法由此 API 和解碼失敗區分，不宣稱已還原。
    """
    paths = sorted(
        (path for path in Path(folder).iterdir()
         if path.is_file() and path.suffix.lower() in IMAGE_EXTENSIONS),
        key=lambda path: (path.name.casefold(), path.name),
    )
    if on_progress is not None:
        on_progress(0, len(paths))
    detector = cv.QRCodeDetector()
    results = []
    for index, path in enumerate(paths, 1):
        try:
            image = read_image(path, flags=cv.IMREAD_COLOR)
            result = _scan_image(image, path, detector)
        except (OSError, ValueError, cv.error) as exc:
            result = QRResult(path, "read_error", (), str(exc))
        results.append(result)
        if on_progress is not None:
            on_progress(index, len(paths))
    return results


def annotate(image: np.ndarray, result: QRResult) -> np.ndarray:
    """在影像副本畫框與序號；完整文字由結果提供，避免字型破壞 Unicode。"""
    annotated = cv.cvtColor(image, cv.COLOR_GRAY2BGR) if image.ndim == 2 else image.copy()
    for index, hit in enumerate(result.hits, 1):
        corners = np.rint(hit.corners).astype(np.int32)
        color = (0, 180, 0) if hit.text is not None else (0, 180, 255)
        cv.polylines(annotated, [corners], True, color, 2, cv.LINE_AA)
        x, y = corners.min(axis=0)
        label = f"QR {index}" + (" ?" if hit.text is None else "")
        cv.putText(annotated, label, (max(0, int(x)), max(15, int(y) - 6)),
                   cv.FONT_HERSHEY_SIMPLEX, 0.5, color, 1, cv.LINE_AA)
    return annotated


def export_csv(destination: Path, results: Iterable[QRResult]) -> None:
    """以 UTF-8 BOM 原子匯出逐碼資料，無框圖片仍保留一列且禁止覆寫來源。

    文字中的逗號、引號與換行由 CSV 保留。不可信字串若以公式或控制字元
    起頭，共用寫入器會加一個前置單引號；需要原文的程式應使用 QRHit.text。
    此防護供一般試算表開啟使用，不能保證後續另存或移除單引號仍然安全。
    """
    results = tuple(results)
    if any(Path(destination).resolve() == result.path.resolve() for result in results):
        raise ValueError("CSV 輸出不可覆寫掃描的來源圖片")

    rows = []
    for result in results:
        for index, hit in enumerate(result.hits, 1):
            rows.append((str(result.path), result.status, index,
                         hit.text if hit.text is not None else "",
                         json.dumps(hit.corners, ensure_ascii=False), result.detail))
        if not result.hits:
            rows.append((str(result.path), result.status, "", "", "", result.detail))
    write_csv(destination, ("檔案路徑", "狀態", "QR序號", "文字", "四角座標", "說明"),
              rows, protected=(0, 1, 3, 5))
