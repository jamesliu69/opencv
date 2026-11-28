"""以固定 QR 模組與共用檔案讀寫驗證掃描、標示及 CSV。"""

import csv
import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import Mock, patch

import cv2 as cv
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import qr


# 固定的 QR version 1 模組，避免測試同時依賴當前版本的 encoder。
QR_A = """
111111100010101111111
100000100000101000001
101110101010001011101
101110100000101011101
101110100101101011101
100000100111001000001
111111101010101111111
000000001010000000000
111011111010111000100
011110011111011111100
111110100001001011111
001010011111110100110
101110111111001001000
000000001000001110100
111111101000100101110
100000101000001101000
101110101010101101111
101110100011010011010
101110101101011111001
100000101001110110111
111111101011011001001
"""
QR_B = """
111111101100101111111
100000100100101000001
101110101010101011101
101110101001001011101
101110101110001011101
100000100000001000001
111111101010101111111
000000000110000000000
111100101010010011101
110100000010111110010
011110100010101000011
111001000010110011110
101001111101000111001
000000001010010010111
111111100010011101001
100000100001111100110
101110100011001110011
101110101000010100010
101110101011010001000
100000101001101010100
111111101001100001110
"""


def qr_image(modules=QR_A, *, damaged=False):
    """由固定模組建立有四模組留白的影像；損壞區避開定位標記。"""
    image = np.array([[0 if bit == "1" else 255 for bit in row]
                      for row in modules.split()], np.uint8)
    if damaged:
        image[10:18, 10:21] = 255
    image = cv.copyMakeBorder(image, 4, 4, 4, 4, cv.BORDER_CONSTANT, value=255)
    return cv.resize(image, (232, 232), interpolation=cv.INTER_NEAREST)


def multiple_image(*images):
    """將兩張固定大小的 QR 圖置於相隔留白的同一畫布。"""
    canvas = np.full((312, 584), 255, np.uint8)
    canvas[40:272, 40:272] = images[0]
    canvas[40:272, 312:544] = images[1]
    return canvas


def save_image(path, image):
    """使用記憶體編碼寫入 Unicode 路徑，避免平台 imwrite 路徑差異。"""
    success, encoded = cv.imencode(path.suffix, image)
    if not success:
        raise AssertionError("fixture encoding failed")
    path.write_bytes(encoded.tobytes())


