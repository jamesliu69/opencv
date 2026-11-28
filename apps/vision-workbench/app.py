"""OpenCV 影像工作台的操作分頁與啟動入口。"""

from pathlib import Path
import tkinter as tk
from tkinter import filedialog, ttk

import cv2 as cv

import aoi
from annotation_pane import AnnotationPane
import calibration
from inspection_pane import InspectionPane
from inspection_batch_pane import InspectionBatchPane
from processing_pane import ProcessingPane
from image_io import read_image, write_image
import qr
from widgets import (
    CSV_TYPES, IMAGE_TYPES, JSON_TYPES, PNG_TYPES, Pane, Preview, Workbench,
    choose_file, table,
)

# QR 核心狀態對應的介面文字，表格與明細共用。
QR_STATUS = {
    "decoded": "已解碼",
    "partial": "部分解碼",
    "detected": "已偵測，未解碼",
    "not_detected": "未偵測",
    "read_error": "讀取失敗",
}


def paired_previews(parent, left_title, right_title, **left_options):
    """在同一列放置兩個具標題的預覽，供直接比對。"""
    previews = []
    for column, (title, options) in enumerate(((left_title, left_options), (right_title, {}))):
        frame = ttk.Labelframe(parent, text=title, padding=5)
        frame.grid(row=0, column=column, sticky="nsew", padx=(0, 7) if column == 0 else (0, 0))
        image = Preview(frame, **options)
        image.pack(fill="both", expand=True)
        previews.append(image)
        parent.columnconfigure(column, weight=1, uniform="preview")
    parent.rowconfigure(0, weight=1)
    return previews


class QRPane(Pane):
    """以資料夾為批次單位，保留每張圖及各碼的解碼結果。"""

    def __init__(self, parent, executor):
        """建立批次入口、圖片結果表格與選取明細。"""
        super().__init__(parent, executor, "QR 批次解碼", "選擇 PNG 或 JPEG 資料夾，檢視每張圖的解碼結果。")
        self.results = []
        self.folder = None
        row = ttk.Frame(self.form)
        row.pack(fill="x", pady=(0, 10))
        self.pick = self.button(row, "選擇資料夾", self.choose_folder, primary=True)
        self.pick.pack(side="left")
        self.button(row, "匯出 CSV", self.export_results,
                    enabled=lambda: bool(self.results)).pack(side="left", padx=7)
        self.folder_label = tk.StringVar(value="尚未選擇資料夾")
        ttk.Label(self.form, textvariable=self.folder_label, wraplength=335,
                  style="Hint.TLabel").pack(anchor="w", pady=(0, 8))
        self.table = table(self.form, (
            ("file", "檔名", 150), ("status", "狀態", 120), ("count", "碼數", 55),
        ))
        self.table.bind("<<TreeviewSelect>>", self.select_result)
        self.preview = Preview(self.screen)
        self.preview.pack(fill="both", expand=True)
        self.detail = tk.Text(self.screen, wrap="char", height=5, state="disabled", borderwidth=1,
                              relief="solid", background="#f9fbfc", foreground="#162b36")
        self.detail.pack(fill="x", pady=(8, 0))
        self.update_buttons()

    def choose_folder(self):
        """只在選定資料夾後清空上一批次並開始掃描。"""
        selected = filedialog.askdirectory(parent=self, initialdir=self.folder)
        if not selected:
            return
        self.folder = Path(selected)
        self.folder_label.set(selected)
        self.results = []
        self.table.delete(*self.table.get_children())
        self.preview.show(None)
        self.set_detail("")
        self.perform("正在掃描圖片…", lambda: qr.scan_folder(self.folder), self.show_results)

    def show_results(self, results):
        """更新批次表格並預設選取第一張圖片。"""
        self.results = results
        for index, item in enumerate(results):
            self.table.insert("", "end", iid=str(index),
                              values=(item.path.name, QR_STATUS[item.status], len(item.hits)))
        if results:
            self.table.selection_set("0")
            self.select_result()
        else:
            self.status.set("資料夾內沒有 PNG 或 JPEG 圖片。")

    def set_detail(self, text):
        """更新可選取與複製的唯讀解碼明細。"""
        self.detail.configure(state="normal")
        self.detail.delete("1.0", "end")
        self.detail.insert("1.0", text)
        self.detail.configure(state="disabled")

    def select_result(self, _event=None):
        """利用選取列的原始影像標出已找到的每個 QR 四角。"""
        selection = self.table.selection()
        if not selection or not self.results:
            return
        item = self.results[int(selection[0])]
        lines = [f"{item.path.name}　{QR_STATUS[item.status]}"]
        lines.extend(f"{i}. {hit.text if hit.text is not None else '未提供文字'}"
                     for i, hit in enumerate(item.hits, 1))
        if item.detail:
            lines.append(item.detail)
        self.set_detail("\n".join(lines))
        self.preview.show(None)
        if item.status != "read_error":
            try:
                self.preview.show(qr.annotate(read_image(item.path), item))
            except (OSError, ValueError, cv.error) as exc:
                self.status.set(f"無法預覽：{exc}")
                return
        self.status.set(f"已掃描 {len(self.results)} 張圖片。")

    def export_results(self):
        """匯出批次結果，保護該批次的輸入檔案。"""
        self.export("QR解碼.csv", CSV_TYPES, lambda path: qr.export_csv(path, self.results),
                    [item.path for item in self.results])


