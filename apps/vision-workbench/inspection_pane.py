"""AOI 配方、拖曳檢區與單張量測的桌面操作介面。"""

import tkinter as tk
from tkinter import ttk

from image_io import read_image, write_image
from inspection import (
    InspectionRecipe, export_findings, export_ruler, inspect_image, load_recipe, ruler_length,
    save_recipe, zones_overlap,
)
from widgets import CSV_TYPES, JSON_TYPES, PNG_TYPES, Pane, Preview, choose_file, table

# 顯示文字與配方識別值一一對應，不因介面語言改變檔案內容。
MODES = {"基準差異": "difference", "亮區": "bright", "暗區": "dark"}
ALIGNMENTS = {"整數平移": "translation", "小角度旋轉": "rigid", "固定位置": "none"}
MORPHOLOGIES = {"關閉": "none", "開運算": "open", "閉運算": "close"}


class InspectionPreview(Preview):
    """在原圖像素座標顯示多個檢區與兩點標尺。"""

    def __init__(self, parent, pane):
        """接收分頁的工作狀態與手勢處理器。"""
        super().__init__(parent, on_roi=pane.add_zone, roi_enabled=lambda: not pane.busy)
        self.pane = pane

    def _line(self, first, last, **options):
        """將兩個原圖點轉成畫布線段。"""
        left, top, sx, sy = self.placement
        return self.create_line(left + first[0] * sx, top + first[1] * sy,
                                left + last[0] * sx, top + last[1] * sy, **options)

    def render(self, event=None):
        """維持等比例預覽，讓所有已加檢區和量測在縮放後仍對準原圖。"""
        super().render(event)
        if not self.placement:
            return
        left, top, sx, sy = self.placement
        for number, (x, y, w, h) in enumerate(self.pane.zones, 1):
            self.rectangle((x, y), (x + w, y + h), "#52dbd0")
            self.create_text(left + x * sx + 4, top + y * sy + 3,
                             text=f"R{number}", anchor="nw", fill="#52dbd0")
        if self.pane.ruler:
            self._line(*self.pane.ruler, fill="#f6bc5e", width=2, arrow="both")

    def move_roi(self, event):
        """依目前工具預覽矩形檢區或直線量測。"""
        if self.pane.gesture.get() != "量測直線":
            super().move_roi(event)
            return
        if self.origin is not None and self.roi_enabled():
            if self.draft is not None:
                self.delete(self.draft)
            self.draft = self._line(self.origin, self.image_point(event), fill="#f6bc5e", width=2)

    def finish_roi(self, event):
        """提交標尺兩端，接受水平與垂直線段。"""
        if self.pane.gesture.get() != "量測直線":
            super().finish_roi(event)
            return
        if self.origin is None:
            return
        first, last = self.origin, self.image_point(event)
        self.origin = None
        if self.draft is not None:
            self.delete(self.draft)
            self.draft = None
        if self.roi_enabled() and first != last:
            self.pane.set_ruler(first, last)


