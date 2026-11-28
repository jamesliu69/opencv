"""驗證標註渲染、歷程及 Tk 分頁的主要操作。"""

from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import time
import tkinter as tk
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from annotation_pane import AnnotationPane
from annotations import Annotation, AnnotationDocument, create_blank_image
from image_io import read_image, write_image


class AnnotationModelTests(unittest.TestCase):
    """確認標註重繪不修改原圖，歷程可往返且輸出尺寸不變。"""

    def test_render_shapes_and_chinese_text_from_original_pixels(self):
        """所有工具都在原圖座標渲染，填滿形狀及繁體中文可寫進 PNG 像素。"""
        original = np.zeros((120, 160, 3), dtype=np.uint8)
        document = AnnotationDocument(original)
        shapes = (
            Annotation("freehand", ((5, 5), (15, 15)), (255, 0, 0), 2),
            Annotation("line", ((20, 5), (40, 20)), (0, 255, 0), 2),
            Annotation("arrow", ((45, 5), (65, 20)), (0, 0, 255), 2),
            Annotation("rectangle", ((70, 5), (95, 30)), (20, 40, 220), 2, True),
            Annotation("ellipse", ((100, 5), (125, 30)), (0, 220, 220), 2),
            Annotation("polygon", ((130, 5), (155, 5), (145, 30)), (220, 0, 220), 2, True),
            Annotation("text", ((5, 50),), (255, 255, 255), 2, text="繁體中文"),
        )
        for shape in shapes:
            document.add(shape)

        rendered = document.render()

        self.assertEqual(rendered.shape, original.shape)
        self.assertGreater(np.count_nonzero(rendered), 0)
        np.testing.assert_array_equal(original, np.zeros_like(original))
        np.testing.assert_array_equal(rendered[15, 80], [20, 40, 220])
        self.assertGreater(np.count_nonzero(rendered[45:, :]), 0)

    def test_undo_redo_clear_and_new_branch(self):
        """清除可復原，新增分支會移除已捨棄的重做狀態。"""
        document = AnnotationDocument(np.zeros((30, 40, 3), dtype=np.uint8))
        first = Annotation("line", ((1, 1), (8, 8)), (0, 0, 255), 1)
        second = Annotation("rectangle", ((10, 10), (20, 20)), (0, 255, 0), 1)
        replacement = Annotation("arrow", ((1, 20), (8, 20)), (255, 0, 0), 1)
        document.add(first)
        document.add(second)
        document.clear()
        self.assertEqual(document.annotations, ())
        self.assertTrue(document.undo())
        self.assertEqual(document.annotations, (first, second))
        self.assertTrue(document.undo())
        self.assertEqual(document.annotations, (first,))
        self.assertTrue(document.redo())
        self.assertEqual(document.annotations, (first, second))
        self.assertTrue(document.undo())
        document.add(replacement)
        self.assertFalse(document.can_redo)
        self.assertEqual(document.annotations, (first, replacement))

    def test_blank_image_validation_and_annotation_validation(self):
        """空白影像與座標輸入須在配置記憶體或渲染之前通過檢查。"""
        blank = create_blank_image(20, 10)
        self.assertEqual(blank.shape, (10, 20, 3))
        self.assertEqual(int(blank.sum()), 0)
        for width, height in ((0, 10), (10, -1), (True, 10), (10000, 10000)):
            with self.subTest(size=(width, height)), self.assertRaises(ValueError):
                create_blank_image(width, height)
        document = AnnotationDocument(blank)
        with self.assertRaisesRegex(ValueError, "座標"):
            document.add(Annotation("line", ((1.5, 2), (3, 4)), (0, 0, 255), 1))