class AOIPane(Pane):
    """對齊兩張同視角影像並回報指定區域內的差異。"""

    def __init__(self, parent, executor):
        """建立影像輸入、ROI、檢測設定及結果匯出控制。"""
        super().__init__(parent, executor, "AOI 影像差異", "載入固定視角的兩張影像，可在基準圖上拖曳圈選檢查區域。")
        self.ref_path = self.test_path = None
        self.reference = self.candidate = None
        self.result = self.roi = None
        self.threshold = tk.StringVar(value="30")
        self.min_area = tk.StringVar(value="20")
        self.ref_name = tk.StringVar(value="未選擇基準圖")
        self.test_name = tk.StringVar(value="未選擇待測圖")
        self.roi_label = tk.StringVar(value="檢查區域為全圖")

        for title, is_reference, label in (
            ("開啟基準圖", True, self.ref_name), ("開啟待測圖", False, self.test_name),
        ):
            row = ttk.Frame(self.form)
            row.pack(fill="x", pady=(0, 8))
            self.button(row, title, lambda ref=is_reference: self.open_image(ref)).pack(side="left")
            ttk.Label(row, textvariable=label, wraplength=205).pack(side="left", padx=7)
        row = ttk.Frame(self.form)
        row.pack(fill="x", pady=(0, 7))
        for label, variable, limit in (("差異門檻", self.threshold, 255), ("最小面積", self.min_area, 999999)):
            ttk.Label(row, text=label).pack(side="left")
            entry = ttk.Spinbox(row, from_=1, to=limit, textvariable=variable, width=6)
            entry.pack(side="left", padx=(4, 8))
            self.controls.append((entry, lambda: True))
            variable.trace_add("write", self.settings_changed)
        row = ttk.Frame(self.form)
        row.pack(fill="x", pady=(0, 9))
        self.button(row, "清除選區", lambda: self.set_roi(None),
                    enabled=lambda: self.roi is not None).pack(side="left")
        ttk.Label(row, textvariable=self.roi_label).pack(side="left", padx=7)
        row = ttk.Frame(self.form)
        row.pack(fill="x", pady=(0, 9))
        self.compare_button = self.button(row, "開始比對", self.compare_images, primary=True,
                                          enabled=lambda: self.reference is not None and self.candidate is not None)
        self.compare_button.pack(side="left")
        self.button(row, "標記圖", self.export_overlay,
                    enabled=lambda: self.result is not None).pack(side="left", padx=(6, 0))
        self.button(row, "區域 CSV", self.export_report,
                    enabled=lambda: self.result is not None).pack(side="left", padx=(6, 0))
        self.table = table(self.form, (
            ("x", "X", 45), ("y", "Y", 45), ("w", "寬", 45), ("h", "高", 45), ("area", "面積", 65),
        ))
        self.before, self.after_image = paired_previews(
            self.screen, "基準圖／檢查區域", "待測圖／標記結果", on_roi=self.set_roi,
            roi_enabled=lambda: not self.busy,
        )
        self.update_buttons()

    def open_image(self, is_reference):
        """在背景讀入影像，成功後才替換目前的輸入。"""
        path = choose_file(self)
        if not path:
            return

        def loaded(image):
            """保留另一張已載入的影像並清除過期比對結果。"""
            if is_reference:
                self.ref_path, self.reference = path, image
                self.ref_name.set(path.name)
                self.set_roi(None)
            else:
                self.test_path, self.candidate = path, image
                self.test_name.set(path.name)
                self.drop_result()
            self.status.set(f"已讀取 {path.name}")

        self.perform(f"正在讀取 {path.name}…", lambda: read_image(path), loaded)

    def settings_changed(self, *_args):
        """檢測設定改變時撤下過期的結果。"""
        if self.result is not None:
            self.drop_result()
            self.status.set("檢測設定已變更，請重新比對。")

    def drop_result(self):
        """目前輸入已變更，顯示待測原圖並停用結果匯出。"""
        self.result = None
        self.table.delete(*self.table.get_children())
        self.after_image.show(self.candidate)
        self.update_buttons()

    def set_roi(self, roi):
        """採用以基準圖原始像素表示的新選區。"""
        if self.busy:
            return
        self.roi = roi
        self.roi_label.set(f"選區 {roi[2]} × {roi[3]} px" if roi else "檢查區域為全圖")
        self.before.show(self.reference, roi)
        self.drop_result()
        self.status.set("請開始比對。")

    def compare_images(self):
        """使用目前選區與門檻計算差異，失敗時保留待測原圖。"""
        self.drop_result()
        try:
            threshold, min_area = int(self.threshold.get()), int(self.min_area.get())
        except ValueError:
            self.status.set("請輸入整數差異門檻與最小面積。")
            return
        reference, candidate, roi = self.reference, self.candidate, self.roi
        self.perform("正在對齊及找出差異…",
                     lambda: aoi.compare(reference, candidate, roi, threshold, min_area),
                     self.show_result)

    def show_result(self, result):
        """顯示標記與參考圖座標，並開放結果匯出。"""
        self.result = result
        self.after_image.show(result.overlay)
        for region in result.regions:
            self.table.insert("", "end", values=(region.x, region.y, region.width, region.height, region.area))
        dx, dy = result.shift
        self.status.set(f"{len(result.regions)} 個差異區域　位移 ({dx:+.2f}, {dy:+.2f}) px　配準回應 {result.response:.2f}")

    def export_overlay(self):
        """將目前比對的標記影像另存 PNG。"""
        self.export("AOI標記.png", PNG_TYPES, lambda path: write_image(path, self.result.overlay),
                    (self.ref_path, self.test_path))

    def export_report(self):
        """將目前比對的差異區域另存 CSV。"""
        self.export("AOI區域.csv", CSV_TYPES, lambda path: aoi.export_regions(path, self.result),
                    (self.ref_path, self.test_path))


