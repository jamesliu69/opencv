"""Tk 標註分頁及原圖座標的互動預覽。"""

from pathlib import Path
import tkinter as tk
from tkinter import colorchooser, simpledialog, ttk

from annotations import Annotation, AnnotationDocument, create_blank_image
from image_io import read_image, write_image
from widgets import IMAGE_TYPES, PNG_TYPES, Pane, Preview, choose_file


# 介面顯示名稱與標註資料使用的工具代碼。
TOOLS = (
    ("手繪", "freehand"), ("直線", "line"), ("箭頭", "arrow"),
    ("矩形", "rectangle"), ("橢圓", "ellipse"), ("多邊形", "polygon"),
    ("文字", "text"),
)
TOOL_KINDS = dict(TOOLS)


class AnnotationPreview(Preview):
    """在共用影像預覽上以原圖座標顯示已完成及草稿標註。"""

    def __init__(self, parent):
        """建立可由 AnnotationPane 接收滑鼠事件的預覽畫布。"""
        super().__init__(parent)
        self.document = None
        self.draft = None
        self.draft_open = False
        self.configure(cursor="crosshair")

    def render(self, _event=None):
        """先繪製共用預覽，再依相同縮放比例疊上標註。"""
        super().render(_event)
        if self.document is None or self.placement is None:
            return
        for annotation in self.document.annotations:
            self._draw(annotation)
        if self.draft is not None:
            self._draw(self.draft, draft=True)

    def _draw(self, annotation, draft=False):
        """把原圖像素座標轉為目前預覽畫布的顯示座標。"""
        left, top, sx, sy = self.placement
        scale = (sx + sy) / 2
        color = "#%02x%02x%02x" % tuple(reversed(annotation.color))
        width = max(1, round(annotation.width * scale))
        points = [(left + x * sx, top + y * sy) for x, y in annotation.points]
        coords = [coordinate for point in points for coordinate in point]

        if annotation.kind in ("freehand", "line", "arrow"):
            if len(points) == 1:
                radius = max(1, width / 2)
                x, y = points[0]
                self.create_oval(x - radius, y - radius, x + radius, y + radius,
                                 fill=color, outline=color)
            else:
                options = {"fill": color, "width": width, "smooth": annotation.kind == "freehand"}
                if annotation.kind == "arrow":
                    options["arrow"] = "last"
                self.create_line(*coords, **options)
        elif annotation.kind == "rectangle":
            if len(points) == 1:
                x, y = points[0]
                self.create_oval(x - 2, y - 2, x + 2, y + 2, fill=color, outline=color)
            else:
                self.create_rectangle(*coords, outline=color, width=width,
                                      fill=color if annotation.fill else "")
        elif annotation.kind == "ellipse":
            if len(points) == 1:
                x, y = points[0]
                self.create_oval(x - 2, y - 2, x + 2, y + 2, fill=color, outline=color)
            else:
                self.create_oval(*coords, outline=color, width=width,
                                 fill=color if annotation.fill else "")
        elif annotation.kind == "polygon":
            if len(coords) < 4:
                x, y = points[0]
                self.create_oval(x - 2, y - 2, x + 2, y + 2, fill=color, outline=color)
            elif draft and self.draft_open:
                if annotation.fill and len(coords) >= 6:
                    self.create_polygon(*coords, outline=color, width=width,
                                        fill=color, stipple="gray50")
                else:
                    self.create_line(*coords, fill=color, width=width)
            else:
                self.create_polygon(*coords, outline=color, width=width,
                                    fill=color if annotation.fill else "")
        elif annotation.kind == "text":
            x, y = points[0]
            self.create_text(x, y, anchor="nw", text=annotation.text, fill=color,
                             font=("Microsoft JhengHei UI", max(6, round(annotation.width * 8 * scale))))


