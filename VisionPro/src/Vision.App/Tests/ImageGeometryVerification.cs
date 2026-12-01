using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection;

namespace VisionPro
{
    internal static class ImageGeometryVerification
    {
        internal static void Run(string root)
        {
            Directory.CreateDirectory(root);
            ushort[] values = [10001, 10002, 10003, 20001, 20002, 20003, 30001, 30002, 65535];
            byte[]   pixels = new byte[24];

            for(int y = 0; y < 3; y++)
                for(int x = 0; x < 3; x++)
                    BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(y * 8 + x * 2, 2), values[y * 3 + x]);
            using var source  = NativeInspector.FromSamples(pixels, 3, 3, 8, PixelFormatKind.Mono16);
            using var resized = NativeImageGeometry.Resize(source, 6, 6, GeometryInterpolation.Nearest);
            Require(resized.Width == 6 && resized.Height == 6 && Value(resized, 1, 1) == 10001 && Value(resized, 2, 2) == 20002 && Value(resized, 5, 5) == 65535, "Resize 真值");
            using var linear = NativeImageGeometry.Resize(source, 6, 6);
            Require(Value(linear, 1, 1) == 12501, "Linear 插值真值");
            using VisionImage rotate = NativeImageGeometry.Rotate(source, 90, GeometryInterpolation.Nearest);
            Require(Value(rotate, 0, 0) == 10003 && Value(rotate, 2, 0) == 65535 && Value(rotate, 0, 2) == 10001, "Rotate 逆時針真值");
            using VisionImage flip = NativeImageGeometry.Flip(source, GeometryFlip.Both);
            Require(Value(flip, 0, 0) == 65535 && Value(flip, 2, 2) == 10001, "Flip 真值");
            using VisionImage crop = NativeImageGeometry.Crop(source, new Roi(1, 1, 2, 2));
            Require(crop.Width == 2 && crop.Height == 2 && Value(crop, 0, 0) == 20002 && Value(crop, 1, 1) == 65535, "Crop 座標真值");
            using VisionImage affine = NativeImageGeometry.Affine(source, 4, 3, [1, 0, 1, 0, 1, 0], GeometryInterpolation.Nearest);
            Require(Value(affine, 0, 0) == 0 && Value(affine, 1, 0) == 10001 && Value(affine, 3, 2) == 65535, "Affine 座標及零填邊");
            using VisionImage perspective = NativeImageGeometry.Perspective(source, 2, 3, [1, 0, 0, 0, 1, 0, .5, 0, 1], GeometryInterpolation.Nearest);
            Require(Value(perspective, 0, 1) == 20001 && Value(perspective, 1, 1) == 65535 && Value(perspective, 1, 2) == 0, "Perspective 座標及零填邊");
            Reject(() => NativeImageGeometry.Resize(source, 16384, 16384).Dispose(),                                    "超大輸出");
            Reject(() => NativeImageGeometry.Rotate(source, double.NaN).Dispose(),                                      "非有限角度");
            Reject(() => NativeImageGeometry.Flip(source, (GeometryFlip)4).Dispose(),                                   "未知翻轉方向");
            Reject(() => NativeImageGeometry.Crop(source, new Roi(2, 1, 2, 2)).Dispose(),                               "越界 Crop");
            Reject(() => NativeImageGeometry.Affine(source, 3, 3, [1, 0, 0, 0, 0, 0]).Dispose(),                        "奇異 Affine");
            Reject(() => NativeImageGeometry.Perspective(source, 3, 3, [1, 0, 0, 0, 1, 0, .5, 0, 1]).Dispose(),         "透視逆映射奇異點");
            Reject(() => NativeImageGeometry.Perspective(source, 3, 3, [1, 0, 0, 0, 1, 0, 0, 0, double.NaN]).Dispose(), "非法矩陣");
            Reject(() => NativeImageGeometry.Affine(source, 3, 3, [1, 2]).Dispose(),                                    "錯誤矩陣長度");
            Require(Value(source, 0, 0) == 10001 && Value(source, 2, 2) == 65535, "原圖被改寫");
            string path = Path.Combine(root, "geometry-" + Guid.NewGuid().ToString("N") + "-衍生.png");
            NativeImageGeometry.SavePng(crop, path);
            byte[] original = File.ReadAllBytes(path);
            Reject(() => NativeImageGeometry.SavePng(source, path), "覆寫已存在影像");
            Require(File.ReadAllBytes(path).SequenceEqual(original), "既有影像被改寫");
            Reject(() => NativeImageGeometry.SavePng(crop, path + ".jpg"), "非法有損輸出");
            using VisionImage restored = NativeInspector.Open(original);
            Require(restored.Width == 2 && restored.Height == 2 && restored.BitDepth == 16 && restored.Channels == 1 && Value(restored, 0, 0) == 20002 && Value(restored, 1, 1) == 65535, "16-bit PNG 往返真值");
            source.Dispose();
            Require(Value(crop, 0, 0) == 20002, "衍生影像未獨立擁有");
            using VisionImage color         = NativeInspector.FromSamples([0, 0, 255, 255, 0, 0], 2, 1, 6, PixelFormatKind.Bgr24);
            using VisionImage colorResize   = NativeImageGeometry.Resize(color, 4, 2, GeometryInterpolation.Nearest);
            using VisionImage colorRestored = NativeInspector.Open(NativeImageGeometry.EncodePng(colorResize));
            Require(colorRestored.Channels == 3 && colorRestored.BitDepth == 8 && NativePixelAccess.Read(colorRestored, 0, 0).Red == 255 && NativePixelAccess.Read(colorRestored, 3, 1).Blue == 255, "BGR8 PNG 往返");
            Console.WriteLine("PASS native/managed six engineering transforms, coordinate truth, 16-bit lossless PNG, no overwrite");
        }

