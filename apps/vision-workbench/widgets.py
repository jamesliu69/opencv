"""三項離線影像工具共用的 Tk 元件與工作執行方式。"""

from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import tkinter as tk
from tkinter import filedialog, messagebox, ttk

import cv2 as cv

# 三項工具共用的圖片開啟篩選，與 image_io 的副檔名一致。
IMAGE_TYPES = [("圖片", "*.png *.jpg *.jpeg")]
# 供各工具匯出 PNG 與 CSV 的原生對話框檔案類型。
PNG_TYPES = [("PNG 圖片", "*.png")]
CSV_TYPES = [("CSV 表格", "*.csv")]
JSON_TYPES = [("JSON 校正參數", "*.json")]


def choose_file(parent, filetypes=IMAGE_TYPES):
    """開啟原生檔案選擇器，取消時回傳 None。"""
    name = filedialog.askopenfilename(parent=parent, filetypes=filetypes)
    return Path(name) if name else None


def save_file(parent, filename, filetypes, write, sources=()):
    """選擇匯出路徑，擋下與輸入檔相同的路徑再寫入。"""
    name = filedialog.asksaveasfilename(
        parent=parent, initialfile=filename, defaultextension=Path(filename).suffix,
        filetypes=filetypes,
    )
    if not name:
        return None
    output = Path(name)
    try:
        if any(output.resolve() == source.resolve() for source in sources):
            raise ValueError("請另存新檔，避免覆蓋輸入。")
        write(output)
    except (OSError, ValueError, cv.error) as exc:
        messagebox.showerror("匯出失敗", str(exc), parent=parent)
        return None
    return output


def table(parent, columns, height=8):
    """建立具有欄名和垂直捲軸的單選表格。"""
    box = ttk.Frame(parent)
    box.pack(fill="both", expand=True)
    view = ttk.Treeview(box, columns=[key for key, _, _ in columns],
                        show="headings", height=height, selectmode="browse")
    for key, title, width in columns:
        view.heading(key, text=title)
        view.column(key, width=width, minwidth=38, anchor="w")
    scroll = ttk.Scrollbar(box, orient="vertical", command=view.yview)
    view.configure(yscrollcommand=scroll.set)
    view.pack(side="left", fill="both", expand=True)
    scroll.pack(side="right", fill="y")
    return view