class AnnotationPane(Pane):
    """提供開圖、繪製、復原及另存 PNG 的影像標註工具。"""

    def __init__(self, parent, executor):
        """建立標註工具列、共用 Pane 區塊及滑鼠操作。"""
        super().__init__(parent, executor, "影像標註", "開啟 PNG 或 JPEG，或建立空白影像；標註使用原圖像素座標。")
        self.document = None
        self.source = None
        self._drag_start = None
        self._drag_points = []
        self._active_tool = None
        self._active_style = None
        self._polygon_points = []
        self._polygon_style = None
        self._polygon_cursor = None
        self.color_bgr = (67, 74, 225)

        row = ttk.Frame(self.form)
        row.pack(fill="x", pady=(0, 8))
        self.button(row, "開啟圖片", self.open_image, primary=True).pack(side="left")
        self.source_name = tk.StringVar(value="尚未開啟影像")
        ttk.Label(self.form, textvariable=self.source_name, wraplength=335,
                  style="Hint.TLabel").pack(anchor="w", pady=(0, 8))

        row = ttk.Frame(self.form)
        row.pack(fill="x", pady=(0, 8))
        ttk.Label(row, text="寬").pack(side="left")
        self.blank_width = tk.StringVar(value="1280")
        ttk.Spinbox(row, from_=1, to=16384, textvariable=self.blank_width, width=7).pack(side="left", padx=(4, 8))
        ttk.Label(row, text="高").pack(side="left")
        self.blank_height = tk.StringVar(value="720")
        ttk.Spinbox(row, from_=1, to=16384, textvariable=self.blank_height, width=7).pack(side="left", padx=(4, 8))
        self.button(row, "建立空白影像", self.new_blank).pack(side="left")

        row = ttk.Frame(self.form)
        row.pack(fill="x", pady=(0, 8))
        ttk.Label(row, text="工具").pack(side="left")
        self.tool = tk.StringVar(value=TOOLS[0][0])
        self.tool_picker = ttk.Combobox(row, textvariable=self.tool,
                                        values=[name for name, _ in TOOLS],
                                        state="readonly", width=10)
        self.tool_picker.pack(side="left", padx=(5, 0))
        self.tool.trace_add("write", self.tool_changed)

        row = ttk.Frame(self.form)
        row.pack(fill="x", pady=(0, 8))
        ttk.Label(row, text="線寬／字級").pack(side="left")
        self.width = tk.StringVar(value="3")
        self.width_picker = ttk.Spinbox(row, from_=1, to=100, textvariable=self.width, width=6)
        self.width_picker.pack(side="left", padx=(5, 8))
        self.fill = tk.BooleanVar(value=False)
        self.fill_picker = ttk.Checkbutton(row, text="填滿", variable=self.fill)
        self.fill_picker.pack(side="left")
        self.controls.extend(((self.tool_picker, lambda: True),
                              (self.width_picker, lambda: True),
                              (self.fill_picker, lambda: True)))

        row = ttk.Frame(self.form)
        row.pack(fill="x", pady=(0, 8))
        self.color_swatch = tk.Label(row, width=2, background="#e14a43", relief="solid")
        self.color_swatch.pack(side="left", padx=(0, 5))
        self.button(row, "選擇顏色", self.choose_color).pack(side="left")
        self.button(row, "完成多邊形", self.finish_polygon,
                    enabled=lambda: len(self._polygon_points) >= 3).pack(side="left", padx=7)

        row = ttk.Frame(self.form)
        row.pack(fill="x", pady=(0, 8))
        self.button(row, "復原", self.undo,
                    enabled=lambda: self.document is not None and self.document.can_undo).pack(side="left")
        self.button(row, "重做", self.redo,
                    enabled=lambda: self.document is not None and self.document.can_redo).pack(side="left", padx=5)
        self.button(row, "清除", self.clear,
                    enabled=lambda: self.document is not None and bool(self.document.annotations)).pack(side="left")
        self.button(self.form, "另存標註 PNG", self.save_png, primary=True,
                    enabled=lambda: self.document is not None).pack(anchor="w", pady=(2, 0))

        self.preview = AnnotationPreview(self.screen)
        self.preview.pack(fill="both", expand=True)
        self.preview.bind("<ButtonPress-1>", self.start_drawing)
        self.preview.bind("<B1-Motion>", self.move_drawing)
        self.preview.bind("<ButtonRelease-1>", self.finish_drawing)
        self.preview.bind("<Motion>", self.move_cursor)
        self.preview.bind("<Button-3>", self.finish_polygon)
        self.update_buttons()

    def open_image(self):
        """在背景讀取選定圖片，讀取成功後才替換目前文件。"""
        path = choose_file(self, IMAGE_TYPES)
        if path is None:
            return
        self.perform(f"正在讀取 {path.name}…", lambda: read_image(path),
                     lambda image: self.set_document(image, path))

    def new_blank(self):
        """依寬、高欄位建立新的黑色空白影像。"""
        try:
            image = create_blank_image(int(self.blank_width.get()), int(self.blank_height.get()))
        except (ValueError, TypeError) as exc:
            self.status.set(str(exc) or "請輸入有效的空白影像尺寸")
            return
        self.set_document(image, None)

    def set_document(self, image, source):
        """替換目前影像並重設標註、預覽及來源檔案資訊。"""
        self._reset_draft()
        self.document = AnnotationDocument(image)
        self.source = source
        self.preview.document = self.document
        self.preview.show(self.document.original)
        self.source_name.set(source.name if source else f"空白影像 {image.shape[1]}×{image.shape[0]}")
        self.status.set(f"已載入 {self.source_name.get()}")
        self.update_buttons()

    def choose_color(self):
        """從系統色彩選擇器更新標註顏色。"""
        initial = "#%02x%02x%02x" % tuple(reversed(self.color_bgr))
        selected, _ = colorchooser.askcolor(initialcolor=initial, parent=self)
        if selected:
            self.color_bgr = tuple(round(channel) for channel in reversed(selected))
            color = "#%02x%02x%02x" % tuple(reversed(self.color_bgr))
            self.color_swatch.configure(background=color)

    def tool_changed(self, *_args):
        """切換工具時捨棄尚未完成的草稿。"""
        self._reset_draft()
        self.preview.render()
        self.update_buttons()

    def start_drawing(self, event):
        """依選取工具在影像內按下位置建立標註草稿。"""
        if self.busy or self.document is None:
            return
        point = self._image_point(event)
        if point is None:
            return
        try:
            style = self._style()
        except ValueError as exc:
            self.status.set(str(exc))
            return
        kind = TOOL_KINDS.get(self.tool.get())
        if kind == "text":
            text = simpledialog.askstring("文字標註", "輸入文字", parent=self)
            if text:
                self.document.add(self._annotation(kind, (point,), style, text))
                self._refresh_document()
            return
        if kind == "polygon":
            if not self._polygon_points:
                self._polygon_style = style
            self._polygon_points.append(point)
            self._polygon_cursor = point
            self._update_polygon_draft()
            self.update_buttons()
            return
        self._drag_start = point
        self._drag_points = [point]
        self._active_tool = kind
        self._active_style = style
        self._update_drag_draft()

    def move_drawing(self, event):
        """更新拖曳中的手繪路徑或幾何圖形端點。"""
        if self.busy or self.document is None:
            return
        point = self._image_point(event, require_inside=False)
        if point is None:
            return
        if self._drag_start is None or self._active_tool == "polygon":
            return
        if self._active_tool == "freehand":
            if point != self._drag_points[-1]:
                self._drag_points.append(point)
        else:
            self._drag_points = [self._drag_start, point]
        self._update_drag_draft()

    def finish_drawing(self, event):
        """提交拖曳圖形，將每個點保存在原圖像素座標。"""
        if self.busy or self._drag_start is None or self.document is None:
            return
        point = self._image_point(event, require_inside=False)
        if point is not None:
            if self._active_tool == "freehand":
                if point != self._drag_points[-1]:
                    self._drag_points.append(point)
            else:
                self._drag_points = [self._drag_start, point]
            self._update_drag_draft()
        if self.preview.draft is not None:
            self.document.add(self.preview.draft)
        self._reset_draft()
        self._refresh_document()

    def move_cursor(self, event):
        """更新多邊形最後一點的即時預覽。"""
        if self.busy or self.document is None or not self._polygon_points:
            return
        self._polygon_cursor = self._image_point(event, require_inside=False)
        self._update_polygon_draft()

    def finish_polygon(self, _event=None):
        """完成至少含三個頂點的多邊形標註。"""
        if self.busy or self.document is None or len(self._polygon_points) < 3:
            return
        annotation = self._annotation("polygon", tuple(self._polygon_points), self._polygon_style)
        self.document.add(annotation)
        self._reset_draft()
        self._refresh_document()

    def undo(self):
        """復原最近新增或清除的標註。"""
        if self.document and self.document.undo():
            self._refresh_document()

    def redo(self):
        """重做最近復原的標註狀態。"""
        if self.document and self.document.redo():
            self._refresh_document()

    def clear(self):
        """清除目前全部標註，並保留復原能力。"""
        if self.document:
            self._reset_draft()
            self.document.clear()
            self._refresh_document()

    def save_png(self):
        """以共用檔案選擇與原子寫入功能另存標註結果 PNG。"""
        if self.document is None:
            return
        sources = (self.source,) if self.source else ()
        self.export("標註.png", PNG_TYPES, self._write_png, sources)

    def _write_png(self, path):
        """只允許標註匯出使用 PNG 副檔名。"""
        if Path(path).suffix.lower() != ".png":
            raise ValueError("標註結果須另存為 PNG")
        write_image(path, self.document.render())

    def _image_point(self, event, require_inside=True):
        """把預覽畫布位置還原成原圖邊界座標，排除影像外空白區。"""
        if self.preview.placement is None or self.document is None:
            return None
        left, top, sx, sy = self.preview.placement
        height, width = self.document.original.shape[:2]
        if (require_inside and not (left <= event.x <= left + width * sx
                                    and top <= event.y <= top + height * sy)):
            return None
        return self.preview.image_point(event)

    def _style(self):
        """讀取並驗證目前的顏色、筆寬與填滿選項。"""
        try:
            width = int(self.width.get())
        except (TypeError, ValueError) as exc:
            raise ValueError("線寬／字級須介於 1 到 100") from exc
        if not 1 <= width <= 100:
            raise ValueError("線寬／字級須介於 1 到 100")
        return self.color_bgr, width, self.fill.get()

    @staticmethod
    def _annotation(kind, points, style, text=""):
        """以目前工具設定建立不可變標註資料。"""
        color, width, fill = style
        return Annotation(kind, tuple(points), color, width, fill, text)

    def _update_drag_draft(self):
        """將拖曳路徑轉成預覽草稿。"""
        self.preview.draft = self._annotation(
            self._active_tool, tuple(self._drag_points), self._active_style
        )
        self.preview.draft_open = False
        self.preview.render()

    def _update_polygon_draft(self):
        """顯示已點選的多邊形頂點和目前游標位置。"""
        if not self._polygon_points:
            return
        points = list(self._polygon_points)
        if self._polygon_cursor is not None and self._polygon_cursor != points[-1]:
            points.append(self._polygon_cursor)
        self.preview.draft = self._annotation("polygon", tuple(points), self._polygon_style)
        self.preview.draft_open = True
        self.preview.render()

    def _reset_draft(self):
        """清除拖曳與多邊形草稿狀態。"""
        self._drag_start = None
        self._drag_points = []
        self._active_tool = None
        self._active_style = None
        self._polygon_points = []
        self._polygon_style = None
        self._polygon_cursor = None
        if hasattr(self, "preview"):
            self.preview.draft = None
            self.preview.draft_open = False

    def _refresh_document(self):
        """重繪目前影像及標註，並更新復原、重做和匯出按鈕。"""
        self.preview.render()
        self.update_buttons()
