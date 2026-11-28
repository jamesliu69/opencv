"""使用棋盤內角點估計一般針孔相機參數，並以相同解析度執行去畸變。

至少需要五個不同視角；實拍建議提供 10–20 張涵蓋畫面各處、不同傾角與
距離的清晰照片，固定焦距及對焦。幾何檢查只能排除重複或明顯退化資料，
低重投影誤差仍不代表鏡頭模型適合所有實拍情境。
"""

from collections import Counter
from dataclasses import dataclass, replace
import json
from numbers import Real
from pathlib import Path

import cv2 as cv
import numpy as np

from image_io import read_image, write_text


@dataclass(frozen=True)
class BoardPhoto:
    """保存原始檔名、像素尺寸及 N×1×2 內角點；issue 非空表示排除原因。"""

    path: Path
    size: tuple[int, int] | None
    corners: np.ndarray | None
    issue: str = ""


@dataclass(frozen=True)
class CalibrationParameters:
    """保存校正適用尺寸、3×3 相機矩陣及 OpenCV 標準畸變係數。"""

    size: tuple[int, int]
    camera_matrix: np.ndarray
    dist_coeffs: np.ndarray


@dataclass(frozen=True)
class CalibrationResult:
    """保存相機參數、整體 RMS 與各照片以像素表示的重投影 RMS。"""

    parameters: CalibrationParameters
    rms: float
    errors: dict[Path, float]


def _board_size(board_size):
    """確認內角點欄列數符合棋盤偵測器可接受的範圍。"""
    if (
        not isinstance(board_size, tuple)
        or len(board_size) != 2
        or any(type(value) is not int or not 3 <= value <= 100 for value in board_size)
    ):
        raise ValueError("棋盤內角點欄、列數須為 3–100 的整數")
    return board_size


def inspect_images(paths, board_size: tuple[int, int]) -> list[BoardPhoto]:
    """偵測角點並選成功照片最多的尺寸；同票採第一個，避免壞檔決定尺寸。"""
    board_size = _board_size(board_size)
    photos = []
    for source in paths:
        path = Path(source)
        try:
            gray = read_image(path, cv.IMREAD_GRAYSCALE)
        except (OSError, ValueError) as exc:
            photos.append(BoardPhoto(path, None, None, f"無法讀取影像：{exc}"))
            continue
        size = (gray.shape[1], gray.shape[0])
        try:
            found, corners = cv.findChessboardCorners(
                gray, board_size, cv.CALIB_CB_ADAPTIVE_THRESH | cv.CALIB_CB_NORMALIZE_IMAGE
            )
            if found:
                cv.cornerSubPix(
                    gray, corners, (5, 5), (-1, -1),
                    (cv.TERM_CRITERIA_EPS | cv.TERM_CRITERIA_COUNT, 40, 0.001),
                )
        except cv.error:
            found, corners = False, None
        photos.append(BoardPhoto(
            path, size, corners if found else None,
            "" if found else "未找到完整棋盤內角點；請確認欄列數、清晰度與棋盤邊界",
        ))

    counts = Counter(photo.size for photo in photos if not photo.issue)
    if counts:
        selected = counts.most_common(1)[0][0]
        photos = [
            replace(photo, issue=f"解析度 {photo.size[0]}×{photo.size[1]} 與採用的 "
                    f"{selected[0]}×{selected[1]} 不同，已排除")
            if photo.size is not None and photo.size != selected and not photo.issue
            else photo
            for photo in photos
        ]
    return photos


def draw_corners(image, photo: BoardPhoto, board_size: tuple[int, int]) -> np.ndarray:
    """在副本疊上已偵測的棋盤角點，保留原始影像供校正或匯出使用。"""
    board_size = _board_size(board_size)
    if not isinstance(image, np.ndarray) or image.size == 0 or image.ndim not in (2, 3):
        raise ValueError("角點預覽需要非空白影像")
    if photo.size is not None and image.shape[1::-1] != photo.size:
        raise ValueError("預覽影像解析度與角點資料不同")
    preview = cv.cvtColor(image, cv.COLOR_GRAY2BGR) if image.ndim == 2 else image.copy()
    if photo.corners is not None:
        corners = _corners(photo, board_size)
        cv.drawChessboardCorners(preview, board_size, corners, True)
    return preview


