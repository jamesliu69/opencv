"""固定像素與真實 Tk 元件的影像處理驗證。"""

import csv
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
from threading import Event
import time
import tkinter as tk
import unittest
from unittest.mock import patch

import cv2 as cv
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import image_processing as processing
from image_io import read_image, write_image
from processing_pane import ProcessingPane
from widgets import configure_styles


class ProcessingTest(unittest.TestCase):
    """以可直接核對的陣列驗證每種操作與失敗時的資料保留。"""

    def test_geometry(self):
        """裁切、縮放、旋轉及翻轉須依像素座標保留正確方向。"""
        image = np.arange(12, dtype=np.uint8).reshape(3, 4)
        np.testing.assert_array_equal(processing.process(image, "crop", x=1, y=1, width=2, height=2), [[5, 6], [9, 10]])
        self.assertEqual(processing.process(image, "resize", width="8", height="6").shape, (6, 8))
        for operation, expected in (
            ("rotate_right", np.rot90(image, -1)), ("rotate_left", np.rot90(image)),
            ("rotate_180", np.rot90(image, 2)), ("flip_horizontal", image[:, ::-1]),
            ("flip_vertical", image[::-1]),
        ):
            with self.subTest(operation=operation):
                np.testing.assert_array_equal(processing.process(image, operation), expected)

    def test_color_and_tone(self):
        """核對 BGR 轉換、負亮度裁切與 Gamma 的明暗方向。"""
        image = np.array([[[255, 0, 0], [0, 255, 0], [0, 0, 255]]], np.uint8)
        np.testing.assert_array_equal(processing.process(image, "grayscale"), [[29, 150, 76]])
        gray = np.array([[0, 64, 128, 255]], np.uint8)
        np.testing.assert_array_equal(processing.process(gray, "invert"), [[255, 191, 127, 0]])
        np.testing.assert_array_equal(processing.process(gray, "adjust", brightness=-100, contrast=2), [[0, 28, 156, 255]])
        np.testing.assert_array_equal(processing.process(gray, "gamma", gamma=2), [[0, 128, 181, 255]])
        np.testing.assert_array_equal(processing.process(gray, "gamma", gamma=1), gray)

    def test_blur_and_canny(self):
        """固定脈衝驗證模糊核心，垂直階差只產生一列邊緣。"""
        image = np.zeros((5, 5), np.uint8)
        image[2, 2] = 255
        np.testing.assert_array_equal(processing.process(image, "gaussian")[1:4, 1:4],
                                      [[16, 32, 16], [32, 64, 32], [16, 32, 16]])
        self.assertFalse(processing.process(image, "median").any())
        edge = np.zeros((8, 8, 3), np.uint8)
        edge[:, 4:] = 255
        expected = np.zeros((8, 8), np.uint8)
        expected[:, 3] = 255
        np.testing.assert_array_equal(processing.process(edge, "canny", low=10, high=50), expected)

    def test_thresholds(self):
        """三種二值化均接受彩色輸入並輸出單通道黑白影像。"""
        image = np.array([[10, 10, 200, 200]], np.uint8)
        color = cv.cvtColor(image, cv.COLOR_GRAY2BGR)
        for operation in ("threshold", "otsu"):
            np.testing.assert_array_equal(processing.process(color, operation), [[0, 0, 255, 255]])
        constant = np.full((5, 5, 3), 100, np.uint8)
        self.assertTrue((processing.process(constant, "adaptive", block=3, offset=2) == 255).all())
        self.assertFalse(processing.process(constant, "adaptive", block=3, offset=-2).any())

    def test_morphology(self):
        """侵蝕、膨脹、開閉運算分別縮減、擴張、移除雜點及填補孔洞。"""
        impulse = np.zeros((7, 7), np.uint8)
        impulse[3, 3] = 255
        square = np.zeros_like(impulse)
        square[2:5, 2:5] = 255
        np.testing.assert_array_equal(processing.process(impulse, "dilate"), square)
        np.testing.assert_array_equal(processing.process(square, "erode"), impulse)
        noisy = square.copy()
        noisy[0, 0] = 255
        np.testing.assert_array_equal(processing.process(noisy, "open"), square)
        hole = np.full((7, 7), 255, np.uint8)
        hole[3, 3] = 0
        self.assertTrue((processing.process(hole, "close") == 255).all())
        self.assertEqual(np.count_nonzero(processing.process(impulse, "dilate", iterations=2)), 25)

    def test_operations_never_modify_or_alias_input(self):
        """每個操作可安全串接，輸出寫入不會回頭破壞前一步或原圖。"""
        image = np.arange(75, dtype=np.uint8).reshape(5, 5, 3)
        original = image.copy()
        for operation in ("crop", "resize", "rotate_right", "rotate_left", "rotate_180",
                          "flip_horizontal", "flip_vertical", "grayscale", "invert", "adjust",
                          "gamma", "gaussian", "median", "canny", "threshold", "otsu", "adaptive",
                          "erode", "dilate", "open", "close"):
            with self.subTest(operation=operation):
                result = processing.process(image, operation)
                self.assertFalse(np.shares_memory(image, result))
                result[:] = 0
                np.testing.assert_array_equal(image, original)
        gray = np.zeros((3, 3), np.uint8)
        self.assertFalse(np.shares_memory(gray, processing.grayscale(gray)))

    def test_validation(self):
        """拒絕非有限值、非法核心、越界裁切及會大量配置的縮放尺寸。"""
        image = np.zeros((5, 5, 3), np.uint8)
        for bad in (None, np.zeros((0, 5), np.uint8), np.zeros((2, 2), np.uint16),
                    np.zeros((2, 2, 1), np.uint8), np.zeros((2, 2, 4), np.uint8)):
            with self.subTest(image=getattr(bad, "shape", None)), self.assertRaises(ValueError):
                processing.process(bad, "invert")
        cases = (
            ("resize", {"width": 0}), ("resize", {"height": 1.5}), ("resize", {"width": 16385}),
            ("resize", {"width": 6400, "height": 6400}), ("resize", {"width": "abc"}),
            ("resize", {"width": "nan"}), ("resize", {"width": "inf"}), ("resize", {"width": True}),
            ("crop", {"x": -1}), ("crop", {"x": 5}), ("crop", {"x": 1, "width": 5}),
            ("crop", {"height": 0}), ("crop", {"y": 0.5}), ("gamma", {"gamma": 0}),
            ("gamma", {"gamma": 11}), ("adjust", {"brightness": 256}), ("adjust", {"contrast": -1}),
            ("gaussian", {"kernel": 4}), ("median", {"kernel": 1}),
            ("canny", {"low": 200, "high": 100}), ("canny", {"high": 256}),
            ("threshold", {"threshold": -1}), ("adaptive", {"block": 2}),
            ("adaptive", {"offset": "NaN"}), ("erode", {"iterations": 0}),
            ("dilate", {"kernel": 100}), ("open", {"iterations": 1.5}), ("unknown", {}),
        )
        for operation, parameters in cases:
            with self.subTest(operation=operation, parameters=parameters), self.assertRaises(ValueError):
                processing.process(image, operation, **parameters)
        self.assertFalse(image.any())

    def test_histogram(self):
        """RGB 分箱順序與灰階分布對應實際像素，且預覽不改寫統計。"""
        image = np.array([[[1, 2, 3], [1, 2, 4]]], np.uint8)
        counts = processing.histogram(image, "RGB")
        self.assertEqual(list(counts), ["R", "G", "B"])
        self.assertEqual(counts["R"][3], 1)
        self.assertEqual(counts["R"][4], 1)
        self.assertEqual(counts["G"][2], 2)
        self.assertEqual(counts["B"][1], 2)
        for values in counts.values():
            self.assertEqual(values.sum(), 2)
        chart = processing.histogram_image(counts)
        self.assertEqual(chart.shape, (160, 540, 3))
        self.assertEqual(chart.dtype, np.uint8)
        gray = np.array([[0, 0, 255]], np.uint8)
        self.assertEqual(processing.histogram(gray)["Gray"][0], 2)
        for values in processing.histogram(gray, "RGB").values():
            self.assertEqual(values[255], 1)
        with self.assertRaises(ValueError):
            processing.histogram(gray, "unknown")

    def test_large_histogram_retains_integer_counts(self):
        """單一分箱超過 float32 精確整數範圍後仍保留完整像素數。"""
        image = np.zeros((4097, 4097), np.uint8)
        self.assertEqual(processing.histogram(image)["Gray"][0], 4097 * 4097)


