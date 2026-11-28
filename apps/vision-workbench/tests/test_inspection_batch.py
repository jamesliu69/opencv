"""以真實共用配方驗證批次量測、錯誤隔離、CSV 與 Windows 操作流程。"""

import csv
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import time
import tkinter as tk
import unittest
from unittest.mock import patch

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from image_io import read_image, write_image
from inspection import Finding, InspectionRecipe, save_recipe
import inspection_batch as batch
from inspection_batch_pane import InspectionBatchPane
from widgets import Workbench


def make_images(folder):
    """建立良品、單區域、多區域、損毀及尺寸不適用的批次測資。"""
    folder.mkdir()
    image = np.zeros((80, 100, 3), np.uint8)
    (folder / "0損毀.png").write_bytes(b"corrupt")
    write_image(folder / "1良品.JPG", image)
    image[20:28, 25:35] = 255
    write_image(folder / "2單區域.PNG", image)
    image[40:46, 50:56] = 255
    write_image(folder / "3多區域.jpeg", image)
    write_image(folder / "4尺寸不合.png", np.zeros((12, 12, 3), np.uint8))
    (folder / "略過.bmp").write_bytes(b"ignored")
    (folder / "子資料夾.png").mkdir()
    write_image(folder / "子資料夾.png" / "nested.png", image)


def read_csv(path):
    """以與 Excel 匯入相同的 UTF-8 BOM 編碼讀回完整 CSV 欄位。"""
    with path.open(encoding="utf-8-sig", newline="") as stream:
        return list(csv.DictReader(stream))


