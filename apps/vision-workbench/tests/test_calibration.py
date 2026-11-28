"""以現有棋盤樣本及退化資料驗證校正核心，不操作相機或桌面介面。"""

from dataclasses import replace
import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import unittest

import cv2 as cv
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from calibration import (
    BoardPhoto, CalibrationParameters, calibrate, draw_corners, inspect_images,
    load_parameters, save_parameters, undistort,
)
from image_io import read_image, write_image


class CalibrationTests(unittest.TestCase):
    """將 left01、left02 保留為校正外驗證，其餘 11 張估計相機參數。"""

    @classmethod
    def setUpClass(cls):
        """僅偵測並校正一次，讓各項驗證共用相同的樣本與求解結果。"""
        cls.board = (9, 6)
        cls.data = Path(__file__).resolve().parents[3] / "samples" / "data"
        cls.paths = sorted(cls.data.glob("left??.jpg"))
        cls.photos = inspect_images(cls.paths, cls.board)
        cls.training = [photo for photo in cls.photos if photo.path.name not in {"left01.jpg", "left02.jpg"}]
        cls.result = calibrate(cls.training, cls.board, 1.0)

    def test_sample_detection_and_error(self):
        """既有 13 張影像皆可偵測，11 張訓練誤差以逐角點 RMS 計算。"""
        self.assertEqual(len(self.photos), 13)
        self.assertTrue(all(not photo.issue and photo.size == (640, 480) for photo in self.photos))
        self.assertEqual(len(self.training), 11)
        self.assertEqual(len(self.result.errors), 11)
        self.assertLess(self.result.rms, 1.0)
        self.assertLess(max(self.result.errors.values()), 1.0)

    def test_held_out_reprojection(self):
        """保留照片只估計外參，投影與偵測角點均攤平成 N×2 後計算誤差。"""
        objects = np.zeros((54, 3), np.float32)
        objects[:, :2] = np.indices(self.board).T.reshape(-1, 2)
        parameters = self.result.parameters
        for photo in self.photos[:2]:
            with self.subTest(photo=photo.path.name):
                found, rotation, translation = cv.solvePnP(
                    objects, photo.corners, parameters.camera_matrix, parameters.dist_coeffs
                )
                self.assertTrue(found)
                projected, _ = cv.projectPoints(
                    objects, rotation, translation, parameters.camera_matrix, parameters.dist_coeffs
                )
                delta = projected.reshape(-1, 2) - photo.corners.reshape(-1, 2)
                error = float(np.sqrt(np.mean(np.sum(delta ** 2, axis=1))))
                self.assertLess(error, 1.0)

    def test_json_roundtrip_and_undistortion(self):
        """Unicode 路徑匯出重載保留數值，同尺寸去畸變不裁圖。"""
        original = read_image(self.photos[0].path)
        preserved = original.copy()
        with TemporaryDirectory() as directory:
            destination = Path(directory) / "相機參數.json"
            save_parameters(destination, self.result.parameters)
            loaded = load_parameters(destination)
            self.assertEqual(loaded.size, (640, 480))
            np.testing.assert_array_equal(loaded.camera_matrix, self.result.parameters.camera_matrix)
            np.testing.assert_array_equal(loaded.dist_coeffs, self.result.parameters.dist_coeffs)
            corrected = undistort(original, loaded)
        self.assertEqual(corrected.shape, original.shape)
        self.assertFalse(np.array_equal(corrected, original))
        np.testing.assert_array_equal(original, preserved)

    def test_preview_preserves_source(self):
        """角點只畫在副本，無角點的影像也能安全預覽。"""
        photo = self.photos[0]
        image = read_image(photo.path)
        preserved = image.copy()
        preview = draw_corners(image, photo, self.board)
        self.assertEqual(preview.shape, image.shape)
        self.assertFalse(np.array_equal(preview, image))
        np.testing.assert_array_equal(image, preserved)
        blank = replace(photo, corners=None, issue="未找到棋盤")
        np.testing.assert_array_equal(draw_corners(image, blank, self.board), image)

    def test_bad_files_and_resolution_selection(self):
        """壞檔與少數尺寸有明確原因，第一張的尺寸不會壓過多數有效照片。"""
        with TemporaryDirectory() as directory:
            root = Path(directory)
            small = root / "小圖.png"
            image = read_image(self.photos[0].path)
            write_image(small, cv.resize(image, (320, 240)))
            corrupt = root / "壞圖.png"
            corrupt.write_bytes(b"not an image")
            blank = root / "空白.png"
            write_image(blank, np.zeros((480, 640, 3), np.uint8))
            photos = inspect_images(
                [small, self.paths[1], self.paths[2], corrupt, blank, root / "missing.png"], self.board
            )
        self.assertIsNotNone(photos[0].corners)
        self.assertIn("解析度", photos[0].issue)
        self.assertEqual([photo.issue for photo in photos[1:3]], ["", ""])
        self.assertTrue(all(photo.issue for photo in photos[3:]))
        self.assertIsNone(photos[3].size)
        self.assertEqual(photos[4].size, (640, 480))

    def test_resolution_tie_uses_first_detected_size(self):
        """有效尺寸同票時採第一張，避免檢查順序產生未定義結果。"""
        with TemporaryDirectory() as directory:
            small = Path(directory) / "small.png"
            write_image(small, cv.resize(read_image(self.paths[0]), (320, 240)))
            photos = inspect_images([small, self.paths[1]], self.board)
        self.assertEqual(photos[0].issue, "")
        self.assertIn("解析度", photos[1].issue)

    def test_invalid_calibration_inputs(self):
        """拒絕不足照片、混合尺寸、錯誤棋盤與非法格長。"""
        with self.assertRaisesRegex(ValueError, "至少需要"):
            calibrate(self.training[:4], self.board, 1.0)
        mixed = [replace(self.training[0], size=(320, 240))] + self.training[1:]
        with self.assertRaisesRegex(ValueError, "相同解析度"):
            calibrate(mixed, self.board, 1.0)
        for board in ((0, 6), (2, 6), (9, True), (101, 6)):
            with self.subTest(board=board), self.assertRaises(ValueError):
                inspect_images([], board)
        for length in (0, -1, float("nan"), float("inf"), True, "1"):
            with self.subTest(length=length), self.assertRaises(ValueError):
                calibrate(self.training, self.board, length)
        invalid = replace(self.training[0], corners=np.zeros((1, 2)))
        with self.assertRaisesRegex(ValueError, "角點數量或形狀"):
            calibrate([invalid] + self.training[1:], self.board, 1.0)

    def test_repeated_and_frontoparallel_views(self):
        """近重複照片及只有正視平移的棋盤無法提供可靠內參約束。"""
        repeated = [replace(self.training[0], path=Path(f"repeat{index}.jpg")) for index in range(5)]
        with self.assertRaisesRegex(ValueError, "重複"):
            calibrate(repeated, self.board, 1.0)
        grid = np.indices(self.board).T.reshape(-1, 2).astype(np.float32)
        frontal = [
            BoardPhoto(Path(f"frontal{index}.jpg"), (640, 480),
                       (grid * 25 + [100 + index * 8, 100 + index * 4]).astype(np.float32).reshape(-1, 1, 2))
            for index in range(5)
        ]
        with self.assertRaisesRegex(ValueError, "退化"):
            calibrate(frontal, self.board, 1.0)

    def test_invalid_parameter_documents(self):
        """拒絕錯誤版本、尺寸、非數值、非有限值與不符模型的矩陣係數。"""
        valid = {
            "version": 1, "size": [640, 480],
            "camera_matrix": self.result.parameters.camera_matrix.tolist(),
            "dist_coeffs": self.result.parameters.dist_coeffs.tolist(),
        }
        variants = [
            {**valid, "version": True}, {**valid, "version": 2},
            {**valid, "size": [640.0, 480]}, {**valid, "size": [640, 0]},
            {**valid, "size": [True, 480]}, {**valid, "unknown": 1},
            {**valid, "camera_matrix": [[1, 0], [0, 1]]},
            {**valid, "camera_matrix": [[-1, 0, 320], [0, 1, 240], [0, 0, 1]]},
            {**valid, "camera_matrix": [[1, 2, 320], [0, 1, 240], [0, 0, 1]]},
            {**valid, "dist_coeffs": [0, 0, 0]},
            {**valid, "dist_coeffs": [0, 0, 0, float("nan")]},
            {**valid, "dist_coeffs": [0, 0, 0, True]},
            {**valid, "dist_coeffs": [0, 0, 0, "1"]},
            {"version": 1}, [],
        ]
        with TemporaryDirectory() as directory:
            path = Path(directory) / "invalid.json"
            for document in variants:
                with self.subTest(document=document):
                    path.write_text(json.dumps(document), encoding="utf-8")
                    with self.assertRaises(ValueError):
                        load_parameters(path)
            path.write_text("not json", encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "JSON"):
                load_parameters(path)
            path.write_text('{"version": 2, "version": 1}', encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "重複欄位"):
                load_parameters(path)
            path.write_bytes(b"\xff")
            with self.assertRaisesRegex(ValueError, "UTF-8"):
                load_parameters(path)

    def test_invalid_parameters_do_not_replace_existing_file(self):
        """無效模型在寫入前即拒絕，既有匯出檔維持原內容。"""
        with TemporaryDirectory() as directory:
            path = Path(directory) / "parameters.json"
            path.write_text("preserve", encoding="utf-8")
            invalid = CalibrationParameters((640, 480), np.eye(2), np.zeros(5))
            with self.assertRaises(ValueError):
                save_parameters(path, invalid)
            self.assertEqual(path.read_text(encoding="utf-8"), "preserve")

    def test_undistortion_rejects_size_mismatch(self):
        """不同解析度或空白陣列不得誤用內參。"""
        for image in (np.zeros((240, 320, 3), np.uint8), np.zeros((0, 640, 3), np.uint8), None):
            with self.subTest(shape=getattr(image, "shape", None)), self.assertRaisesRegex(ValueError, "解析度"):
                undistort(image, self.result.parameters)


if __name__ == "__main__":
    unittest.main()
