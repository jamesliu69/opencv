"""以專案圖片驗證整數平移、缺陷座標、ROI 與 AOI 匯出。"""

import csv
from dataclasses import FrozenInstanceError
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import unittest

import cv2 as cv
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from aoi import Region, compare, export_regions


class AoiTests(unittest.TestCase):
    """確認比對保留參考座標且不把平移空白邊界當成缺陷。"""

    @classmethod
    def setUpClass(cls):
        """取固定 256×256 實際紋理，讓配準測試可重現。"""
        source = Path(__file__).resolve().parents[3] / "samples" / "data" / "graf1.png"
        image = cv.imread(str(source), cv.IMREAD_GRAYSCALE)
        if image is None:
            raise AssertionError(f"missing fixture: {source}")
        cls.reference = image[100:356, 200:456].copy()

    def shifted(self, image, dx=7, dy=-5):
        """以已知整數位移建立候選圖，空缺位置使用黑色。"""
        return cv.warpAffine(image, np.float32([[1, 0, dx], [0, 1, dy]]), (256, 256))

    def test_translation_has_no_residual_or_border_defect(self):
        """整數補償應精確消除原圖差異，並忽略沒有有效對應的邊界。"""
        for dx, dy in ((7, -5), (-7, 5), (0, 0)):
            for roi in (None, (16, 16, 224, 224), (0, 0, 256, 256)):
                with self.subTest(shift=(dx, dy), roi=roi):
                    result = compare(
                        self.reference, self.shifted(self.reference, dx, dy), roi, 0, 1
                    )
                    self.assertEqual(result.shift, (dx, dy))
                    self.assertGreater(result.response, 0.8)
                    self.assertEqual(result.regions, ())
                    self.assertEqual(result.overlay.shape, (256, 256, 3))
                    np.testing.assert_array_equal(
                        result.overlay, cv.cvtColor(self.reference, cv.COLOR_GRAY2BGR)
                    )

    def test_exact_defect_area_and_reference_coordinates(self):
        """補償後的 20×20 XOR 缺陷必須保留參考圖外框與 400 像素面積。"""
        damaged = self.reference.copy()
        damaged[70:90, 90:110] ^= 128
        original = self.reference.copy()
        result = compare(self.reference, self.shifted(damaged), (16, 16, 224, 224), 20, 1)
        self.assertEqual(result.shift, (7, -5))
        self.assertEqual(result.regions, (Region(90, 70, 20, 20, 400),))
        np.testing.assert_array_equal(self.reference, original)
        np.testing.assert_array_equal(result.overlay[70, 90], [0, 0, 255])
        with self.assertRaises(FrozenInstanceError):
            result.regions[0].area = 0

    def test_roi_clips_defect_and_annotation(self):
        """ROI 僅計入其內的連通像素，紅框不可畫到 ROI 外。"""
        damaged = self.reference.copy()
        damaged[70:90, 90:110] ^= 128
        result = compare(self.reference, self.shifted(damaged), (100, 80, 50, 50), 20, 1)
        self.assertEqual(result.regions, (Region(100, 80, 10, 10, 100),))
        expected = cv.cvtColor(damaged, cv.COLOR_GRAY2BGR)
        outside_roi = np.ones(self.reference.shape, dtype=bool)
        outside_roi[80:130, 100:150] = False
        np.testing.assert_array_equal(result.overlay[outside_roi], expected[outside_roi])

    def test_threshold_and_min_area_filter_without_changing_pixel_area(self):
        """門檻使用嚴格大於，面積使用包含端點的連通像素數。"""
        damaged = self.reference.copy()
        damaged[70:90, 90:110] ^= 128
        for threshold, min_area in ((128, 1), (20, 401)):
            with self.subTest(threshold=threshold, min_area=min_area):
                result = compare(self.reference, self.shifted(damaged), None, threshold, min_area)
                self.assertEqual(result.regions, ())

    def test_color_channel_difference_is_not_lost_in_grayscale(self):
        """比對所有 BGR 通道，避免只比灰階而漏掉色彩差異。"""
        reference = cv.cvtColor(self.reference, cv.COLOR_GRAY2BGR)
        damaged = reference.copy()
        damaged[70:90, 90:110, 0] ^= 128
        result = compare(reference, self.shifted(damaged), None, 40, 1)
        self.assertEqual(result.regions, (Region(90, 70, 20, 20, 400),))

    def test_invalid_inputs_are_rejected(self):
        """輸入型別、尺寸、ROI 與門檻錯誤皆應產生可提示給使用者的 ValueError。"""
        cases = (
            (self.reference[:-1], None, 20, 1, "same image size"),
            (np.empty((0, 256), np.uint8), None, 20, 1, "non-empty"),
            (self.reference.astype(np.float32), None, 20, 1, "uint8"),
            (np.zeros((256, 256, 4), np.uint8), None, 20, 1, "BGR"),
            (self.reference, (-1, 0, 10, 10), 20, 1, "ROI"),
            (self.reference, (250, 0, 10, 10), 20, 1, "ROI"),
            (self.reference, (0, 0, 0, 10), 20, 1, "ROI"),
            (self.reference, (0, 0, 10.0, 10), 20, 1, "ROI"),
            (self.reference, (0, 0, 10), 20, 1, "ROI"),
            (self.reference, None, -1, 1, "threshold"),
            (self.reference, None, 256, 1, "threshold"),
            (self.reference, None, True, 1, "threshold"),
            (self.reference, None, 20.5, 1, "threshold"),
            (self.reference, None, 20, 0, "min_area"),
            (self.reference, None, 20, 1.5, "min_area"),
        )
        for candidate, roi, threshold, min_area, message in cases:
            with self.subTest(message=message, roi=roi, threshold=threshold, min_area=min_area):
                with self.assertRaisesRegex(ValueError, message):
                    compare(self.reference, candidate, roi, threshold, min_area)
        with self.assertRaisesRegex(ValueError, "at least 16 pixels"):
            compare(self.reference[:8, :8], self.reference[:8, :8], None, 20, 1)

    def test_roi_outside_overlap_is_rejected(self):
        """完全位於平移空缺邊界的 ROI 無法取得對應像素。"""
        with self.assertRaisesRegex(ValueError, "matching overlap"):
            compare(self.reference, self.shifted(self.reference), (250, 0, 6, 256), 20, 1)

    def test_blank_weak_and_large_alignment_are_rejected(self):
        """空白、無共同紋理與超出支援範圍的平移不可回報為正常配準。"""
        blank = np.zeros_like(self.reference)
        with self.assertRaisesRegex(ValueError, "textured"):
            compare(blank, blank, None, 20, 1)
        noise = np.random.default_rng(28).integers(0, 256, self.reference.shape, dtype=np.uint8)
        with self.assertRaisesRegex(ValueError, "alignment"):
            compare(self.reference, noise, None, 20, 1)
        with self.assertRaisesRegex(ValueError, "translation range"):
            compare(self.reference, self.shifted(self.reference, 80, 0), None, 20, 1)
        rotated = cv.warpAffine(
            self.reference, cv.getRotationMatrix2D((128, 128), 5, 1), (256, 256)
        )
        with self.assertRaisesRegex(ValueError, "alignment"):
            compare(self.reference, rotated, None, 20, 1)

    def test_csv_uses_reference_coordinate_columns(self):
        """CSV 經共用 writer 寫入，欄位與畫面外框使用相同座標及像素面積。"""
        damaged = self.reference.copy()
        damaged[70:90, 90:110] ^= 128
        result = compare(self.reference, self.shifted(damaged), None, 20, 1)
        with TemporaryDirectory() as directory:
            destination = Path(directory) / "缺陷.csv"
            export_regions(destination, result)
            with destination.open(encoding="utf-8-sig", newline="") as stream:
                rows = list(csv.reader(stream))
        self.assertEqual(rows, [["x", "y", "width", "height", "area"], ["90", "70", "20", "20", "400"]])


if __name__ == "__main__":
    unittest.main()
