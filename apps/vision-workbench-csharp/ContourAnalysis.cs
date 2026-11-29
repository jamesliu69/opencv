using System.Drawing;
using System.Runtime.InteropServices;

namespace VisionWorkbench;

/// <summary>對應 OpenCV 的外輪廓、平面、兩層、完整樹及標籤圖擷取模式。</summary>
internal enum ContourRetrieval { External = 0, List = 1, CComp = 2, Tree = 3, FloodFill = 4 }

/// <summary>對應保留逐點、壓縮直線段與兩種 Teh–Chin 輪廓近似。</summary>
internal enum ContourApproximation { None = 1, Simple = 2, Tc89L1 = 3, Tc89KCos = 4 }

/// <summary>保留 OpenCV 的點序與階層索引；面積為絕對多邊形面積，周長包含封閉邊。</summary>
internal sealed record ContourResult(IReadOnlyList<Point> Points, int Next, int Previous, int FirstChild,
    int Parent, Rectangle Bounds, double Area, double Perimeter);

/// <summary>由自建 DLL 擷取輪廓並複製至受控記憶體，不轉移來源影像的擁有權。</summary>
internal static class ContourAnalysis
{
    /// <summary>擷取 8UC1 二值輪廓或 CComp／FloodFill 的 32SC1 標籤輪廓；來源樣本保持不變。</summary>
    internal static ContourResult[] Find(NativeImage input, ContourRetrieval retrieval,
        ContourApproximation approximation, Point offset = default, bool linkRuns = false)
    {
        ArgumentNullException.ThrowIfNull(input);
        NativeVision.Check(FindNative(input, retrieval, approximation, offset.X, offset.Y,
            linkRuns ? 1 : 0, out IntPtr pointer, out int count));
        return ReadResults(pointer, count);
    }

    /// <summary>只擷取輪廓及量測，所有階層索引設為 -1。平面清單由 OpenCV 選用 TRUCO 路徑。</summary>
    internal static ContourResult[] FindWithoutHierarchy(NativeImage input, ContourRetrieval retrieval,
        ContourApproximation approximation, Point offset = default, bool linkRuns = false)
    {
        ArgumentNullException.ThrowIfNull(input);
        NativeVision.Check(FindFlatNative(input, retrieval, approximation, offset.X, offset.Y,
            linkRuns ? 1 : 0, out IntPtr pointer, out int count));
        return ReadResults(pointer, count);
    }

    /// <summary>接管原生結果，複製各輪廓與量測後一併釋放。</summary>
    private static ContourResult[] ReadResults(IntPtr pointer, int count)
    {
        using var native = new ContourSet(pointer);
        var contours = new ContourResult[count];
        for (int index = 0; index < count; index++)
        {
            NativeVision.Check(InfoNative(native, index, out ContourInfo info, out int pointCount));
            var xy = new int[checked(pointCount * 2)];
            NativeVision.Check(CopyPointsNative(native, index, xy, xy.Length));
            var points = new Point[pointCount];
            for (int p = 0; p < points.Length; p++)
                points[p] = new Point(xy[p * 2], xy[p * 2 + 1]);
            contours[index] = new ContourResult(Array.AsReadOnly(points), info.Next, info.Previous,
                info.FirstChild, info.Parent, new Rectangle(info.X, info.Y, info.Width, info.Height),
                info.Area, info.Perimeter);
        }
        return contours;
    }

    /// <summary>與原生 ContourInfo 的八個 int 及兩個 double 維持相同欄位順序。</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ContourInfo
    {
        internal int Next, Previous, FirstChild, Parent, X, Y, Width, Height;
        internal double Area, Perimeter;
    }

    /// <summary>在資訊與點複製期間保留原生結果，離開 Find 時釋放整批輪廓。</summary>
    private sealed class ContourSet : SafeHandle
    {
        /// <summary>接管成功擷取回傳的唯一原生結果指標。</summary>
        internal ContourSet(IntPtr pointer) : base(IntPtr.Zero, true) => SetHandle(pointer);

        /// <summary>表示此控點未持有原生結果。</summary>
        public override bool IsInvalid => handle == IntPtr.Zero;

        /// <summary>由 SafeHandle 在 Dispose 或回收時呼叫同一 DLL 釋放結果。</summary>
        protected override bool ReleaseHandle()
        {
            ReleaseNative(handle);
            return true;
        }
    }

    /// <summary>以狀態碼與唯一結果指標取得整批原生輪廓。</summary>
    [DllImport(NativeVision.Library, EntryPoint = "vw_contours_find", CallingConvention = CallingConvention.Cdecl)]
    private static extern int FindNative(NativeImage input, ContourRetrieval retrieval, ContourApproximation approximation,
        int offsetX, int offsetY, int linkRuns, out IntPtr output, out int count);

    /// <summary>呼叫不輸出階層的原生重載並取得結果控點。</summary>
    [DllImport(NativeVision.Library, EntryPoint = "vw_contours_find_flat", CallingConvention = CallingConvention.Cdecl)]
    private static extern int FindFlatNative(NativeImage input, ContourRetrieval retrieval, ContourApproximation approximation,
        int offsetX, int offsetY, int linkRuns, out IntPtr output, out int count);

    /// <summary>讀取指定輪廓的階層、外框、量測與點數。</summary>
    [DllImport(NativeVision.Library, EntryPoint = "vw_contour_info", CallingConvention = CallingConvention.Cdecl)]
    private static extern int InfoNative(ContourSet contours, int index, out ContourInfo info, out int pointCount);

    /// <summary>用受控陣列實際容量限制原生點座標複製。</summary>
    [DllImport(NativeVision.Library, EntryPoint = "vw_contour_copy_points", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CopyPointsNative(ContourSet contours, int index, [Out] int[] xy, int capacity);

    /// <summary>釋放原生輪廓結果，不影響其他原生影像控點。</summary>
    [DllImport(NativeVision.Library, EntryPoint = "vw_contours_release", CallingConvention = CallingConvention.Cdecl)]
    private static extern void ReleaseNative(IntPtr contours);
}
