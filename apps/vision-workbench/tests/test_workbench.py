"""從 Windows 工作台的分頁與按鈕驗證三項核心操作。"""

import csv
from pathlib import Path
from tempfile import TemporaryDirectory
from threading import Event
import time
import tkinter as tk
import unittest
from unittest.mock import patch

import cv2 as cv
import numpy as np

from app import create_app
from image_io import read_image, write_image

# 儲存庫追蹤的校正與 AOI 原始照片。
DATA = Path(__file__).resolve().parents[3] / "samples" / "data"


class WorkbenchTest(unittest.TestCase):
    """以實際 Tk 元件操作，檔案選擇對話框提供可重現的測資路徑。"""

    def setUp(self):
        """建立可繪製的主視窗與隔離輸出目錄。"""
        temporary = TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.directory = Path(temporary.name)
        self.root = create_app()
        self.addCleanup(self.root.close)
        self.root.update()
        self.assertEqual(len(self.root.tabs.tabs()), 3)

    def select(self, index):
        """切換 Notebook 分頁，等元件完成佈局。"""
        tab = self.root.tabs.tabs()[index]
        self.root.tabs.select(tab)
        self.root.update()
        return self.root.nametowidget(tab)

    def run_action(self, pane, text):
        """按下指定按鈕，等背景處理結果回到畫面。"""
        button, = (widget for widget, _ in pane.controls
                   if widget.winfo_class() == "TButton" and widget.cget("text") == text)
        self.assertNotIn("disabled", button.state(), text)
        button.invoke()
        deadline = time.monotonic() + 15
        while pane.busy and time.monotonic() < deadline:
            self.root.update()
            time.sleep(0.02)
        self.root.update()
        self.assertFalse(pane.busy, pane.status.get())

    def open_file(self, pane, caption, path):
        """選定固定的輸入路徑並驗證開啟按鈕。"""
        with patch("tkinter.filedialog.askopenfilename", return_value=str(path)):
            self.run_action(pane, caption)

    def export(self, pane, caption, path):
        """利用實際匯出處理器產出檔案。"""
        with patch("tkinter.filedialog.asksaveasfilename", return_value=str(path)):
            self.run_action(pane, caption)
        self.assertTrue(path.is_file(), pane.status.get())

    def test_window_stays_open_during_background_work(self):
        """執行中的工作仍有可見視窗，處理完即可正常關閉。"""
        pane = self.select(0)
        release = Event()
        pane.perform("測試工作", lambda: release.wait(5), lambda _: None)
        try:
            with patch("tkinter.messagebox.showinfo") as message:
                self.root.close()
                message.assert_called_once()
            self.assertTrue(self.root.winfo_exists())
        finally:
            release.set()
        deadline = time.monotonic() + 5
        while pane.busy and time.monotonic() < deadline:
            self.root.update()
            time.sleep(0.02)
        self.assertFalse(pane.busy)

    def test_qr_batch_preview_and_export(self):
        """驗證批次能處理多碼、無碼、讀取失敗及中文檔名。"""
        folder = self.directory / "待掃描"
        folder.mkdir()
        encoder = cv.QRCodeEncoder_create()

        def code(text):
            """為固定內容生成留有安靜區的 QR 測試圖。"""
            image = cv.copyMakeBorder(encoder.encode(text), 6, 6, 6, 6, cv.BORDER_CONSTANT, value=255)
            return cv.resize(image, None, fx=6, fy=6, interpolation=cv.INTER_NEAREST)

        write_image(folder / "1單碼.png", code("ONE"))
        write_image(folder / "2雙碼.png", np.hstack((code("TWO"), code("ALT"))))
        write_image(folder / "3無碼.png", np.full((160, 160), 255, np.uint8))
        (folder / "4損毀.jpg").write_bytes(b"corrupt")
        pane = self.select(0)
        with patch("tkinter.filedialog.askdirectory", return_value=str(folder)):
            self.run_action(pane, "選擇資料夾")
        self.assertEqual([item.status for item in pane.results],
                         ["decoded", "decoded", "not_detected", "read_error"])
        pane.table.selection_set("1")
        self.root.update()
        self.assertIn("TWO", pane.detail.get("1.0", tk.END))
        self.assertIn("ALT", pane.detail.get("1.0", tk.END))
        self.assertIsNotNone(pane.preview.photo)
        self.assertEqual(len(pane.results[1].hits), 2)
        export = self.directory / "批次.csv"
        self.export(pane, "匯出 CSV", export)
        with export.open(encoding="utf-8-sig", newline="") as stream:
            rows = list(csv.reader(stream))
        for item in ("1單碼.png", "2雙碼.png", "3無碼.png", "4損毀.jpg", "ONE", "TWO", "ALT"):
            self.assertTrue(any(cell == item or Path(cell).name == item for row in rows for cell in row), item)
        self.assertEqual((folder / "4損毀.jpg").read_bytes(), b"corrupt")

    def test_aoi_roi_overlay_and_failure(self):
        """驗證滑鼠選區、對齊、兩項匯出與無法配準的提示。"""
        image = read_image(DATA / "graf1.png")[100:356, 200:456]
        shift = np.float32([[1, 0, 7], [0, 1, -5]])
        candidate = cv.warpAffine(image, shift, (256, 256), flags=cv.INTER_NEAREST)
        ref, moved = self.directory / "基準.png", self.directory / "位移.png"
        write_image(ref, image)
        write_image(moved, candidate)
        pane = self.select(1)
        self.open_file(pane, "開啟基準圖", ref)
        self.open_file(pane, "開啟待測圖", moved)
        left, top, sx, sy = pane.before.placement
        release = Event()
        pane.perform("測試工作", lambda: release.wait(5), lambda _: None)
        try:
            pane.before.event_generate("<ButtonPress-1>", x=round(left + 16 * sx), y=round(top + 16 * sy))
            pane.before.event_generate("<B1-Motion>", x=round(left + 240 * sx), y=round(top + 240 * sy))
            self.root.update()
            self.assertIsNone(pane.before.origin)
            self.assertIsNone(pane.before.draft)
        finally:
            release.set()
        deadline = time.monotonic() + 5
        while pane.busy and time.monotonic() < deadline:
            self.root.update()
            time.sleep(0.02)
        self.assertFalse(pane.busy)
        for sequence, (x, y) in (
            ("<ButtonPress-1>", (16, 16)), ("<B1-Motion>", (240, 240)), ("<ButtonRelease-1>", (240, 240)),
        ):
            pane.before.event_generate(sequence, x=round(left + x * sx), y=round(top + y * sy))
        self.root.update()
        self.assertIsNotNone(pane.roi)
        self.run_action(pane, "開始比對")
        self.assertIsNotNone(pane.result, pane.status.get())
        self.assertFalse(pane.result.regions)

        candidate[65:85, 97:117] ^= np.uint8(128)
        defect = self.directory / "異常.png"
        write_image(defect, candidate)
        self.open_file(pane, "開啟待測圖", defect)
        self.run_action(pane, "開始比對")
        self.assertIsNotNone(pane.result, pane.status.get())
        region, = pane.result.regions
        self.assertEqual((region.x, region.y, region.area), (90, 70, 400))
        png, report = self.directory / "標記.png", self.directory / "區域.csv"
        self.export(pane, "標記圖", png)
        self.export(pane, "區域 CSV", report)
        self.assertEqual(read_image(png).shape, image.shape)
        self.assertIn("400", report.read_text(encoding="utf-8-sig"))

        blank = self.directory / "純色.png"
        write_image(blank, np.zeros_like(image))
        self.open_file(pane, "開啟待測圖", blank)
        self.run_action(pane, "開始比對")
        self.assertIsNone(pane.result)
        self.assertTrue(pane.status.get())

    def test_calibration_reload_and_apply(self):
        """驗證檢查、預覽、匯出重載及解析度不符。"""
        pane = self.select(2)
        paths = sorted(DATA.glob("left[0-9][0-9].jpg"))
        training = [path for path in paths if path.name not in {"left01.jpg", "left02.jpg"}]
        invalid = self.directory / "無角點.png"
        write_image(invalid, np.zeros((480, 640, 3), np.uint8))
        with patch("tkinter.filedialog.askopenfilenames", return_value=(*map(str, training), str(invalid))):
            self.run_action(pane, "選擇棋盤照片")
        pane.square.set("10")
        self.run_action(pane, "檢查照片")
        self.assertEqual(len(pane.photos), 12)
        self.assertTrue(pane.photos[-1].issue)
        self.run_action(pane, "計算校正")
        self.assertIsNotNone(pane.result, pane.status.get())
        self.assertLess(pane.result.rms, 1.0)
        self.assertIsNotNone(pane.after_image.photo)
        params = self.directory / "校正.json"
        self.export(pane, "另存參數", params)
        self.open_file(pane, "載入參數", params)
        self.assertIsNone(pane.result)
        self.assertEqual(pane.parameters.size, (640, 480))
        self.open_file(pane, "校正單張", DATA / "left01.jpg")
        result = self.directory / "去畸變.png"
        self.export(pane, "匯出校正圖", result)
        self.assertEqual(read_image(result).shape[:2], (480, 640))

        wrong_size = self.directory / "錯誤解析度.png"
        write_image(wrong_size, np.zeros((200, 320, 3), np.uint8))
        self.open_file(pane, "校正單張", wrong_size)
        self.assertIsNone(pane.corrected)
        self.assertIn("640×480", pane.status.get())
