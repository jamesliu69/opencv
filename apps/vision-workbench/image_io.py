"""工作台共用的影像與匯出檔案讀寫。"""

import csv
import os
from pathlib import Path
from tempfile import NamedTemporaryFile

import cv2 as cv
import numpy as np

# 所有工具開啟與掃描圖片時共用的副檔名。
IMAGE_EXTENSIONS = frozenset({".png", ".jpg", ".jpeg"})


def read_image(path, flags=cv.IMREAD_COLOR):
    """從 Unicode 路徑讀取像素。未能解碼時保留檔名供介面提示。"""
    path = Path(path)
    data = path.read_bytes()
    if not data:
        raise ValueError(f"空白影像檔案：{path.name}")
    try:
        image = cv.imdecode(np.frombuffer(data, dtype=np.uint8), flags)
    except cv.error as exc:
        raise ValueError(f"無法解碼影像：{path.name}") from exc
    if image is None:
        raise ValueError(f"無法解碼影像：{path.name}")
    return image


def _replace_file(path, mode, save, **kwargs):
    """在目標目錄寫完暫存檔後才置換，以免中途失敗時破壞既有輸出。"""
    path = Path(path)
    temporary = None
    try:
        with NamedTemporaryFile(
            mode, dir=path.parent, prefix=".vision-", delete=False, **kwargs
        ) as stream:
            temporary = Path(stream.name)
            save(stream)
        os.replace(temporary, path)
    finally:
        if temporary is not None:
            temporary.unlink(missing_ok=True)


def write_text(path, text):
    """以 UTF-8 寫入完整文字檔。"""
    _replace_file(path, "w", lambda stream: stream.write(text), encoding="utf-8")


def write_image(path, image):
    """將影像編碼成 PNG 或 JPEG，再寫入使用者選擇的路徑。"""
    extension = Path(path).suffix.lower()
    if extension not in IMAGE_EXTENSIONS:
        raise ValueError("輸出影像須使用 PNG 或 JPEG 副檔名")
    ok, data = cv.imencode(extension, image)
    if not ok:
        raise ValueError("無法編碼輸出影像")
    _replace_file(path, "wb", lambda stream: stream.write(data.tobytes()))


def write_csv(path, header, rows, *, protected=()):
    """匯出 UTF-8 BOM CSV，對指定的不可信欄位防止試算表執行公式。"""
    def save(stream):
        writer = csv.writer(stream)
        writer.writerow(header)
        for row in rows:
            cells = list(row)
            for index in protected:
                value = str(cells[index])
                if value.startswith(("\t", "\r", "\n")) or value.lstrip().startswith(
                    ("=", "+", "-", "@", "＝", "＋", "－", "＠")
                ):
                    cells[index] = "'" + value
            writer.writerow(cells)

    _replace_file(path, "w", save, encoding="utf-8-sig", newline="")