        internal static void RunUi(string root)
        {
            Directory.CreateDirectory(root);
            using VisionImage         source = NativeInspector.FromSamples([1, 0, 2, 0, 3, 0, 4, 0], 2, 2, 4, PixelFormatKind.Mono16);
            using ImageGeometryDialog dialog = new(source);
            source.Dispose();
            Button        apply     = (Button)dialog.Controls.Find("_apply",          true).Single();
            Button        save      = (Button)dialog.Controls.Find("_save",           true).Single();
            ComboBox      operation = (ComboBox)dialog.Controls.Find("_operation",    true).Single();
            NumericUpDown width     = (NumericUpDown)dialog.Controls.Find("_width",   true).Single();
            NumericUpDown height    = (NumericUpDown)dialog.Controls.Find("_height",  true).Single();
            PictureBox    preview   = (PictureBox)dialog.Controls.Find("_resultView", true).Single();
            Require(apply.Enabled && !save.Enabled && operation.Items.Count == 6, "固定 Designer 控件初始狀態");

            // Run the actual async UI transform handler with an STA message pump, not a simulated output.
            width.Value  = 4;
            height.Value = 4;
            MethodInfo method = typeof(ImageGeometryDialog).GetMethod("ApplyAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Task       task   = (Task)method.Invoke(dialog, null)!;
            Stopwatch  timer  = Stopwatch.StartNew();

            while(!task.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(10))
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }
            Require(task.IsCompleted, "STA 預覽操作逾時");
            task.GetAwaiter().GetResult();
            Require(save.Enabled && preview.Image is { Width: 4, Height: 4 }, "真實 UI 預覽未產生");
            operation.SelectedIndex = 1;
            Require(!save.Enabled && preview.Image is null, "改變操作仍可保存舊結果");
            using Bitmap bitmap = new(dialog.Width, dialog.Height);
            dialog.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
            using ImageGeometryDialog empty = new();
            Require(!((Button)empty.Controls.Find("_apply", true).Single()).Enabled, "無影像卻允許變換");
            Console.WriteLine("PASS fixed Designer geometry UI, retained source, real async preview, stale output invalidation");
        }

        private static ushort Value(VisionImage image, int x, int y) => NativePixelAccess.Read(image, x, y).MonoDn!.Value;

        private static void Require(bool result, string message)
        {
            if(!result)
            {
                throw new InvalidDataException("Geometry verification：" + message);
            }
        }

        private static void Reject(Action action, string message)
        {
            try
            {
                action();
            }
            catch(Exception error) when(error is ArgumentException or InvalidDataException or IOException)
            {
                return;
            }
            throw new InvalidDataException("Geometry 未拒絕：" + message);
        }
    }
}