class InspectionBatchTests(unittest.TestCase):
    """驗證批次核心使用真實分割與量測，而非替身檢測器。"""

    def setUp(self):
        """建立隔離資料夾與固定 ROI、比例的亮區配方。"""
        temporary = TemporaryDirectory(prefix="AOI批次 ")
        self.addCleanup(temporary.cleanup)
        self.directory = Path(temporary.name)
        self.folder = self.directory / "來源"
        make_images(self.folder)
        self.recipe = InspectionRecipe(mode="bright", rois=((10, 10, 60, 50),),
                                       threshold=127, min_area=4, pixels_per_mm=2.0)

    def test_batch_keeps_findings_errors_rois_and_source_files(self):
        """損毀及尺寸不合不阻斷其他檔，量測保留原圖座標且不保留影像。"""
        before = {path: path.read_bytes() for path in self.folder.iterdir() if path.is_file()}
        results = batch.inspect_folder(self.folder, self.recipe, self.directory / "不需讀取.png")
        self.assertEqual([item.status for item in results], ["Error", "OK", "NG", "NG", "Error"])
        self.assertEqual(batch.summarize(results), {"OK": 1, "NG": 2, "Error": 2})
        finding, = results[2].items
        self.assertEqual((finding.roi, finding.x, finding.y, finding.width, finding.height, finding.area),
                         (1, 25, 20, 10, 8, 80))
        self.assertEqual(finding.area_mm2, 20.0)
        self.assertEqual(len(results[3].items), 2)
        self.assertIn("0損毀.png", results[0].error)
        self.assertIn("檢區", results[4].error)
        for result in results:
            self.assertEqual(result.rois, self.recipe.rois)
            self.assertFalse(any(isinstance(value, np.ndarray) for value in vars(result).values()))
        self.assertEqual(before, {path: path.read_bytes() for path in before})

    def test_difference_reference_and_dark_mode(self):
        """差異配方明確要求基準，暗區分割可直接檢測且不讀無關基準路徑。"""
        folder = self.directory / "差異"
        folder.mkdir()
        image = np.full((40, 50, 3), 255, np.uint8)
        reference = self.directory / "基準.png"
        write_image(reference, image)
        image[10:14, 20:25] = 0
        write_image(folder / "待測.png", image)
        recipe = InspectionRecipe(mode="difference", alignment="none", min_area=4)
        with self.assertRaisesRegex(ValueError, "基準圖"):
            batch.inspect_folder(folder, recipe)
        result, = batch.inspect_folder(folder, recipe, reference)
        self.assertEqual((result.status, result.items[0].area), ("NG", 20))
        self.assertEqual(batch.preview_result(result, recipe, reference).shape, image.shape)
        dark, = batch.inspect_folder(folder, InspectionRecipe(mode="dark", min_area=4))
        self.assertEqual((dark.status, dark.items[0].area), ("NG", 20))
        with self.assertRaises(FileNotFoundError):
            batch.inspect_folder(folder, recipe, self.directory / "missing.png")

    def test_csv_summary_and_details_retain_empty_and_error_images(self):
        """彙總逐檔一列，明細逐區域一列，無區域與錯誤仍可追溯檔名。"""
        results = batch.inspect_folder(self.folder, self.recipe)
        summary, details = self.directory / "彙總.csv", self.directory / "量測.csv"
        batch.export_summary(summary, results)
        batch.export_details(details, results)
        rows = read_csv(summary)
        self.assertEqual(len(rows), 5)
        self.assertEqual(rows[0]["區域數"], "")
        self.assertEqual(rows[1]["區域數"], "0")
        self.assertEqual(rows[2]["總面積_px2"], "80")
        self.assertEqual(rows[2]["總面積_mm2"], "20.0")
        self.assertEqual(rows[2]["ROI_xywh_空陣列表示全圖"], "[[10, 10, 60, 50]]")
        measurements = read_csv(details)
        self.assertEqual(len(measurements), 6)
        self.assertEqual({row["檔案路徑"] for row in rows}, {row["檔案路徑"] for row in measurements})
        measured = measurements[2]
        self.assertEqual((measured["X_px"], measured["Y_px"], measured["面積_px2"]), ("25", "20", "80"))
        self.assertEqual((measured["寬_mm"], measured["高_mm"], measured["面積_mm2"]),
                         ("5.0", "4.0", "20.0"))
        self.assertTrue(summary.read_bytes().startswith(b"\xef\xbb\xbf"))

    def test_exports_reject_sources_and_escape_untrusted_fields(self):
        """兩種 CSV 均保護所有輸入檔，錯誤與說明也經過共用公式防護。"""
        result = batch.BatchResult(self.folder / "0損毀.png", "Error", (),
                                   note="=1+1", error="\tbroken,\nmessage")
        recipe_path = self.directory / "配方.json"
        save_recipe(recipe_path, self.recipe)
        for export in (batch.export_summary, batch.export_details):
            original = recipe_path.read_bytes()
            with self.assertRaises(ValueError):
                export(recipe_path, [result], sources=[recipe_path])
            with self.assertRaises(ValueError):
                export(result.path, [result])
            self.assertEqual(recipe_path.read_bytes(), original)
            output = self.directory / "保護.csv"
            export(output, [result])
            row, = read_csv(output)
            self.assertEqual(row["判定說明"], "'=1+1")
            self.assertEqual(row["錯誤"], "'\tbroken,\nmessage")

    def test_preview_refuses_changed_measurements_and_errors(self):
        """預覽只重算選取檔，來源量測改變時不輸出與舊批次不符的標註。"""
        results = batch.inspect_folder(self.folder, self.recipe)
        marked = batch.preview_result(results[2], self.recipe)
        original = read_image(results[2].path)
        self.assertEqual(marked.shape, original.shape)
        self.assertFalse(np.array_equal(marked, original))
        write_image(results[2].path, np.zeros_like(original))
        with self.assertRaisesRegex(ValueError, "已改變"):
            batch.preview_result(results[2], self.recipe)
        with self.assertRaises(ValueError):
            batch.preview_result(results[0], self.recipe)

    def test_difference_excludes_baseline_from_candidate_folder(self):
        """基準與待測圖同目錄時，基準不增加 OK 或影響統計。"""
        with TemporaryDirectory() as directory:
            folder = Path(directory)
            baseline = np.zeros((48, 48, 3), dtype=np.uint8)
            changed = baseline.copy()
            changed[10:23, 10:23] = 255
            reference = folder / "基準.png"
            write_image(reference, baseline)
            write_image(folder / "待測.png", changed)
            recipe = InspectionRecipe(alignment="none")
            result, = batch.inspect_folder(folder, recipe, reference)
            self.assertEqual((result.path.name, result.status), ("待測.png", "NG"))

    def test_empty_invalid_folders_and_actual_chart_pixels(self):
        """空批次可繪圖，無效目錄回報錯誤，兩種圖表皆有實際繪製資料。"""
        folder = self.directory / "空"
        folder.mkdir()
        self.assertEqual(batch.inspect_folder(folder, self.recipe), [])
        with self.assertRaises(FileNotFoundError):
            batch.inspect_folder(folder / "missing", self.recipe)
        results = batch.inspect_folder(self.folder, self.recipe)
        charts = [batch.draw_chart(results, kind) for kind in ("area", "count")]
        for image in [*charts, batch.draw_chart([], "area"), batch.draw_chart([], "count")]:
            self.assertEqual(image.shape, (600, 1000, 3))
            self.assertEqual(image.dtype, np.uint8)
        self.assertGreater(np.count_nonzero(np.any(charts[0][155:490, 85:945] != charts[1][155:490, 85:945], axis=2)), 1000)
        error_pixels = np.all(charts[1][482:499, 78:93] == (45, 45, 210), axis=2)
        self.assertGreater(np.count_nonzero(error_pixels), 5)
        with self.assertRaises(ValueError):
            batch.draw_chart(results, "unknown")