class Preview(tk.Canvas):
    """將 OpenCV 影像等比例放在畫布，並把選框還原成原圖像素座標。"""

    def __init__(self, parent, *, on_roi=None):
        """初始化預覽框及選用的 ROI 滑鼠事件。"""
        super().__init__(parent, background="#17242b", highlightthickness=0,
                         width=480, height=330, cursor="crosshair" if on_roi else "")
        self.image = None
        self.photo = None
        self.placement = None
        self.roi = None
        self.origin = None
        self.draft = None
        self.on_roi = on_roi
        self.bind("<Configure>", self.render)
        if on_roi:
            self.bind("<ButtonPress-1>", self.start_roi)
            self.bind("<B1-Motion>", self.move_roi)
            self.bind("<ButtonRelease-1>", self.finish_roi)

    def show(self, image, roi=None):
        """更新預覽內容和以原圖座標表示的選區。"""
        self.image = image
        self.roi = roi
        self.origin = self.draft = None
        self.render()

    def render(self, _event=None):
        """依目前畫布尺寸重繪影像、框線及空白狀態。"""
        self.delete("all")
        width, height = self.winfo_width(), self.winfo_height()
        self.placement = None
        if self.image is None:
            self.photo = None
            self.create_text(width / 2, height / 2, text="尚無預覽",
                             fill="#b8c8cf", font=("Microsoft JhengHei UI", 11))
            return

        src_height, src_width = self.image.shape[:2]
        scale = min(width / src_width, height / src_height, 4.0)
        draw_width = max(1, round(src_width * scale))
        draw_height = max(1, round(src_height * scale))
        interpolation = cv.INTER_AREA if scale < 1 else cv.INTER_NEAREST
        frame = cv.resize(self.image, (draw_width, draw_height), interpolation=interpolation)
        _, encoded = cv.imencode(".png", frame)
        self.photo = tk.PhotoImage(data=encoded.tobytes(), format="png", master=self)
        left, top = (width - draw_width) // 2, (height - draw_height) // 2
        self.placement = (left, top, draw_width / src_width, draw_height / src_height)
        self.create_image(left, top, anchor="nw", image=self.photo)
        if self.roi:
            x, y, w, h = self.roi
            self.rectangle((x, y), (x + w, y + h), "#52dbd0")

    def image_point(self, event):
        """將指標限制在顯示影像內，換成原圖的矩形邊界座標。"""
        left, top, sx, sy = self.placement
        h, w = self.image.shape[:2]
        return (min(w, max(0, round((event.x - left) / sx))),
                min(h, max(0, round((event.y - top) / sy))))

    def rectangle(self, start, end, color):
        """按照目前縮放繪製指定原圖座標的框線。"""
        left, top, sx, sy = self.placement
        return self.create_rectangle(
            left + start[0] * sx, top + start[1] * sy,
            left + end[0] * sx, top + end[1] * sy,
            outline=color, width=2,
        )

    def start_roi(self, event):
        """從影像內的按下位置開始選區。"""
        if self.placement:
            x, y = self.image_point(event)
            if 0 < x < self.image.shape[1] and 0 < y < self.image.shape[0]:
                self.origin = (x, y)
            else:
                left, top, sx, sy = self.placement
                h, w = self.image.shape[:2]
                if left <= event.x <= left + sx * w and top <= event.y <= top + sy * h:
                    self.origin = (x, y)

    def move_roi(self, event):
        """更新拖曳中的框線，原先的選區保留到放開滑鼠。"""
        if self.origin is not None:
            if self.draft is not None:
                self.delete(self.draft)
            self.draft = self.rectangle(self.origin, self.image_point(event), "#f6bc5e")

    def finish_roi(self, event):
        """提交面積大於零的選區，維持原圖座標精度。"""
        if self.origin is None:
            return
        end_x, end_y = self.image_point(event)
        x, y = self.origin
        self.origin = None
        if self.draft is not None:
            self.delete(self.draft)
            self.draft = None
        if x != end_x and y != end_y:
            self.on_roi((min(x, end_x), min(y, end_y), abs(end_x - x), abs(end_y - y)))


class Pane(ttk.Frame):
    """共用工具分頁的表單、預覽區與背景執行狀態。"""

    def __init__(self, parent, executor, title, instruction):
        """建立可隨視窗放大的分頁版面。"""
        super().__init__(parent, padding=(18, 14))
        self.executor = executor
        self.busy = False
        self.controls = []
        self.status = tk.StringVar(value="就緒")
        ttk.Label(self, text=title, style="PageTitle.TLabel").pack(anchor="w")
        ttk.Label(self, text=instruction, style="Hint.TLabel").pack(anchor="w", pady=(2, 12))
        body = ttk.Frame(self)
        body.pack(fill="both", expand=True)
        body.columnconfigure(0, minsize=350, weight=0)
        body.columnconfigure(1, weight=1)
        body.rowconfigure(0, weight=1)
        self.form = ttk.Frame(body, padding=(0, 0, 14, 0))
        self.form.grid(row=0, column=0, sticky="nsew")
        self.screen = ttk.Frame(body)
        self.screen.grid(row=0, column=1, sticky="nsew")
        ttk.Separator(self).pack(fill="x", pady=(10, 0))
        ttk.Label(self, style="Status.TLabel", textvariable=self.status).pack(anchor="w", pady=(7, 0))

    def button(self, parent, title, command, *, primary=False, enabled=lambda: True):
        """建立工作期間禁用，完成後依結果恢復的操作按鈕。"""
        button = ttk.Button(parent, text=title, command=command,
                            style="Accent.TButton" if primary else "TButton")
        self.controls.append((button, enabled))
        return button

    def update_buttons(self):
        """依資料是否齊全及目前工作狀態更新控制項。"""
        for control, enabled in self.controls:
            control.state(["!disabled"] if not self.busy and enabled() else ["disabled"])

    def perform(self, message, action, finished):
        """背景執行影像計算，並在 Tk 執行緒更新結果或顯示錯誤。"""
        if self.busy:
            return
        self.busy = True
        self.status.set(message)
        self.update_buttons()
        future = self.executor.submit(action)

        def complete():
            """等待工作完成，避免背景執行緒觸碰 Tk 物件。"""
            if not future.done():
                self.after(45, complete)
                return
            self.busy = False
            try:
                finished(future.result())
            except (OSError, ValueError, cv.error) as exc:
                self.status.set(str(exc))
            finally:
                self.update_buttons()

        self.after(20, complete)

    def export(self, filename, types, write, sources=()):
        """匯出分頁目前的結果，並將完成路徑顯示於狀態列。"""
        path = save_file(self, filename, types, write, sources)
        if path:
            self.status.set(f"已匯出 {path}")


