"""AOI 批次檢測的資料夾入口、單張標註預覽與統計圖頁面。"""

from pathlib import Path
import tkinter as tk
from tkinter import filedialog, ttk

from image_io import write_image
from inspection import load_recipe
import inspection_batch as batch
from widgets import CSV_TYPES, JSON_TYPES, PNG_TYPES, Pane, Preview, choose_file, table

# 圖表選項的中文介面名稱與批次核心繪圖種類。
CHART_TYPES = {"面積分布（px²）": "area", "逐張區域數趨勢": "count"}


class InspectionBatchPane(Pane):
    """套用同一配方檢測目前層圖片，保留每檔判定並另存結果。"""

    def __init__(self, parent, executor):
        """建立批次輸入、量測列表、按需預覽與可切換的統計圖。"""
        super().__init__(parent, executor, "AOI 批次檢測",
                         "將同一份配方套用至資料夾內的 PNG/JPEG，逐檔保留 OK、NG 或錯誤。")
        # 輸入路徑與配方在背景工作期間固定；切換輸入即清除舊批次。
        self.folder = self.recipe_path = self.reference_path = self.recipe = None
        # 批次只保存量測資料；記憶體中的標註影像僅屬於目前選取列。
        self.results = []
        self.overlay = None
        self.folder_name = tk.StringVar(value="尚未選擇資料夾")
        self.recipe_name = tk.StringVar(value="尚未載入檢測配方")
        self.reference_name = tk.StringVar(value="差異配方需要基準圖")
        self.totals = tk.StringVar(value="尚未檢測")
        self.chart_kind = tk.StringVar(value=next(iter(CHART_TYPES)))
        for caption, handler, label in (
            ("選擇資料夾", self.choose_folder, self.folder_name),
            ("載入檢測配方", self.choose_recipe, self.recipe_name),
            ("選擇基準圖", self.choose_reference, self.reference_name),
        ):
            row = ttk.Frame(self.form)
            row.pack(fill="x", pady=(0, 6))
            self.button(row, caption, handler,
                        enabled=(lambda: self.recipe is not None and self.recipe.mode == "difference")
                        if handler == self.choose_reference else lambda: True).pack(anchor="w")
            ttk.Label(row, textvariable=label, wraplength=335, style="Hint.TLabel").pack(anchor="w")
        self.button(self.form, "開始批次檢測", self.start_batch, primary=True,
                    enabled=lambda: self.folder is not None and self.recipe is not None and
                    (self.recipe.mode != "difference" or self.reference_path is not None)).pack(
                        fill="x", pady=(0, 7))
        export_row = ttk.Frame(self.form)
        export_row.pack(fill="x", pady=(0, 7))
        self.button(export_row, "匯出彙總 CSV", self.export_summary,
                    enabled=lambda: bool(self.results)).pack(side="left")
        self.button(export_row, "匯出量測 CSV", self.export_details,
                    enabled=lambda: bool(self.results)).pack(side="left", padx=5)
        ttk.Label(self.form, textvariable=self.totals).pack(anchor="w", pady=(0, 7))
        self.table = table(self.form, (("file", "檔名", 160), ("status", "判定", 65),
                                       ("count", "區域數", 65)), height=6)
        self.table.bind("<<TreeviewSelect>>", self.select_result)
        for event in ("<Button-1>", "<KeyPress>"):
            self.table.bind(event, lambda _: "break" if self.busy else None)
        self.views = ttk.Notebook(self.screen)
        self.views.pack(fill="both", expand=True)
        marked, statistics = ttk.Frame(self.views), ttk.Frame(self.views)
        self.views.add(marked, text="標註預覽")
        self.views.add(statistics, text="統計圖")
        self.preview = Preview(marked)
        self.preview.pack(fill="both", expand=True)
        self.button(marked, "匯出選取標註 PNG", self.export_overlay,
                    enabled=lambda: self.overlay is not None).pack(anchor="e", pady=5)
        self.detail = tk.Text(marked, height=5, wrap="char", state="disabled", borderwidth=1,
                              relief="solid", background="#f9fbfc", foreground="#162b36")
        self.detail.pack(fill="x")
        chart_row = ttk.Frame(statistics)
        chart_row.pack(fill="x", pady=5)
        chart_choice = ttk.Combobox(chart_row, textvariable=self.chart_kind,
                                   values=tuple(CHART_TYPES), state="readonly", width=22)
        chart_choice.pack(side="left")
        chart_choice.bind("<<ComboboxSelected>>", self.show_chart)
        self.controls.append((chart_choice, lambda: bool(self.results)))
        self.button(chart_row, "匯出圖表 PNG", self.export_chart,
                    enabled=lambda: bool(self.results)).pack(side="right")
        ttk.Label(statistics, text="面積使用像素平方；趨勢的橫軸序號對應彙總 CSV 順序。紅色叉號代表錯誤。",
                  wraplength=600, style="Hint.TLabel").pack(anchor="w")
        self.chart = Preview(statistics)
        self.chart.pack(fill="both", expand=True)
        self.update_buttons()

    def clear_results(self):
        """在輸入改變時清除舊量測及影像，避免誤用舊配方結果。"""
        self.results = []
        self.overlay = None
        self.table.delete(*self.table.get_children())
        self.preview.show(None)
        self.chart.show(None)
        self.set_detail("")
        self.totals.set("尚未檢測")
        self.update_buttons()

    def choose_folder(self):
        """選定目前層批次資料夾，取消時保留既有輸入。"""
        selected = filedialog.askdirectory(parent=self, initialdir=self.folder)
        if selected:
            self.folder = Path(selected)
            self.folder_name.set(selected)
            self.clear_results()

    def choose_recipe(self):
        """透過共用配方讀取器載入 JSON，驗證成功後才替換目前配方。"""
        path = choose_file(self, JSON_TYPES)
        if not path:
            return

        def loaded(recipe):
            """更新已驗證配方與基準圖需求，再清除上一批次。"""
            self.recipe, self.recipe_path = recipe, path
            self.recipe_name.set(f"{path.name}（{recipe.mode}；{len(recipe.rois) or '全圖'} ROI）")
            self.reference_name.set(str(self.reference_path) if recipe.mode == "difference" and
                                    self.reference_path else "差異配方需要基準圖" if
                                    recipe.mode == "difference" else "此配方不需基準圖")
            self.clear_results()
            self.status.set(f"已載入 {path.name}")

        self.perform("正在載入檢測配方…", lambda: load_recipe(path), loaded)

    def choose_reference(self):
        """選定差異配方使用的基準圖，讀取驗證於批次開始時執行。"""
        path = choose_file(self)
        if path:
            self.reference_path = path
            self.reference_name.set(str(path))
            self.clear_results()

    def start_batch(self):
        """固定本次輸入並由共用背景執行器逐檔套用檢測配方。"""
        folder, recipe, reference_path = self.folder, self.recipe, self.reference_path
        self.clear_results()
        self.perform("正在批次檢測圖片…", lambda: batch.inspect_folder(folder, recipe, reference_path),
                     self.show_results)

    def show_results(self, results):
        """填入逐檔判定與區域數，更新兩種統計的共用資料。"""
        self.results = results
        for index, result in enumerate(results):
            self.table.insert("", "end", iid=str(index), values=(
                result.path.name, result.status, len(result.items) if result.status != "Error" else "—",
            ))
        counts = batch.summarize(results)
        self.totals.set(f"共 {len(results)} 張　OK {counts['OK']}　NG {counts['NG']}　錯誤 {counts['Error']}")
        self.status.set(self.totals.get() if results else "資料夾內沒有 PNG 或 JPEG 圖片。")
        if results:
            self.show_chart()
            self.table.selection_set("0")
            self.select_result()

    def set_detail(self, text):
        """更新可複製的來源、ROI、量測及錯誤明細。"""
        self.detail.configure(state="normal")
        self.detail.delete("1.0", "end")
        self.detail.insert("1.0", text)
        self.detail.configure(state="disabled")

    def select_result(self, _event=None):
        """只為目前選取的成功檔重算標註，錯誤檔直接呈現保留的原因。"""
        selection = self.table.selection()
        if self.busy or not selection or not self.results:
            return
        result = self.results[int(selection[0])]
        self.overlay = None
        self.preview.show(None)
        lines = [f"{result.path}　{result.status}", f"ROI：{result.rois or '全圖'}"]
        lines.extend(f"{index}. ROI {item.roi}　({item.x}, {item.y})　{item.width}×{item.height} px　"
                     f"面積 {item.area} px²" +
                     (f" / {item.area_mm2:.6g} mm²" if item.area_mm2 is not None else "")
                     for index, item in enumerate(result.items, 1))
        lines.extend(value for value in (result.note, result.error) if value)
        self.set_detail("\n".join(lines))
        if result.status == "Error":
            self.status.set(result.error)
            self.update_buttons()
            return

        def shown(overlay):
            """僅將仍被選取的列顯示為可匯出的單張標註。"""
            if self.table.selection() != selection:
                self.select_result()
                return
            self.overlay = overlay
            self.preview.show(overlay)
            self.status.set(f"{result.path.name}　{result.status}　{len(result.items)} 個區域")

        self.perform("正在重算選取圖片的標註…",
                     lambda: batch.preview_result(result, self.recipe, self.reference_path), shown)

    def show_chart(self, _event=None):
        """按目前圖表種類呈現批次面積分布或逐張區域數。"""
        if self.results:
            self.chart.show(batch.draw_chart(self.results, CHART_TYPES[self.chart_kind.get()]))

    def sources(self):
        """列出本批次候選圖、配方及基準圖，供共用匯出器防止覆寫。"""
        return [result.path for result in self.results] + [
            path for path in (self.recipe_path, self.reference_path) if path is not None]

    def export_summary(self):
        """另存逐檔彙總 CSV，包含無區域和錯誤圖片。"""
        self.export("AOI批次彙總.csv", CSV_TYPES,
                    lambda path: batch.export_summary(path, self.results, sources=self.sources()), self.sources())

    def export_details(self):
        """另存逐區域量測 CSV，保留原圖座標、ROI 序號及實際面積。"""
        self.export("AOI批次量測.csv", CSV_TYPES,
                    lambda path: batch.export_details(path, self.results, sources=self.sources()), self.sources())

    def export_overlay(self):
        """將目前選取圖片的標註另存 PNG。"""
        self.export("AOI標註.png", PNG_TYPES, lambda path: write_image(path, self.overlay), self.sources())

    def export_chart(self):
        """將目前圖表種類的完整統計另存 PNG。"""
        self.export("AOI統計.png", PNG_TYPES,
                    lambda path: write_image(path, batch.draw_chart(
                        self.results, CHART_TYPES[self.chart_kind.get()])), self.sources())
