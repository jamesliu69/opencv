"""原生 Tk 影像處理分頁：保留原圖並依序處理目前結果。"""

import tkinter as tk
from tkinter import ttk

import image_processing as processing
from image_io import IMAGE_EXTENSIONS, read_image, write_csv, write_image
from widgets import CSV_TYPES, IMAGE_TYPES, Pane, Preview, choose_file

# 表單標籤與處理器參數共同決定可選操作，避免建立每項工具的獨立視窗。
GROUPS = {
    "幾何": {
        "拖曳裁切": ("crop", ()),
        "指定尺寸縮放": ("resize", (("寬度 px", "width", "640"), ("高度 px", "height", "480"))),
        "順時針 90°": ("rotate_right", ()),
        "逆時針 90°": ("rotate_left", ()),
        "旋轉 180°": ("rotate_180", ()),
        "左右翻轉": ("flip_horizontal", ()),
        "上下翻轉": ("flip_vertical", ()),
    },
    "色彩與明暗": {
        "灰階": ("grayscale", ()),
        "反相": ("invert", ()),
        "亮度與對比": ("adjust", (("亮度 −255～255", "brightness", "0"), ("對比 0～5", "contrast", "1"))),
        "Gamma 校正": ("gamma", (("Gamma 0.05～10", "gamma", "1"),)),
    },
    "平滑與邊緣": {
        "Gaussian 模糊": ("gaussian", (("核心奇數 3～99", "kernel", "3"),)),
        "中值模糊": ("median", (("核心奇數 3～99", "kernel", "3"),)),
        "Canny 邊緣": ("canny", (("低門檻 0～255", "low", "100"), ("高門檻 0～255", "high", "200"))),
    },
    "二值化": {
        "固定門檻": ("threshold", (("門檻 0～255", "threshold", "127"),)),
        "Otsu 自動門檻": ("otsu", ()),
        "自適應門檻": ("adaptive", (("區塊奇數 3～99", "block", "11"), ("偏移 C −255～255", "offset", "2"))),
    },
    "形態學": {
        title: (operation, (("核心奇數 1～99", "kernel", "3"), ("次數 1～20", "iterations", "1")))
        for title, operation in (("侵蝕", "erode"), ("膨脹", "dilate"), ("開運算", "open"), ("閉運算", "close"))
    },
}