def _corners(photo, board_size):
    """確認角點數量及座標有效，轉為 OpenCV 校正接受的陣列形狀。"""
    points = _numbers(photo.corners, "角點")
    count = board_size[0] * board_size[1]
    if points.shape not in ((count, 2), (count, 1, 2)):
        raise ValueError(f"{photo.path.name} 的棋盤角點數量或形狀不符")
    points = points.reshape(-1, 1, 2)
    if photo.size is None or np.any(points < 0) or np.any(points >= photo.size):
        raise ValueError(f"{photo.path.name} 的棋盤角點超出影像範圍")
    return points.astype(np.float32)


def _check_views(points, board_size, size):
    """排除近重複角點，及不足以提供五個獨立內參約束的平面視角。"""
    constraints = []
    grid = np.indices(board_size).T.reshape(-1, 2).astype(np.float32)
    for index, corners in enumerate(points):
        flat = corners.reshape(-1, 2).astype(np.float64)
        for previous in points[:index]:
            other = previous.reshape(-1, 2)
            if min(np.sqrt(np.mean(np.sum((flat - order) ** 2, axis=1)))
                   for order in (other, other[::-1])) < 1.0:
                raise ValueError("照片包含重複或幾乎相同的棋盤視角，請移除後重新校正")
        normalized = (flat - np.asarray(size) / 2) / max(size)
        homography, _ = cv.findHomography(grid, normalized, 0)
        if homography is None:
            raise ValueError("棋盤角點退化，無法計算校正視角")
        first, second = homography[:, 0], homography[:, 1]
        rows = np.stack((
            _constraint(first, second),
            _constraint(first, first) - _constraint(second, second),
        ))
        lengths = np.linalg.norm(rows, axis=1, keepdims=True)
        if not np.all(np.isfinite(rows)) or np.any(lengths == 0):
            raise ValueError("棋盤角點退化，無法計算校正視角")
        constraints.extend(rows / lengths)
    singular = np.linalg.svd(constraints, compute_uv=False)
    # 僅拒絕幾乎缺少獨立約束的視角；此門檻不保證實拍覆蓋範圍或品質。
    if singular[-2] < singular[0] * 1e-4:
        raise ValueError("棋盤視角退化，請加入不同傾角與距離的照片")


def _constraint(first, second):
    """將 homography 兩欄的正交或等長關係展開成六個內參約束係數。"""
    return np.array([
        first[0] * second[0], first[0] * second[1] + first[1] * second[0],
        first[1] * second[1], first[2] * second[0] + first[0] * second[2],
        first[2] * second[1] + first[1] * second[2], first[2] * second[2],
    ])


def calibrate(photos, board_size: tuple[int, int], square_size: float) -> CalibrationResult:
    """用至少五個有效且不同的棋盤視角估計內參，格長僅決定外參的單位。"""
    board_size = _board_size(board_size)
    if (isinstance(square_size, bool) or not isinstance(square_size, Real)
            or not np.isfinite(square_size) or square_size <= 0):
        raise ValueError("棋盤格長須為有限的正數，並與實際棋盤使用相同單位")
    usable = [photo for photo in photos if not photo.issue and photo.corners is not None]
    if len(usable) < 5:
        raise ValueError("至少需要 5 張可用且不同視角的棋盤照片；建議拍攝 10–20 張")
    size = usable[0].size
    if size is None or any(photo.size != size for photo in usable):
        raise ValueError("校正照片須具有相同解析度，請先重新檢查照片")
    _size(size)
    points = [_corners(photo, board_size) for photo in usable]
    _check_views(points, board_size, size)
    objects = np.zeros((board_size[0] * board_size[1], 3), np.float32)
    with np.errstate(over="ignore", under="ignore", invalid="ignore"):
        objects[:, :2] = np.indices(board_size).T.reshape(-1, 2) * square_size
    if not np.all(np.isfinite(objects)) or objects[1, 0] <= 0:
        raise ValueError("棋盤格長超出可計算範圍")
    try:
        rms, matrix, distortion, rotations, translations = cv.calibrateCamera(
            [objects] * len(points), points, size, None, None
        )
    except cv.error as exc:
        raise ValueError("校正失敗，請確認棋盤尺寸及照片的角度與清晰度") from exc
    parameters = _parameters(CalibrationParameters(size, matrix, distortion.ravel()))
    if not np.isfinite(rms):
        raise ValueError("校正未得到有限的重投影誤差，請更換照片")
    errors = {}
    for photo, corners, rotation, translation in zip(usable, points, rotations, translations):
        projected, _ = cv.projectPoints(objects, rotation, translation, matrix, distortion)
        delta = projected.reshape(-1, 2) - corners.reshape(-1, 2)
        errors[photo.path] = float(np.sqrt(np.mean(np.sum(delta ** 2, axis=1))))
    return CalibrationResult(parameters, float(rms), errors)