class InspectionPane(Pane):
    """用共用配方執行單張檢測、面積量測與合格判定。"""

    def __init__(self, parent, executor):
        """建立配方設定、檢區畫布、量測結果表與匯出操作。"""
        super().__init__(parent, executor, "AOI 檢測與量測",
                         "載入圖片，選擇基準差異、亮區或暗區。可拖曳新增檢區與量測距離。")
        self.paths = {"reference": None, "candidate": None}
        self.images = {"reference": None, "candidate": None}
        self.zones = []
        self.ruler = None
        self.result = None
        self.gesture = tk.StringVar(value="新增檢區")
        self.zones_label = tk.StringVar(value="全圖")
        self.measurement = tk.StringVar(value="尚未量測")
        self.mode = tk.StringVar(value="基準差異")
        self.alignment = tk.StringVar(value="整數平移")
        self.morphology = tk.StringVar(value="關閉")
        self.fields = {key: tk.StringVar(value=value) for key, value in (
            ("threshold", "30"), ("min_area", "20"), ("min_count", "0"), ("max_count", "0"),
            ("max_item_area", ""), ("pixels_per_mm", ""), ("kernel_size", "3"),
        )}
        row = ttk.Frame(self.form)
        row.pack(fill="x", pady=(0, 3))
        self.button(row, "開啟基準圖", lambda: self.open_input("reference")).pack(side="left")
        self.button(row, "開啟待測圖", lambda: self.open_input("candidate"),
                    primary=True).pack(side="left", padx=6)
        self.source_label = ttk.Label(self.form, text="尚未選擇影像", wraplength=356)
        self.source_label.pack(anchor="w", pady=(0, 6))

        row = ttk.Frame(self.form)
        row.pack(fill="x", pady=(0, 5))
        self.combo(row, self.mode, MODES, width=12)
        self.combo(row, self.alignment, ALIGNMENTS, width=12)
        self.combo(row, self.morphology, MORPHOLOGIES, width=9)
        for fields in (
            (("門檻", "threshold"), ("最小面積", "min_area"), ("運算核", "kernel_size")),
            (("最少件數", "min_count"), ("最多件數", "max_count"), ("面積上限", "max_item_area")),
            (("比例 px/mm", "pixels_per_mm"),),
        ):
            row = ttk.Frame(self.form)
            row.pack(fill="x", pady=(0, 4))
            for title, key in fields:
                ttk.Label(row, text=title).pack(side="left")
                entry = ttk.Entry(row, textvariable=self.fields[key], width=6)
                entry.pack(side="left", padx=(3, 5))
                self.controls.append((entry, lambda: True))

        row = ttk.Frame(self.form)
        row.pack(fill="x", pady=(2, 5))
        self.combo(row, self.gesture, ("新增檢區", "量測直線"), width=12)
        self.button(row, "移除末區", self.remove_zone,
                    enabled=lambda: bool(self.zones)).pack(side="left", padx=(3, 5))
        ttk.Label(row, textvariable=self.zones_label).pack(side="left")
        ttk.Label(self.form, textvariable=self.measurement).pack(anchor="w", pady=(0, 5))

        row = ttk.Frame(self.form)
        row.pack(fill="x", pady=(0, 6))
        self.button(row, "載入配方", self.import_recipe).pack(side="left")
        self.button(row, "另存配方", self.export_recipe).pack(side="left", padx=5)
        self.button(row, "執行檢測", self.run_inspection, primary=True,
                    enabled=self.can_inspect).pack(side="left")
        row = ttk.Frame(self.form)
        row.pack(fill="x", pady=(0, 6))
        self.button(row, "匯出標記圖", self.export_overlay,
                    enabled=lambda: self.result is not None).pack(side="left")
        self.button(row, "匯出量測 CSV", self.export_report,
                    enabled=lambda: self.result is not None).pack(side="left", padx=5)
        self.button(row, "匯出標尺", self.export_distance,
                    enabled=lambda: self.ruler is not None).pack(side="left")

        self.table = table(self.form, (
            ("roi", "區", 36), ("x", "X", 39), ("y", "Y", 39),
            ("width", "寬 px", 53), ("height", "高 px", 53),
            ("area", "px²", 67), ("area_mm2", "mm²", 63),
        ), height=4)
        self.screen.rowconfigure(0, weight=1)
        for column, (title, view) in enumerate((
            ("原圖／檢區與標尺", lambda frame: InspectionPreview(frame, self)),
            ("檢測標記", Preview),
        )):
            frame = ttk.Labelframe(self.screen, text=title, padding=4)
            frame.grid(row=0, column=column, padx=(0, 6) if column == 0 else (0, 0), sticky="nsew")
            preview = view(frame)
            preview.pack(fill="both", expand=True)
            self.screen.columnconfigure(column, weight=1, uniform="inspect")
            if column == 0:
                self.before = preview
            else:
                self.after_image = preview
        for variable in (self.mode, self.alignment, self.morphology, *self.fields.values()):
            variable.trace_add("write", self.settings_changed)
        self.update_buttons()

    def combo(self, parent, variable, values, *, width):
        """新增唯讀選單，確保工作期間維持同一份設定。"""
        choice = ttk.Combobox(parent, state="readonly", textvariable=variable,
                              values=tuple(values), width=width)
        choice.pack(side="left", padx=(0, 5))
        self.controls.append((choice, lambda: True))

    def can_inspect(self):
        """依分割模式檢查配方所需的圖像是否已載入。"""
        return self.images["candidate"] is not None and (
            MODES[self.mode.get()] != "difference" or self.images["reference"] is not None
        )

    def input_paths(self):
        """取得現有來源檔案，以便預防匯出覆寫。"""
        return tuple(path for path in self.paths.values() if path is not None)

    def open_input(self, key):
        """只在成功讀圖後替換目前基準或待測影像。"""
        path = choose_file(self)
        if not path:
            return

        def loaded(image):
            """採用新來源，更新原圖與檢區位置。"""
            self.paths[key], self.images[key] = path, image
            reference, candidate = self.paths["reference"], self.paths["candidate"]
            self.source_label.configure(text=(
                f"基準 {reference.name if reference else '—'}　待測 {candidate.name if candidate else '—'}"
            ))
            self.settings_changed()
            self.status.set(f"已載入 {path.name}")

        self.perform(f"正在讀取 {path.name}…", lambda: read_image(path), loaded)

    def refresh_input(self):
        """在差異模式顯示基準座標，其餘模式顯示待測座標。"""
        image = self.images["reference"] if MODES[self.mode.get()] == "difference" else None
        shown = image if image is not None else self.images["candidate"]
        if shown is not self.before.image:
            self.ruler = None
        self.before.show(shown)

    def add_zone(self, roi):
        """將新選區加入配方，避免重複選區增加件數。"""
        if any(zones_overlap(roi, existing) for existing in self.zones):
            self.status.set("檢區彼此重疊，請調整範圍。")
            return
        self.zones.append(roi)
        self.show_zones()

    def remove_zone(self):
        """移除最後一個檢區，留下可見的其餘設定。"""
        self.zones.pop()
        self.show_zones()

    def show_zones(self):
        """繪製檢區並撤下受舊檢區影響的檢測結果。"""
        self.zones_label.set(f"{len(self.zones)} 個檢區" if self.zones else "全圖")
        self.settings_changed()

    def set_ruler(self, first, last):
        """用兩個像素座標更新標尺，設定比例時同步顯示毫米。"""
        self.ruler = (first, last)
        self.before.render()
        self.show_length()
        self.update_buttons()

    def current_scale(self):
        """取得標尺目前採用的 px/mm，未設定時只顯示像素。"""
        text = self.fields["pixels_per_mm"].get().strip()
        return float(text) if text else None

    def show_length(self):
        """用目前比例換算最後一條標尺的長度。"""
        if not self.ruler:
            self.measurement.set("尚未量測")
            return
        try:
            distance, length = ruler_length(*self.ruler, self.current_scale())
        except ValueError:
            self.measurement.set("比例無效，請輸入正值 px/mm。")
            return
        metric = f"　{length:.3f} mm" if length is not None else ""
        self.measurement.set(f"標尺 {distance:.2f} px{metric}")

    def settings_changed(self, *_args):
        """設定變更後撤下舊結果，避免將其匯出為新配方的輸出。"""
        had_result = self.result is not None
        self.result = None
        self.refresh_input()
        self.after_image.show(self.images["candidate"])
        self.table.delete(*self.table.get_children())
        self.show_length()
        self.update_buttons()
        if had_result:
            self.status.set("檢測設定已變更，請重新執行。")

    def current_recipe(self):
        """從表單產生獨立、可驗證的配方資料。"""
        values = {}
        for field, variable in self.fields.items():
            text = variable.get().strip()
            if field in ("max_count", "max_item_area", "pixels_per_mm") and not text:
                values[field] = None
                continue
            try:
                values[field] = float(text) if field == "pixels_per_mm" else int(text)
            except ValueError as error:
                raise ValueError("請檢查數字欄位。最多件數、面積上限與比例可留空。") from error
        return InspectionRecipe(MODES[self.mode.get()], tuple(self.zones), **values,
                                morphology=MORPHOLOGIES[self.morphology.get()],
                                alignment=ALIGNMENTS[self.alignment.get()])

    def import_recipe(self):
        """讀入配方後填入與批次作業共用的檢區和門檻。"""
        path = choose_file(self, JSON_TYPES)
        if not path:
            return

        def loaded(recipe):
            """用已驗證的值更新介面，保留目前選擇的來源影像。"""
            for variable, choices, value in (
                (self.mode, MODES, recipe.mode), (self.alignment, ALIGNMENTS, recipe.alignment),
                (self.morphology, MORPHOLOGIES, recipe.morphology),
            ):
                label = next(name for name, key in choices.items() if key == value)
                variable.set(label)
            for key, variable in self.fields.items():
                value = getattr(recipe, key)
                variable.set("" if value is None else str(value))
            self.zones = list(recipe.rois)
            self.show_zones()
            self.status.set(f"已載入 {path.name}")

        self.perform("正在讀取 AOI 配方…", lambda: load_recipe(path), loaded)

    def export_recipe(self):
        """儲存檢測參數，以便批次檢測重用。"""
        try:
            recipe = self.current_recipe()
        except ValueError as error:
            self.status.set(str(error))
            return
        self.export("AOI配方.json", JSON_TYPES, lambda path: save_recipe(path, recipe), self.input_paths())

    def run_inspection(self):
        """以點擊時的圖像與設定在背景執行單張檢測。"""
        self.settings_changed()
        try:
            recipe = self.current_recipe()
        except ValueError as error:
            self.status.set(str(error))
            return
        reference, candidate = self.images["reference"], self.images["candidate"]
        self.perform("正在檢測與量測…", lambda: inspect_image(candidate, recipe, reference), self.show_result)

    def show_result(self, result):
        """呈現 OK／NG、每個連通區的大小和現有對齊結果。"""
        self.result = result
        self.after_image.show(result.overlay)
        for item in result.items:
            square_mm = f"{item.area_mm2:.3f}" if item.area_mm2 is not None else "—"
            self.table.insert("", "end", values=(item.roi, item.x, item.y, item.width,
                                                  item.height, item.area, square_mm))
        verdict = "OK" if result.passed else "NG"
        self.status.set(f"{verdict}　{len(result.items)} 個區域　{result.note}")

    def export_overlay(self):
        """另存標示檢區與缺陷位置的 PNG。"""
        self.export("AOI檢測標記.png", PNG_TYPES, lambda path: write_image(path, self.result.overlay),
                    self.input_paths())

    def export_report(self):
        """另存判定及原圖像素、毫米量測表。"""
        self.export("AOI量測.csv", CSV_TYPES, lambda path: export_findings(path, self.result),
                    self.input_paths())


    def export_distance(self):
        """匯出量測標尺，使用目前選定的相片與比例。"""
        self.export("AOI標尺.csv", CSV_TYPES,
                    lambda path: export_ruler(path, *self.ruler, self.current_scale()), self.input_paths())