class QRTests(unittest.TestCase):
    """檢查真實解碼及無法由固定圖穩定觸發的 API 邊界。"""

    def test_scan_fixed_images_unicode_paths_and_progress(self):
        """單碼、多碼、空白與損壞檔依序回報，忽略其他格式及子目錄。"""
        with TemporaryDirectory(prefix="QR中文空白 ") as temporary:
            folder = Path(temporary)
            save_image(folder / "1_單碼.png", qr_image())
            save_image(folder / "2_多碼.JPG", multiple_image(qr_image(), qr_image(QR_B)))
            save_image(folder / "3_空白.jpeg", np.full((240, 240), 255, np.uint8))
            (folder / "0_損壞.png").write_bytes(b"not a PNG image")
            (folder / "忽略.bmp").write_bytes(b"not a supported format")
            (folder / "子資料夾.png").mkdir()
            save_image(folder / "子資料夾.png" / "nested.png", qr_image())
            progress = []

            results = qr.scan_folder(folder, on_progress=lambda done, total: progress.append((done, total)))

            self.assertEqual([result.status for result in results],
                             ["read_error", "decoded", "decoded", "not_detected"])
            self.assertEqual(results[1].hits[0].text, "VISION-QR-A")
            self.assertEqual({hit.text for hit in results[2].hits}, {"VISION-QR-A", "VISION-QR-B"})
            self.assertEqual(len(results[2].hits), 2)
            self.assertIn("0_損壞.png", results[0].detail)
            self.assertEqual(progress, [(index, 4) for index in range(5)])
            self.assertEqual(results[1].path, folder / "1_單碼.png")
            for result in results[1:3]:
                for hit in result.hits:
                    self.assertEqual(len(hit.corners), 4)
                    self.assertTrue(all(len(point) == 2 and all(isinstance(v, float) for v in point)
                                        for point in hit.corners))

    def test_real_detected_and_partial_results(self):
        """固定缺損仍可定位；與有效碼同圖時保留兩個框及可讀內容。"""
        with TemporaryDirectory() as temporary:
            folder = Path(temporary)
            save_image(folder / "1.png", qr_image(damaged=True))
            save_image(folder / "2.png", multiple_image(qr_image(QR_B), qr_image(damaged=True)))
            detected, partial = qr.scan_folder(folder)
            self.assertEqual(detected.status, "detected")
            self.assertEqual(len(detected.hits), 1)
            self.assertIsNone(detected.hits[0].text)
            self.assertEqual(partial.status, "partial")
            self.assertEqual(len(partial.hits), 2)
            self.assertEqual({hit.text for hit in partial.hits}, {"VISION-QR-B", None})

    def test_empty_and_invalid_folders(self):
        """空資料夾正常回報零進度，無效入口保留檔案系統錯誤。"""
        with TemporaryDirectory() as temporary:
            folder = Path(temporary)
            progress = []
            self.assertEqual(qr.scan_folder(folder, on_progress=lambda *args: progress.append(args)), [])
            self.assertEqual(progress, [(0, 0)])
            with self.assertRaises(FileNotFoundError):
                qr.scan_folder(folder / "missing")
            file = folder / "file.png"
            file.write_bytes(b"not a folder")
            with self.assertRaises(NotADirectoryError):
                qr.scan_folder(file)

    def test_single_fallback_and_decode_error_keep_corners(self):
        """多碼無結果才走單碼，解碼例外仍保留已偵測的框。"""
        with TemporaryDirectory() as temporary:
            folder = Path(temporary)
            save_image(folder / "fixture.png", qr_image())
            detector = Mock()
            corners = np.array([[[32, 32], [199, 32], [199, 199], [32, 199]]], np.float32)
            detector.detectMulti.return_value = (False, None)
            detector.detect.return_value = (True, corners)
            detector.decodeBytes.return_value = ("中文\nQR".encode(), None)
            with patch.object(qr.cv, "QRCodeDetector", return_value=detector):
                result = qr.scan_folder(folder)[0]
            self.assertEqual(result.status, "decoded")
            self.assertEqual(result.hits[0].text, "中文\nQR")
            detector.decodeBytesMulti.assert_not_called()

            detector.decodeBytes.side_effect = cv.error("fixture decode error")
            with patch.object(qr.cv, "QRCodeDetector", return_value=detector):
                result = qr.scan_folder(folder)[0]
            self.assertEqual(result.status, "detected")
            self.assertEqual(len(result.hits), 1)
            self.assertIn("fixture decode error", result.detail)

    def test_multi_boolean_structured_append_and_non_utf8(self):
        """成功布林值不代表有文字，也不以單碼覆蓋 Structured Append 空項。"""
        with TemporaryDirectory() as temporary:
            folder = Path(temporary)
            save_image(folder / "fixture.png", qr_image())
            detector = Mock()
            one = np.array([[32, 32], [199, 32], [199, 199], [32, 199]], np.float32)
            detector.detectMulti.return_value = (True, np.array([one, one + 240]))
            cases = (
                ((True, (b"", b""), ()), "detected", (None, None)),
                ((True, (b"WHOLE-MESSAGE", b""), ()), "partial", ("WHOLE-MESSAGE", None)),
                ((False, (b"DUPLICATE", b"DUPLICATE"), ()), "decoded", ("DUPLICATE", "DUPLICATE")),
                ((True, (b"VALID", b"\xff"), ()), "partial", ("VALID", None)),
            )
            for decoded, status, texts in cases:
                with self.subTest(decoded=decoded):
                    detector.decodeBytesMulti.return_value = decoded
                    with patch.object(qr.cv, "QRCodeDetector", return_value=detector):
                        result = qr.scan_folder(folder)[0]
                    self.assertEqual(result.status, status)
                    self.assertEqual(tuple(hit.text for hit in result.hits), texts)
                    if status != "decoded":
                        self.assertIn("Structured Append", result.detail)
                    if decoded[1][-1] == b"\xff":
                        self.assertIn("不是有效 UTF-8", result.detail)
            detector.detect.assert_not_called()
            detector.decodeBytes.assert_not_called()

    def test_annotation_copies_input(self):
        """標框不改寫來源，且灰階輸入可輸出彩色標示。"""
        image = np.full((100, 100, 3), 255, np.uint8)
        original = image.copy()
        corners = ((20.0, 20.0), (80.0, 20.0), (80.0, 80.0), (20.0, 80.0))
        result = qr.QRResult(Path("fixture.png"), "partial", (qr.QRHit("文字", corners), qr.QRHit(None, corners)))
        annotated = qr.annotate(image, result)
        np.testing.assert_array_equal(image, original)
        self.assertFalse(np.shares_memory(image, annotated))
        self.assertTrue(np.any(annotated != original))
        self.assertEqual(qr.annotate(image[:, :, 0], result).shape, image.shape)
        empty = qr.QRResult(Path("blank.png"), "not_detected", ())
        np.testing.assert_array_equal(qr.annotate(image, empty), image)

    def test_csv_preserves_text_and_protects_formula_cells(self):
        """真實 CSV 帶 BOM，保留複雜文字與角點並防護不可信字串欄位。"""
        corners = ((1.0, 2.0), (3.0, 2.0), (3.0, 4.0), (1.0, 4.0))
        payloads = ("中文,\"引號\"\n第二行", "=1+1", " +SUM(1,2)", "-1", "@SUM(1,2)",
                    "\tvalue", "\rvalue", "\nvalue", "＝1+1", "'=原始單引號")
        hits = tuple(qr.QRHit(payload, corners) for payload in payloads)
        results = [qr.QRResult(Path("=圖片.png"), "decoded", hits, "@備註"),
                   qr.QRResult(Path("損壞.png"), "read_error", (), "broken")]
        with TemporaryDirectory() as temporary:
            destination = Path(temporary) / "結果.csv"
            qr.export_csv(destination, iter(results))
            self.assertTrue(destination.read_bytes().startswith(b"\xef\xbb\xbf"))
            with destination.open(encoding="utf-8-sig", newline="") as stream:
                rows = list(csv.reader(stream))
            self.assertEqual(len(rows), len(payloads) + 2)
            self.assertEqual(rows[0], ["檔案路徑", "狀態", "QR序號", "文字", "四角座標", "說明"])
            self.assertEqual(rows[1][3], payloads[0])
            self.assertEqual(rows[len(payloads)][3], payloads[-1])
            for row, payload in zip(rows[2:len(payloads)], payloads[1:-1]):
                self.assertEqual(row[3], "'" + payload)
            self.assertTrue(all(row[0] == "'=圖片.png" and row[5] == "'@備註"
                                for row in rows[1:len(payloads) + 1]))
            self.assertEqual(json.loads(rows[1][4]), [list(point) for point in corners])
            self.assertEqual(rows[-1], ["損壞.png", "read_error", "", "", "", "broken"])
            self.assertEqual(results[0].hits[1].text, "=1+1")

    def test_csv_refuses_source_overwrite(self):
        """目的地指向掃描來源時，在寫入前拒絕並保留原始位元組。"""
        with TemporaryDirectory() as temporary:
            source = Path(temporary) / "原圖.png"
            source.write_bytes(b"original image bytes")
            results = [qr.QRResult(source, "read_error", ())]
            with self.assertRaises(ValueError):
                qr.export_csv(source, results)
            self.assertEqual(source.read_bytes(), b"original image bytes")


if __name__ == "__main__":
    unittest.main()