class ProcessingPaneTest(unittest.TestCase):
    """以可繪製的 Tk 視窗驗證正常入口、背景工作、選框及匯出。"""

    def setUp(self):
        """建立獨立分頁及暫存圖片，避免測試依賴其他工具分頁。"""
        temporary = TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.directory = Path(temporary.name)
        self.root = tk.Tk()
        self.addCleanup(self.root.destroy)
        self.root.geometry("1080x720")
        configure_styles(self.root)
        self.executor = ThreadPoolExecutor(max_workers=1)
        self.addCleanup(self.executor.shutdown)
        self.pane = ProcessingPane(self.root, self.executor)
        self.pane.pack(fill="both", expand=True)
        self.root.update()
        self.source = self.directory / "原始影像.png"
        self.image = np.arange(48 * 64 * 3, dtype=np.uint16).reshape(48, 64, 3).astype(np.uint8)
        write_image(self.source, self.image)

    def action(self, text):
        """按下實際按鈕並泵送 Tk 事件直到背景結果顯示。"""
        button, = (control for control, _ in self.pane.controls
                   if control.winfo_class() == "TButton" and control.cget("text") == text)
        self.assertNotIn("disabled", button.state(), text)
        button.invoke()
        self.wait_for_action()

    def wait_for_action(self):
        """等待處理器及接續的直方圖工作全部完成。"""
        deadline = time.monotonic() + 10
        while self.pane.busy and time.monotonic() < deadline:
            self.root.update()
            time.sleep(0.01)
        self.root.update()
        self.assertFalse(self.pane.busy, self.pane.status.get())

    def open_source(self):
        """透過開啟按鈕載入 Unicode 檔名的 PNG。"""
        with patch("tkinter.filedialog.askopenfilename", return_value=str(self.source)):
            self.action("開啟影像")

    def choose(self, category, operation):
        """由分類與操作的真實事件切換表單。"""
        self.pane.category.set(category)
        self.pane.choose_category()
        self.pane.operation.set(operation)
        self.pane.operation_combo.event_generate("<<ComboboxSelected>>")
        self.root.update()

    def test_load_crop_chain_undo_reset_and_exports(self):
        """走完整開啟、拖曳裁切、灰階串接、復原、還原與兩種影像匯出。"""
        self.open_source()
        np.testing.assert_array_equal(self.pane.original, self.image)
        self.assertIsNotNone(self.pane.before.photo)
        self.assertIsNotNone(self.pane.after_image.photo)
        left, top, sx, sy = self.pane.after_image.placement
        for event, x, y in (("<ButtonPress-1>", 8, 6), ("<B1-Motion>", 48, 38), ("<ButtonRelease-1>", 48, 38)):
            self.pane.after_image.event_generate(event, x=round(left + x * sx), y=round(top + y * sy))
        self.root.update()
        self.assertEqual(self.pane.roi, (8, 6, 40, 32))
        self.action("套用操作")
        cropped = self.image[6:38, 8:48]
        np.testing.assert_array_equal(self.pane.current, cropped)
        self.assertIsNone(self.pane.roi)
        self.choose("色彩與明暗", "灰階")
        self.action("套用操作")
        np.testing.assert_array_equal(self.pane.current, cv.cvtColor(cropped, cv.COLOR_BGR2GRAY))
        self.action("復原上一步")
        np.testing.assert_array_equal(self.pane.current, cropped)
        output = self.directory / "裁切結果.png"
        with patch("tkinter.filedialog.asksaveasfilename", return_value=str(output)):
            self.action("另存結果")
        np.testing.assert_array_equal(read_image(output), cropped)
        self.pane.histogram_mode.set("RGB")
        self.pane.update_histogram()
        self.wait_for_action()
        csv_path = self.directory / "直方圖.csv"
        with patch("tkinter.filedialog.asksaveasfilename", return_value=str(csv_path)):
            self.action("匯出直方圖 CSV")
        with csv_path.open(encoding="utf-8-sig", newline="") as stream:
            rows = list(csv.reader(stream))
        self.assertEqual(rows[0], ["亮度", "R", "G", "B"])
        self.assertEqual(len(rows), 257)
        self.assertEqual(sum(int(row[1]) for row in rows[1:]), 40 * 32)
        self.action("還原原圖")
        np.testing.assert_array_equal(self.pane.current, self.image)
        self.assertFalse(self.pane.history)
        jpeg = self.directory / "結果.jpg"
        with patch("tkinter.filedialog.asksaveasfilename", return_value=str(jpeg)):
            self.action("另存結果")
        self.assertEqual(read_image(jpeg).shape, self.image.shape)
        np.testing.assert_array_equal(read_image(self.source), self.image)

    def test_failure_preserves_pixels_and_protects_source(self):
        """非法參數、取消、損毀檔案及選到來源匯出均保留原始資料。"""
        self.open_source()
        self.action("套用操作")
        self.assertIn("選取", self.pane.status.get())
        self.assertFalse(self.pane.history)
        self.choose("幾何", "指定尺寸縮放")
        self.pane.parameters["width"].set("0")
        self.action("套用操作")
        self.assertIn("width", self.pane.status.get())
        self.assertFalse(self.pane.history)
        np.testing.assert_array_equal(self.pane.current, self.image)
        with patch("tkinter.filedialog.askopenfilename", return_value=""):
            self.action("開啟影像")
        corrupt = self.directory / "損毀.jpg"
        corrupt.write_bytes(b"broken")
        with patch("tkinter.filedialog.askopenfilename", return_value=str(corrupt)):
            self.action("開啟影像")
        self.assertIn("無法解碼", self.pane.status.get())
        self.assertEqual(self.pane.source_path, self.source)
        self.choose("色彩與明暗", "反相")
        self.action("套用操作")
        with patch("tkinter.filedialog.asksaveasfilename", return_value=str(self.source)), \
                patch("tkinter.messagebox.showerror") as message:
            self.action("另存結果")
            message.assert_called_once()
        np.testing.assert_array_equal(read_image(self.source), self.image)
        self.choose("幾何", "指定尺寸縮放")
        self.pane.parameters["width"].set("32")
        self.pane.parameters["height"].set("24")
        self.action("套用操作")
        self.assertEqual(self.pane.current.shape, (24, 32, 3))

    def test_pending_work_preserves_roi_and_disables_actions(self):
        """背景工作期間拒絕選區、復原及還原，完成後才恢復控制項。"""
        self.open_source()
        self.choose("色彩與明暗", "反相")
        self.action("套用操作")
        self.pane.set_roi((1, 1, 5, 5))
        current = self.pane.current
        release = Event()
        self.pane.perform("等待測試工作", lambda: release.wait(5), lambda _: None)
        try:
            self.assertIn("disabled", self.pane.apply_button.state())
            left, top, sx, sy = self.pane.after_image.placement
            for event, x, y in (("<ButtonPress-1>", 10, 10), ("<B1-Motion>", 30, 30), ("<ButtonRelease-1>", 30, 30)):
                self.pane.after_image.event_generate(event, x=round(left + x * sx), y=round(top + y * sy))
            self.pane.undo()
            self.pane.reset()
            self.assertEqual(self.pane.roi, (1, 1, 5, 5))
            self.assertIs(self.pane.current, current)
        finally:
            release.set()
            self.wait_for_action()
        self.assertNotIn("disabled", self.pane.apply_button.state())

    def test_controls_fit_minimum_window(self):
        """最小工作台尺寸仍能完整顯示所有操作控制項與直方圖。"""
        self.root.geometry("870x650")
        self.choose("二值化", "自適應門檻")
        self.root.update()
        origin_x, origin_y = self.root.winfo_rootx(), self.root.winfo_rooty()
        for control in [item for item, _ in self.pane.controls] + [self.pane.histogram_preview]:
            with self.subTest(control=str(control)):
                self.assertTrue(control.winfo_viewable())
                self.assertGreaterEqual(control.winfo_rootx(), origin_x)
                self.assertGreaterEqual(control.winfo_rooty(), origin_y)
                self.assertLessEqual(control.winfo_rootx() - origin_x + control.winfo_width(), 870)
                self.assertLessEqual(control.winfo_rooty() - origin_y + control.winfo_height(), 650)


if __name__ == "__main__":
    unittest.main()