class ProcessingPane(Pane):
    """管理來源、目前結果、最近十步的復原影像與拖曳選區。"""

    def __init__(self, parent, executor):
        """建立分類操作表單、原圖／結果預覽與直方圖。"""
        super().__init__(parent, executor, "常用影像處理",
                         "開啟 PNG／JPEG，依序套用操作；在右側結果圖拖曳選區後裁切。")
        # 原始影像及其路徑保留至下次開啟，供還原與防止覆寫來源。
        self.source_path = self.original = self.current = None
        # 處理器不改寫像素，復原紀錄可直接保存先前影像的參考。
        self.history = []
        self.roi = None
        self.counts = None
        self.parameters = {}
        self.parameter_controls = []
        self.category = tk.StringVar(value=next(iter(GROUPS)))
        self.operation = tk.StringVar()
        self.filename = tk.StringVar(value="尚未開啟影像")
        self.roi_label = tk.StringVar(value="裁切前請在右側拖曳選區")
        self.dimensions = tk.StringVar(value="")
        self.histogram_mode = tk.StringVar(value="灰階")

        row = ttk.Frame(self.form)
        row.pack(fill="x", pady=(0, 7))
        self.button(row, "開啟影像", self.open_image, primary=True).pack(side="left")
        self.button(row, "另存結果", self.export_result,
                    enabled=lambda: self.current is not None).pack(side="left", padx=6)
        ttk.Label(self.form, textvariable=self.filename, wraplength=330).pack(anchor="w")
        ttk.Label(self.form, textvariable=self.dimensions).pack(anchor="w", pady=(2, 10))
        for label, variable, callback, values in (
            ("處理分類", self.category, self.choose_category, list(GROUPS)),
            ("處理操作", self.operation, self.build_parameters, []),
        ):
            ttk.Label(self.form, text=label).pack(anchor="w")
            combo = ttk.Combobox(self.form, textvariable=variable, values=values,
                                 state="readonly", width=29)
            combo.pack(fill="x", pady=(2, 7))
            combo.bind("<<ComboboxSelected>>", callback)
            self.controls.append((combo, lambda: True))
            if variable is self.operation:
                self.operation_combo = combo
        self.parameter_frame = ttk.Frame(self.form)
        self.parameter_frame.pack(fill="x", pady=(0, 6))
        ttk.Label(self.form, textvariable=self.roi_label, wraplength=330).pack(anchor="w", pady=(0, 7))
        row = ttk.Frame(self.form)
        row.pack(fill="x", pady=(0, 9))
        self.apply_button = self.button(row, "套用操作", self.apply_operation, primary=True,
                                        enabled=lambda: self.current is not None)
        self.apply_button.pack(side="left")
        self.button(row, "復原上一步", self.undo,
                    enabled=lambda: bool(self.history)).pack(side="left", padx=5)
        self.button(row, "還原原圖", self.reset,
                    enabled=lambda: self.current is not None).pack(side="left")
        ttk.Label(self.form, text="復原保留最近 10 步；縮放上限 4,000 萬像素。\n亮度：像素 × 對比 + 亮度；Gamma > 1 變亮。",
                  style="Hint.TLabel", wraplength=335).pack(anchor="w")

        previews = ttk.Frame(self.screen)
        previews.pack(fill="both", expand=True)
        for column, title in enumerate(("原始影像", "目前結果／拖曳裁切選區")):
            frame = ttk.Labelframe(previews, text=title, padding=5)
            frame.grid(row=0, column=column, sticky="nsew", padx=(0, 6) if column == 0 else 0)
            preview = Preview(frame, **({"on_roi": self.set_roi, "roi_enabled": lambda: not self.busy}
                                        if column else {}))
            preview.pack(fill="both", expand=True)
            previews.columnconfigure(column, weight=1, uniform="processing")
            if column:
                self.after_image = preview
            else:
                self.before = preview
        previews.rowconfigure(0, weight=1)
        histogram_box = ttk.Labelframe(self.screen, text="目前結果的像素分布", padding=5)
        histogram_box.pack(fill="x", pady=(7, 0))
        row = ttk.Frame(histogram_box)
        row.pack(fill="x")
        ttk.Label(row, text="直方圖").pack(side="left")
        mode = ttk.Combobox(row, textvariable=self.histogram_mode, values=("灰階", "RGB"),
                            state="readonly", width=6)
        mode.pack(side="left", padx=6)
        mode.bind("<<ComboboxSelected>>", self.update_histogram)
        self.controls.append((mode, lambda: self.current is not None))
        self.button(row, "匯出直方圖 CSV", self.export_histogram,
                    enabled=lambda: self.counts is not None).pack(side="left")
        self.histogram_preview = Preview(histogram_box)
        self.histogram_preview.configure(height=130)
        self.histogram_preview.pack(fill="x")
        self.choose_category()

    def choose_category(self, _event=None):
        """切換分類時選取第一項操作，並重新建立相應參數。"""
        options = GROUPS[self.category.get()]
        self.operation_combo.configure(values=list(options))
        self.operation.set(next(iter(options)))
        self.build_parameters()

    def build_parameters(self, _event=None):
        """只顯示目前操作所需的欄位，縮放預設採用目前影像尺寸。"""
        self.controls = [(control, enabled) for control, enabled in self.controls
                         if control not in self.parameter_controls]
        for child in self.parameter_frame.winfo_children():
            child.destroy()
        self.parameters = {}
        self.parameter_controls = []
        operation, fields = GROUPS[self.category.get()][self.operation.get()]
        for title, name, default in fields:
            if operation == "resize" and self.current is not None:
                default = str(self.current.shape[1 if name == "width" else 0])
            row = ttk.Frame(self.parameter_frame)
            row.pack(fill="x", pady=3)
            ttk.Label(row, text=title).pack(side="left")
            value = tk.StringVar(value=default)
            entry = ttk.Entry(row, textvariable=value, width=9)
            entry.pack(side="right")
            self.parameters[name] = value
            self.parameter_controls.append(entry)
            self.controls.append((entry, lambda: True))
        self.update_buttons()

    def open_image(self):
        """成功解碼後才替換目前工作，取消與損毀檔案均保留既有結果。"""
        if self.busy:
            return
        path = choose_file(self)
        if not path:
            return
        if path.suffix.lower() not in IMAGE_EXTENSIONS:
            self.status.set("請選擇 PNG 或 JPEG 影像。")
            return

        def loaded(image):
            """保存完整原圖並開始新的處理紀錄。"""
            self.source_path, self.original, self.current = path, image, image
            self.history.clear()
            self.filename.set(path.name)
            self.before.show(image)
            self.show_current()
            self.build_parameters()
            self.status.set(f"已讀取 {path.name}；可選擇並套用操作。")

        self.perform(f"正在讀取 {path.name}…", lambda: read_image(path), loaded)

    def set_roi(self, roi):
        """保存目前結果座標的選區，忙碌時不接受新的選框。"""
        if self.busy:
            return
        self.roi = roi
        self.after_image.show(self.current, roi)
        self.roi_label.set(f"裁切範圍：({roi[0]}, {roi[1]})，{roi[2]} × {roi[3]} px" if roi
                           else "裁切前請在右側拖曳選區")

    def apply_operation(self):
        """在背景處理目前結果；成功後才加入復原紀錄及替換像素。"""
        if self.busy or self.current is None:
            return
        operation, _ = GROUPS[self.category.get()][self.operation.get()]
        parameters = {name: value.get() for name, value in self.parameters.items()}
        if operation == "crop":
            if not self.roi:
                self.status.set("請先在右側結果圖拖曳選取裁切範圍。")
                return
            parameters = dict(zip(("x", "y", "width", "height"), self.roi))
        image, title = self.current, self.operation.get()

        def finished(result):
            """保留最近十次成功操作的輸入，失敗不會消耗復原紀錄。"""
            self.history.append(image)
            del self.history[:-10]
            self.current = result
            self.show_current()
            self.status.set(f"已套用「{title}」；可繼續處理或另存結果。")

        self.perform(f"正在套用「{title}」…", lambda: processing.process(image, operation, **parameters), finished)

    def show_current(self):
        """像素已替換後重置舊選區，同步尺寸及直方圖。"""
        self.set_roi(None)
        height, width = self.current.shape[:2]
        mode = "灰階" if self.current.ndim == 2 else "彩色"
        self.dimensions.set(f"目前結果：{width} × {height} px，{mode}")
        self.update_histogram()
        self.update_buttons()

    def undo(self):
        """回到上一次成功操作之前的像素。"""
        if self.busy or not self.history:
            return
        self.current = self.history.pop()
        self.show_current()
        self.status.set("已復原上一步。")

    def reset(self):
        """清除所有步驟並回復載入時的完整原圖。"""
        if self.busy or self.original is None:
            return
        self.current = self.original
        self.history.clear()
        self.show_current()
        self.status.set("已還原原圖。")

    def update_histogram(self, _event=None):
        """在背景統計完整像素分布，避免大型圖片阻擋 Tk 事件。"""
        if self.current is None or self.busy:
            return
        image, mode = self.current, self.histogram_mode.get()
        self.counts = None
        self.histogram_preview.show(None)

        def finished(counts):
            """顯示這次統計結果，成功後才允許匯出直方圖。"""
            self.counts = counts
            self.histogram_preview.show(processing.histogram_image(counts))
            self.status.set("直方圖已更新；可繼續處理或另存結果。")

        self.perform("正在計算直方圖…", lambda: processing.histogram(image, mode), finished)

    def export_result(self):
        """以 PNG 或 JPEG 另存目前像素，交由共用匯出入口保護來源。"""
        if self.current is not None and not self.busy:
            self.export("處理結果.png", IMAGE_TYPES, lambda path: write_image(path, self.current),
                        (self.source_path,))

    def export_histogram(self):
        """以每列一個亮度值匯出通道像素數，保留所有 256 個分箱。"""
        if self.counts is not None and not self.busy:
            self.export("影像直方圖.csv", CSV_TYPES,
                        lambda path: write_csv(path, ("亮度", *self.counts),
                                               zip(range(256), *self.counts.values())),
                        (self.source_path,))
