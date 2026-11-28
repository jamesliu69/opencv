"""以已知圖形、旋轉與真實 Tk 操作驗證 AOI 配方和量測。"""

import csv
from dataclasses import replace
from pathlib import Path
from tempfile import TemporaryDirectory
import time
import unittest
from unittest.mock import patch

import cv2 as cv
import numpy as np

from image_io import read_image, write_image
from inspection import (
    InspectionRecipe, export_findings, inspect_image, load_recipe, ruler_length, save_recipe,
)
from inspection_pane import InspectionPane
from widgets import Workbench

# 具紋理的原始照片用於可重產的旋轉配準檢查。
FIXTURE = Path(__file__).resolve().parents[3] / "samples" / "data" / "graf1.png"


class InspectionTests(unittest.TestCase):
    """測試可保存的配方、可複驗的面積及判定。"""

    def test_bright_dark_counts_and_metric_dimensions(self):
        """亮與暗的量測保留原圖位置、面積與比例換算。"""
        image = np.zeros((100, 100, 3), np.uint8)
        image[10:30, 5:15] = 255
        image[60:75, 40:70] = 255
        recipe = InspectionRecipe(mode="bright", rois=((0, 0, 30, 35), (30, 40, 70, 60)),
                                  threshold=100, min_count=2, max_count=2, pixels_per_mm=2)
        bright = inspect_image(image, recipe)
        dark = inspect_image(cv.bitwise_not(image), replace(recipe, mode="dark"))
        self.assertTrue(bright.passed)
        self.assertEqual(dark.items, bright.items)
        first, second = bright.items
        self.assertEqual((first.roi, first.x, first.y, first.width, first.height, first.area),
                         (1, 5, 10, 10, 20, 200))
        self.assertEqual((first.width_mm, first.height_mm, first.area_mm2), (5, 10, 50))
        self.assertEqual((second.roi, second.area), (2, 450))
        self.assertEqual(ruler_length((0, 0), (3, 4), 2), (5, 2.5))
        self.assertFalse(inspect_image(image, replace(recipe, max_item_area=300)).passed)
        self.assertFalse(inspect_image(image, replace(recipe, min_count=3, max_count=3)).passed)
        self.assertEqual(int(image[10, 5, 0]), 255)

    def test_morphological_open_removes_single_pixel(self):
        """開運算能穩定去除單點雜訊，保留明確物件。"""
        image = np.zeros((32, 32), np.uint8)
        image[2, 2] = 255
        image[10:14, 10:14] = 255
        recipe = InspectionRecipe(mode="bright", threshold=100, min_area=1, max_count=1)
        self.assertFalse(inspect_image(image, recipe).passed)
        cleaned = inspect_image(image, replace(recipe, morphology="open"))
        self.assertTrue(cleaned.passed)
        self.assertEqual([finding.area for finding in cleaned.items], [16])

    def test_registration_translation_and_rigid_use_reference_coordinates(self):
        """同一張樣本的平移與小角度旋轉能由各自的對齊方法校正。"""
        image = read_image(FIXTURE)[100:356, 200:456].copy()
        transform = np.float32([[1, 0, 7], [0, 1, -5]])
        shifted = cv.warpAffine(image, transform, (256, 256), flags=cv.INTER_NEAREST)
        zones = ((16, 16, 224, 224),)
        recipe = InspectionRecipe(rois=zones, threshold=35, min_area=20)
        self.assertTrue(inspect_image(shifted, recipe, image).passed)
        shifted[65:85, 97:117] ^= np.uint8(128)
        changed = inspect_image(shifted, recipe, image)
        self.assertFalse(changed.passed)
        defect, = changed.items
        self.assertEqual((defect.x, defect.y, defect.area), (90, 70, 400))
        with self.assertRaisesRegex(ValueError, "無效邊界"):
            inspect_image(shifted, replace(recipe, rois=((0, 0, 224, 224),)), image)

        rotation = cv.getRotationMatrix2D((128, 128), 3, 1)
        rotation[:, 2] += (7, -5)
        moved = cv.warpAffine(image, rotation, (256, 256), borderMode=cv.BORDER_REFLECT)
        rigid = inspect_image(moved, replace(recipe, alignment="rigid", threshold=65), image)
        fixed = inspect_image(moved, replace(recipe, alignment="none", threshold=65), image)
        self.assertIn("ECC", rigid.note)
        self.assertTrue(rigid.passed, rigid.items)
        self.assertFalse(fixed.passed)

    def test_recipe_json_validation_and_csv_outcome(self):
        """JSON 可重載，無效檢區、錯誤配方與無缺陷 CSV 保持明確。"""
        image = np.zeros((20, 20), np.uint8)
        with TemporaryDirectory() as temp:
            path = Path(temp) / "檢測配方.json"
            report = Path(temp) / "量測.csv"
            recipe = InspectionRecipe(mode="bright", rois=((1, 2, 3, 4),))
            save_recipe(path, recipe)
            self.assertEqual(load_recipe(path), recipe)
            export_findings(report, inspect_image(image, recipe))
            with report.open(encoding="utf-8-sig", newline="") as stream:
                row, = csv.DictReader(stream)
            self.assertEqual((row["判定"], row["面積(px²)"]), ("OK", "0"))
            path.write_text('{"version":1,"threshold":50,"threshold":10}', encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "重複"):
                load_recipe(path)
        with self.assertRaisesRegex(ValueError, "檢區"):
            inspect_image(image, replace(recipe, rois=((1, 2, 30, 4),)))
        with self.assertRaises(ValueError):
            InspectionRecipe(pixels_per_mm=float("inf"))
        with self.assertRaises(ValueError):
            InspectionRecipe(threshold=True)
        with self.assertRaisesRegex(ValueError, "重疊"):
            InspectionRecipe(rois=((0, 0, 5, 5), (4, 4, 5, 5)))
        with self.assertRaises(ValueError):
            inspect_image(image, InspectionRecipe())