def configure_styles(root):
    """設定三分頁共用的高對比文字、按鈕與表格樣式。"""
    style = ttk.Style(root)
    style.theme_use("clam")
    root.configure(background="#edf2f4")
    root.option_add("*Text.font", ("Microsoft JhengHei UI", 10))
    style.configure(".", font=("Microsoft JhengHei UI", 10),
                    background="#edf2f4", foreground="#162b36")
    style.configure("Title.TLabel", font=("Microsoft JhengHei UI", 21, "bold"),
                    background="#12303c", foreground="#ffffff")
    style.configure("Header.TFrame", background="#12303c")
    style.configure("PageTitle.TLabel", font=("Microsoft JhengHei UI", 15, "bold"))
    style.configure("Hint.TLabel", foreground="#455d68")
    style.configure("Status.TLabel", foreground="#174c55")
    style.configure("TNotebook", borderwidth=0, tabmargins=(14, 8, 0, 0))
    style.configure("TNotebook.Tab", padding=(17, 8))
    style.map("TNotebook.Tab", background=[("selected", "#d2e9e8"), ("!selected", "#edf2f4")])
    style.configure("TButton", padding=(9, 5), background="#f9fbfc")
    style.configure("Accent.TButton", padding=(11, 6), background="#126b6b", foreground="white")
    style.map("Accent.TButton", background=[("disabled", "#d7e3e4"), ("active", "#0f5559")],
              foreground=[("disabled", "#53696f"), ("!disabled", "#ffffff")])
    style.configure("Treeview", background="#ffffff", fieldbackground="#ffffff", rowheight=27)
    style.map("Treeview", background=[("selected", "#146466")],
              foreground=[("selected", "#ffffff")])


class Workbench(tk.Tk):
    """提供三項工具共用的 Windows 主視窗與工作執行緒。"""

    def __init__(self, panes):
        """建立主視窗並接上同一個分頁導覽。"""
        super().__init__()
        self.title("OpenCV 影像工作台")
        self.geometry("1080x720")
        self.minsize(870, 650)
        self.executor = ThreadPoolExecutor(max_workers=len(panes), thread_name_prefix="vision")
        configure_styles(self)
        header = ttk.Frame(self, style="Header.TFrame", padding=(20, 13))
        header.pack(fill="x")
        ttk.Label(header, text="OpenCV 影像工作台", style="Title.TLabel").pack(anchor="w")
        self.tabs = ttk.Notebook(self)
        self.tabs.pack(fill="both", expand=True)
        for name, pane_type in panes:
            self.tabs.add(pane_type(self.tabs, self.executor), text=name)
        self.tabs.enable_traversal()
        self.protocol("WM_DELETE_WINDOW", self.close)

    def close(self):
        """目前工作完成後才允許關閉，避免關窗後背景處理仍留在系統。"""
        if any(self.nametowidget(tab).busy for tab in self.tabs.tabs()):
            messagebox.showinfo("影像處理中", "請等目前的工作完成，再關閉工作台。", parent=self)
            return
        self.executor.shutdown(wait=False, cancel_futures=True)
        self.destroy()