class InspectionBatchPaneTests(unittest.TestCase):
    """用真實 Tk 元件走資料夾、共用配方、選取預覽及所有匯出按鈕。"""

    def setUp(self):
        """建立可見主視窗與隔離測資，測試結束透過正常關閉入口收尾。"""
        temporary = TemporaryDirectory(prefix="AOI介面 ")
        self.addCleanup(temporary.cleanup)
        self.directory = Path(temporary.name)
        self.folder = self.directory / "來源"
        make_images(self.folder)
        self.recipe_path = self.directory / "配方.json"
        save_recipe(self.recipe_path, InspectionRecipe(
            mode="bright", rois=((10, 10, 60, 50),), threshold=127, min_area=4, pixels_per_mm=2.0))
        self.root = Workbench((("AOI 批次檢測", InspectionBatchPane),))
        self.addCleanup(self.root.close)
        self.pane = self.root.nametowidget(self.root.tabs.tabs()[0])
        self.root.update()

    def wait(self):
        """讓背景計算及其選取預覽回到 Tk 執行緒，逾時即判定失敗。"""
        self.root.update()
        deadline = time.monotonic() + 10
        while self.pane.busy and time.monotonic() < deadline:
            self.root.update()
            time.sleep(0.02)
        self.root.update()
        self.assertFalse(self.pane.busy, self.pane.status.get())

    def button(self, caption):
        """依介面文字取得實際可操作按鈕。"""
        button, = (widget for widget, _ in self.pane.controls
                   if widget.winfo_class() == "TButton" and widget.cget("text") == caption)
        return button

    def click(self, caption):
        """從實際按鈕觸發處理並確認工作已完成。"""
        button = self.button(caption)
        self.assertNotIn("disabled", button.state(), caption)
        button.invoke()
        self.wait()

    def export(self, caption, name):
        """透過原生另存對話框的固定輸出路徑驗證匯出事件。"""
        path = self.directory / name
        with patch("tkinter.filedialog.asksaveasfilename", return_value=str(path)):
            self.click(caption)
        self.assertTrue(path.is_file(), self.pane.status.get())
        return path

    def test_batch_selection_both_charts_and_exports(self):
        """亮區配方不需基準圖，批次包含錯誤並能匯出 CSV、標註及兩種圖表。"""
        with patch("tkinter.filedialog.askdirectory", return_value=str(self.folder)):
            self.click("選擇資料夾")
        with patch("tkinter.filedialog.askopenfilename", return_value=str(self.recipe_path)):
            self.click("載入檢測配方")
        self.assertIn("disabled", self.button("選擇基準圖").state())
        self.click("開始批次檢測")
        self.assertEqual(len(self.pane.results), 5)
        self.assertIn("錯誤 2", self.pane.totals.get())
        self.assertIn("0損毀.png", self.pane.detail.get("1.0", tk.END))
        self.pane.table.selection_set("2")
        self.wait()
        self.assertIsNotNone(self.pane.overlay, self.pane.status.get())
        self.assertIsNotNone(self.pane.preview.photo)
        self.assertIn("80 px²", self.pane.detail.get("1.0", tk.END))
        overlay = self.export("匯出選取標註 PNG", "標註.png")
        self.assertEqual(read_image(overlay).shape, (80, 100, 3))
        self.assertEqual(len(read_csv(self.export("匯出彙總 CSV", "彙總.csv"))), 5)
        self.assertEqual(len(read_csv(self.export("匯出量測 CSV", "量測.csv"))), 6)
        self.pane.views.select(1)
        self.root.update()
        histogram = read_image(self.export("匯出圖表 PNG", "分布.png"))
        self.pane.chart_kind.set("逐張區域數趨勢")
        self.pane.show_chart()
        self.root.update()
        self.assertIsNotNone(self.pane.chart.photo)
        trend = read_image(self.export("匯出圖表 PNG", "趨勢.png"))
        self.assertFalse(np.array_equal(histogram, trend))
        self.pane.table.selection_set("4")
        self.wait()
        self.assertIsNone(self.pane.overlay)
        self.assertIn("disabled", self.button("匯出選取標註 PNG").state())

    def test_difference_requires_reference_and_input_changes_clear_results(self):
        """共用差異配方須先選基準圖，切換輸入後不可匯出上一批次。"""
        save_recipe(self.recipe_path, InspectionRecipe(mode="difference", alignment="none", min_area=4))
        with patch("tkinter.filedialog.askdirectory", return_value=str(self.folder)):
            self.click("選擇資料夾")
        with patch("tkinter.filedialog.askopenfilename", return_value=str(self.recipe_path)):
            self.click("載入檢測配方")
        self.assertIn("disabled", self.button("開始批次檢測").state())
        reference = self.directory / "基準.png"
        write_image(reference, np.zeros((80, 100, 3), np.uint8))
        with patch("tkinter.filedialog.askopenfilename", return_value=str(reference)):
            self.click("選擇基準圖")
        self.click("開始批次檢測")
        self.assertTrue(self.pane.results)
        with patch("tkinter.filedialog.askdirectory", return_value=str(self.directory)):
            self.click("選擇資料夾")
        self.assertEqual(self.pane.results, [])
        self.assertIsNone(self.pane.overlay)
        self.assertIn("disabled", self.button("匯出彙總 CSV").state())


if __name__ == "__main__":
    unittest.main()