class InspectionWindowTest(unittest.TestCase):
    """透過 Windows 上實際 Tk 畫布、按鈕和匯出路徑驗收。"""

    def test_roi_ruler_recipe_and_report(self):
        """在圖片預覽拖曳兩個檢區、量測直線並輸出可重載的設定。"""
        with TemporaryDirectory() as temp:
            directory = Path(temp)
            image_path = directory / "量測輸入.png"
            recipe_path = directory / "檢測配方.json"
            report_path = directory / "結果.csv"
            ruler_path = directory / "標尺.csv"
            image = np.zeros((100, 100, 3), np.uint8)
            image[10:30, 5:15] = 255
            image[60:75, 40:70] = 255
            write_image(image_path, image)
            root = Workbench((("AOI 檢測與量測", InspectionPane),))
            try:
                root.update()
                pane = root.nametowidget(root.tabs.tabs()[0])

                def press(text):
                    """按下真的按鈕並等待後端通知完成。"""
                    button, = (widget for widget, _ in pane.controls
                               if widget.winfo_class() == "TButton" and widget.cget("text") == text)
                    self.assertNotIn("disabled", button.state(), text)
                    button.invoke()
                    deadline = time.monotonic() + 8
                    while pane.busy and time.monotonic() < deadline:
                        root.update()
                        time.sleep(0.02)
                    root.update()
                    self.assertFalse(pane.busy, pane.status.get())

                def drag(first, last):
                    """從畫布事件送出指定原圖位置，驗證縮放換算。"""
                    left, top, sx, sy = pane.before.placement
                    for action, (x, y) in (("<ButtonPress-1>", first),
                                           ("<B1-Motion>", last),
                                           ("<ButtonRelease-1>", last)):
                        pane.before.event_generate(action, x=round(left + x * sx), y=round(top + y * sy))
                    root.update()

                pane.mode.set("亮區")
                for field, value in (("threshold", "100"), ("min_count", "2"),
                                     ("max_count", "2"), ("pixels_per_mm", "2")):
                    pane.fields[field].set(value)
                with patch("tkinter.filedialog.askopenfilename", return_value=str(image_path)):
                    press("開啟待測圖")
                drag((2, 4), (30, 35))
                drag((35, 40), (90, 90))
                self.assertEqual(len(pane.zones), 2)
                pane.gesture.set("量測直線")
                drag((10, 50), (70, 50))
                self.assertIn("30.000 mm", pane.measurement.get())
                with patch("tkinter.filedialog.asksaveasfilename", return_value=str(ruler_path)):
                    press("匯出標尺")
                with ruler_path.open(encoding="utf-8-sig", newline="") as stream:
                    ruler, = csv.DictReader(stream)
                self.assertEqual((ruler["起點 X"], ruler["終點 X"], ruler["長度(mm)"]), ("10", "70", "30.0"))
                with patch("tkinter.filedialog.asksaveasfilename", return_value=str(recipe_path)):
                    press("另存配方")
                self.assertEqual(load_recipe(recipe_path).rois, tuple(pane.zones))
                press("執行檢測")
                self.assertTrue(pane.result and pane.result.passed, pane.status.get())
                self.assertEqual(len(pane.table.get_children()), 2)
                with patch("tkinter.filedialog.asksaveasfilename", return_value=str(report_path)):
                    press("匯出量測 CSV")
                self.assertIn("450", report_path.read_text(encoding="utf-8-sig"))
                pane.fields["max_count"].set("1")
                self.assertIsNone(pane.result)
                with patch("tkinter.filedialog.askopenfilename", return_value=str(recipe_path)):
                    press("載入配方")
                press("執行檢測")
                self.assertTrue(pane.result and pane.result.passed, pane.status.get())
            finally:
                root.close()