def _size(size):
    """驗證以寬、高表示的正整數像素尺寸。"""
    if (not isinstance(size, (tuple, list)) or len(size) != 2
            or any(type(value) is not int or not 0 < value <= 2147483647 for value in size)):
        raise ValueError("影像尺寸須為兩個正整數，依序為寬、高")
    return tuple(size)


def _numbers(value, label):
    """拒絕字串、布林值、複數及非有限座標，避免參數檔隱性轉型。"""
    try:
        raw = np.asarray(value, dtype=object)
        if any(not isinstance(item, Real) or isinstance(item, (bool, np.bool_)) for item in raw.flat):
            raise ValueError
        array = raw.astype(np.float64)
    except (TypeError, ValueError, OverflowError) as exc:
        raise ValueError(f"{label} 須為有限數值陣列") from exc
    if not np.all(np.isfinite(array)):
        raise ValueError(f"{label} 須為有限數值陣列")
    return array


def _parameters(parameters):
    """驗證一般 OpenCV 針孔模型的矩陣、係數與適用影像尺寸。"""
    size = _size(parameters.size)
    matrix = _numbers(parameters.camera_matrix, "相機矩陣")
    distortion = _numbers(parameters.dist_coeffs, "畸變係數")
    if (matrix.shape != (3, 3) or matrix[0, 0] <= 0 or matrix[1, 1] <= 0
            or not np.allclose(matrix[2], [0, 0, 1], rtol=0, atol=1e-12)
            or matrix[0, 1] != 0 or matrix[1, 0] != 0):
        raise ValueError("相機矩陣須為有效的 3×3 零偏斜針孔模型，焦距須為正數")
    if (distortion.ndim not in (1, 2) or distortion.size not in (4, 5, 8, 12, 14)
            or distortion.ndim == 2 and 1 not in distortion.shape):
        raise ValueError("畸變係數須為 4、5、8、12 或 14 個數值的一維向量")
    return CalibrationParameters(size, matrix, distortion.ravel())


def save_parameters(destination, parameters: CalibrationParameters):
    """將已驗證的相機模型以版本化 JSON 原子寫入 UTF-8 檔案。"""
    parameters = _parameters(parameters)
    write_text(destination, json.dumps({
        "version": 1,
        "size": list(parameters.size),
        "camera_matrix": parameters.camera_matrix.tolist(),
        "dist_coeffs": parameters.dist_coeffs.tolist(),
    }, ensure_ascii=False, indent=2, allow_nan=False) + "\n")


def _json_fields(pairs):
    """拒絕重複 JSON 欄位，避免較後內容靜默覆蓋同名參數。"""
    document = dict(pairs)
    if len(document) != len(pairs):
        raise ValueError("參數檔含有重複欄位")
    return document


def load_parameters(path) -> CalibrationParameters:
    """讀取版本 1 JSON，拒絕缺欄、額外欄位及無效數值或矩陣。"""
    try:
        document = json.loads(Path(path).read_text(encoding="utf-8"), object_pairs_hook=_json_fields)
    except (UnicodeError, json.JSONDecodeError) as exc:
        raise ValueError("參數檔須為有效的 UTF-8 JSON") from exc
    if (not isinstance(document, dict)
            or set(document) != {"version", "size", "camera_matrix", "dist_coeffs"}
            or type(document["version"]) is not int or document["version"] != 1):
        raise ValueError("參數檔格式或版本不符，請使用本工具匯出的 JSON")
    return _parameters(CalibrationParameters(
        document["size"], document["camera_matrix"], document["dist_coeffs"]
    ))


def undistort(image, parameters: CalibrationParameters) -> np.ndarray:
    """使用原相機矩陣去畸變並保留尺寸；拒絕套用到不同解析度的影像。"""
    parameters = _parameters(parameters)
    if (not isinstance(image, np.ndarray) or image.size == 0 or image.ndim not in (2, 3)
            or image.shape[1::-1] != parameters.size):
        raise ValueError(f"待校正影像須與參數解析度 {parameters.size[0]}×{parameters.size[1]} 相同")
    return cv.undistort(image, parameters.camera_matrix, parameters.dist_coeffs)