class CalibrationPane(Pane):
    """管理棋盤照片、單相機參數與去畸變預覽。"""

    def __init__(self, parent, executor):
        """建立照片檢查、校正、參數重載與影像匯出操作。"""
        super().__init__(parent, executor, "單相機校正", "使用同一鏡頭、焦距和解析度，準備不同角度的棋盤照片。")
        self.paths = ()
        self.photos = []
        self.board_size = None
        self.result = self.parameters = None
        self.source = self.corrected = None
        self.columns = tk.StringVar(value="9")
        self.rows = tk.StringVar(value="6")
        self.square = tk.StringVar(value="")
        self.photo_label = tk.StringVar(value="尚未選擇棋盤照片")
        row = ttk.Frame(self.form)
        row.pack(fill="x", pady=(0, 7))
        self.button(row, "選擇棋盤照片", self.choose_photos).pack(side="left")
        ttk.Label(row, textvariable=self.photo_label).pack(side="left", padx=6)

        row = ttk.Frame(self.form)
        row.pack(fill="x", pady=(0, 7))
        for label, variable, width in (
            ("內角點寬", self.columns, 4), ("高", self.rows, 4), ("格距 mm", self.square, 6),
        ):
            ttk.Label(row, text=label).pack(side="left")
            entry = ttk.Entry(row, width=width, textvariable=variable)
            entry.pack(side="left", padx=(3, 6))
            self.controls.append((entry, lambda: True))
        self.columns.trace_add("write", self.change_board)
        self.rows.trace_add("write", self.change_board)
        self.square.trace_add("write", self.change_square)

        row = ttk.Frame(self.form)
        row.pack(fill="x", pady=(0, 7))
        self.inspect_button = self.button(row, "檢查照片", self.inspect, enabled=lambda: bool(self.paths))
        self.inspect_button.pack(side="left")
        self.calibrate_button = self.button(row, "計算校正", self.compute, primary=True,
                                            enabled=lambda: bool(self.photos))
        self.calibrate_button.pack(side="left", padx=6)
        self.button(row, "另存參數", self.export_parameters,
                    enabled=lambda: self.parameters is not None).pack(side="left")
        row = ttk.Frame(self.form)
        row.pack(fill="x", pady=(0, 9))
        self.button(row, "載入參數", self.import_parameters).pack(side="left")
        self.apply_button = self.button(row, "校正單張", self.apply,
                                        enabled=lambda: self.parameters is not None)
        self.apply_button.pack(side="left", padx=6)
        self.save_image = self.button(row, "匯出校正圖", self.export_corrected,
                                      enabled=lambda: self.corrected is not None)
        self.save_image.pack(side="left")
        self.table = table(self.form, (
            ("file", "檔名", 112), ("status", "狀態", 133), ("error", "RMS px", 65),
        ))
        self.table.bind("<<TreeviewSelect>>", self.select_photo)
        self.before, self.after_image = paired_previews(self.screen, "原始影像／棋盤角點", "去畸變結果")
        self.update_buttons()

    def choose_photos(self):
        """選取一組棋盤照片，保留原檔並等待檢查。"""
        filenames = filedialog.askopenfilenames(parent=self, filetypes=IMAGE_TYPES)
        if not filenames:
            return
        self.paths = tuple(Path(filename) for filename in filenames)
        self.photo_label.set(f"已選擇 {len(self.paths)} 張照片")
        self.change_board()

    def change_board(self, *_args):
        """棋盤設定改變後，要求重新偵測角點。"""
        self.photos = []
        self.board_size = None
        self.table.delete(*self.table.get_children())
        self.before.show(None)
        self.clear_parameters()
        if self.paths:
            self.status.set("請檢查棋盤照片。")

    def change_square(self, *_args):
        """棋盤格距改變會使舊校正失效，但可重用已偵測的角點。"""
        if self.result is not None:
            self.clear_parameters()
            self.show_photos(self.photos)
            self.status.set("格距已變更，請重新計算校正。")

    def clear_parameters(self):
        """停止匯出舊參數與舊預覽，以免歸因到一組新的棋盤輸入。"""
        self.result = self.parameters = None
        self.source = self.corrected = None
        self.after_image.show(None)
        self.update_buttons()

    def inspect(self):
        """以設定的內角點尺寸檢查輸入照片。"""
        try:
            board_size = (int(self.columns.get()), int(self.rows.get()))
        except ValueError:
            self.status.set("棋盤內角點寬和高須為整數。")
            return
        self.change_board()
        self.board_size = board_size
        paths = self.paths
        self.perform("正在偵測棋盤角點…", lambda: calibration.inspect_images(paths, board_size),
                     self.show_photos)

    def show_photos(self, photos):
        """列出可用照片、排除理由及已計算的逐張誤差。"""
        self.photos = photos
        selection = self.table.selection()
        self.table.delete(*self.table.get_children())
        for index, photo in enumerate(photos):
            error = self.result.errors.get(photo.path) if self.result else None
            self.table.insert("", "end", iid=str(index), values=(
                photo.path.name, photo.issue or "可用", f"{error:.3f}" if error is not None else "—",
            ))
        if photos:
            self.table.selection_set(selection[0] if selection else "0")
            self.select_photo()
        good = sum(not photo.issue for photo in photos)
        summary = f"{good}/{len(photos)} 張可用。"
        if self.result:
            summary += f"　整體重投影 RMS {self.result.rms:.3f} px"
        self.status.set(summary)

    def select_photo(self, _event=None):
        """在選取的照片上顯示檢查角點，並套用目前參數預覽。"""
        selection = self.table.selection()
        if self.busy or not selection or not self.photos:
            return
        photo = self.photos[int(selection[0])]
        self.before.show(None)
        self.after_image.show(None)
        self.source = self.corrected = None
        try:
            image = read_image(photo.path)
            self.before.show(calibration.draw_corners(image, photo, self.board_size))
            if self.parameters is not None and not photo.issue:
                self.set_corrected(photo.path, image, calibration.undistort(image, self.parameters),
                                   show_original=False)
            elif photo.issue:
                self.status.set(photo.issue)
        except (OSError, ValueError, cv.error) as exc:
            self.status.set(f"無法預覽：{exc}")
        self.update_buttons()

    def compute(self):
        """以現有角點與使用者輸入的格距求相機內參。"""
        self.clear_parameters()
        try:
            square_size = float(self.square.get())
        except ValueError:
            self.status.set("請輸入棋盤每格的實際長度，單位為 mm。")
            return
        photos, board_size = self.photos, self.board_size

        def computed(result):
            """保留校正結果並更新照片誤差及去畸變預覽。"""
            self.result, self.parameters = result, result.parameters
            self.show_photos(photos)

        self.perform("正在計算相機校正…", lambda: calibration.calibrate(photos, board_size, square_size),
                     computed)

    def import_parameters(self):
        """讀入之前保存的校正資料，供另一張同解析度影像使用。"""
        path = choose_file(self, JSON_TYPES)
        if not path:
            return

        def loaded(parameters):
            """切換至匯入參數，避免把舊 RMS 顯示在新參數下。"""
            self.clear_parameters()
            self.parameters = parameters
            if self.photos:
                self.show_photos(self.photos)
            width, height = parameters.size
            self.status.set(f"已載入 {path.name}　{width} × {height} px")

        self.perform("正在讀取校正參數…", lambda: calibration.load_parameters(path), loaded)

    def apply(self):
        """將目前的校正參數套用到另一張同解析度圖片。"""
        path = choose_file(self)
        if not path:
            return
        self.source = self.corrected = None
        self.before.show(None)
        self.after_image.show(None)
        parameters = self.parameters

        def correct():
            """背景讀入並去除鏡頭畸變。"""
            image = read_image(path)
            return image, calibration.undistort(image, parameters)

        def applied(images):
            """呈現原圖及校正圖並顯示本次輸入檔名。"""
            self.set_corrected(path, *images)
            self.status.set(f"已校正 {path.name}")

        self.perform("正在校正影像…", correct, applied)

    def set_corrected(self, path, original, corrected, *, show_original=True):
        """更新預覽及匯出所屬來源，避免覆寫該張輸入圖。"""
        self.source, self.corrected = path, corrected
        if show_original:
            self.before.show(original)
        self.after_image.show(corrected)

    def export_parameters(self):
        """將目前參數另存為可重載的 JSON。"""
        self.export("相機校正.json", JSON_TYPES,
                    lambda path: calibration.save_parameters(path, self.parameters), self.paths)

    def export_corrected(self):
        """將最新去畸變結果另存 PNG。"""
        self.export("去畸變.png", PNG_TYPES, lambda path: write_image(path, self.corrected),
                    self.paths + (self.source,))


def create_app():
    """建立同時包含原有功能及新增影像與 AOI 操作的視窗。"""
    return Workbench((
        ("QR 批次解碼", QRPane),
        ("AOI 影像差異", AOIPane),
        ("單相機校正", CalibrationPane),
        ("影像處理", ProcessingPane),
        ("影像標註", AnnotationPane),
        ("AOI 檢測量測", InspectionPane),
        ("AOI 批次報表", InspectionBatchPane),
    ))


def main():
    """從正常入口啟動 Windows 桌面應用。"""
    create_app().mainloop()


if __name__ == "__main__":
    main()