class AnnotationPaneTests(unittest.TestCase):
    """透過實際 Tk 畫布和檔案對話框檢查主要使用流程。"""

    def setUp(self):
        """建立可互動的標註分頁和暫存輸出位置。"""
        try:
            self.root = tk.Tk()
        except tk.TclError as exc:
            self.skipTest(f"Tk 視窗無法啟動：{exc}")
        self.root.geometry("1080x720")
        self.executor = ThreadPoolExecutor(max_workers=1)
        self.root.protocol("WM_DELETE_WINDOW", self.root.destroy)
        self.pane = AnnotationPane(self.root, self.executor)
        self.pane.pack(fill="both", expand=True)
        self.root.update()
        self.temp = TemporaryDirectory()
        self.addCleanup(self.root.destroy)
        self.addCleanup(self.executor.shutdown, wait=True)
        self.addCleanup(self.temp.cleanup)
        self.directory = Path(self.temp.name)

    def drag(self, start, end):
        """以目前預覽比例換算事件位置並實際拖曳標註。"""
        left, top, sx, sy = self.pane.preview.placement
        first = (round(left + start[0] * sx), round(top + start[1] * sy))
        last = (round(left + end[0] * sx), round(top + end[1] * sy))
        mapped = (
            self.pane.preview.image_point(SimpleNamespace(x=first[0], y=first[1])),
            self.pane.preview.image_point(SimpleNamespace(x=last[0], y=last[1])),
        )
        self.pane.preview.event_generate("<ButtonPress-1>", x=first[0], y=first[1])
        self.pane.preview.event_generate("<B1-Motion>", x=last[0], y=last[1])
        self.pane.preview.event_generate("<ButtonRelease-1>", x=last[0], y=last[1])
        self.root.update()
        return mapped

    def wait_for_load(self):
        """更新 Tk 事件迴圈，直到背景讀取完成或逾時。"""
        deadline = time.monotonic() + 10
        while self.pane.busy and time.monotonic() < deadline:
            self.root.update()
            time.sleep(0.01)
        self.root.update()
        self.assertFalse(self.pane.busy, self.pane.status.get())

    def test_blank_draw_preview_undo_redo_and_png_export(self):
        """建立空白影像、拖曳填滿矩形、復原重做並檢查 PNG。"""
        self.pane.blank_width.set("160")
        self.pane.blank_height.set("100")
        self.pane.new_blank()
        self.root.update()
        self.pane.tool.set("矩形")
        self.pane.fill.set(True)
        self.pane.color_bgr = (12, 34, 220)
        mapped = self.drag((20, 15), (80, 65))

        annotation, = self.pane.document.annotations
        rendered = self.pane.document.render()
        self.assertEqual(annotation.kind, "rectangle")
        self.assertEqual(annotation.points, mapped)
        self.assertEqual(rendered.shape, (100, 160, 3))
        self.assertTrue(np.array_equal(rendered[40, 50], [12, 34, 220]))
        self.assertGreater(len(self.pane.preview.find_all()), 1)
        self.pane.undo()
        self.assertEqual(self.pane.document.annotations, ())
        self.pane.redo()
        self.assertEqual(len(self.pane.document.annotations), 1)

        target = self.directory / "標註結果.png"
        with patch("tkinter.filedialog.asksaveasfilename", return_value=str(target)):
            self.pane.save_png()
        saved = read_image(target)
        self.assertEqual(saved.shape, (100, 160, 3))
        np.testing.assert_array_equal(saved[40, 50], [12, 34, 220])
        self.pane.clear()
        self.assertEqual(self.pane.document.annotations, ())
        self.pane.undo()
        self.assertEqual(len(self.pane.document.annotations), 1)

    def test_filled_polygon_clicks_update_live_preview_before_completion(self):
        """多邊形點選期間持續預覽填滿區域，完成後可在原圖像素看到結果。"""
        self.pane.blank_width.set("120")
        self.pane.blank_height.set("100")
        self.pane.new_blank()
        self.root.update()
        self.pane.tool.set("多邊形")
        self.pane.fill.set(True)
        self.pane.color_bgr = (30, 180, 40)
        left, top, sx, sy = self.pane.preview.placement
        for x, y in ((20, 20), (90, 20), (60, 80)):
            self.pane.preview.event_generate(
                "<ButtonPress-1>", x=round(left + x * sx), y=round(top + y * sy)
            )
            self.pane.preview.event_generate(
                "<ButtonRelease-1>", x=round(left + x * sx), y=round(top + y * sy)
            )
            self.root.update()
        self.assertTrue(self.pane.preview.draft_open)
        self.assertEqual(self.pane.document.annotations, ())
        self.pane.finish_polygon()
        self.assertEqual(self.pane.document.annotations[0].kind, "polygon")
        np.testing.assert_array_equal(self.pane.document.render()[40, 55], [30, 180, 40])

    def test_open_and_export_cannot_overwrite_original_source(self):
        """開啟現有圖片後，另存對話框選到來源路徑會維持來源位元不變。"""
        source = self.directory / "來源.png"
        write_image(source, np.full((25, 40, 3), 73, dtype=np.uint8))
        original = source.read_bytes()
        with patch("tkinter.filedialog.askopenfilename", return_value=str(source)):
            self.pane.open_image()
        self.wait_for_load()
        self.assertEqual(self.pane.document.original.shape, (25, 40, 3))
        self.pane.tool.set("直線")
        self.pane.color_bgr = (0, 0, 255)
        self.drag((4, 4), (30, 20))

        with (patch("tkinter.filedialog.asksaveasfilename", return_value=str(source)),
              patch("tkinter.messagebox.showerror") as show_error):
            self.pane.save_png()
            show_error.assert_called_once()
        self.assertEqual(source.read_bytes(), original)

        wrong_extension = self.directory / "錯誤副檔名.jpg"
        with (patch("tkinter.filedialog.asksaveasfilename", return_value=str(wrong_extension)),
              patch("tkinter.messagebox.showerror") as show_error):
            self.pane.save_png()
            show_error.assert_called_once()
        self.assertFalse(wrong_extension.exists())


if __name__ == "__main__":
    unittest.main()
