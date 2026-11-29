using System.Drawing;
using System.Runtime.InteropServices;

namespace VisionWorkbench;

/// <summary>由正式輪廓入口驗證幾何量測、階層、標籤圖、LinkRuns 與輸入保護。</summary>
internal static class ContourVerification
{
    /// <summary>以固定像素圖案執行實際 OpenCV 輪廓擷取，失敗時保留具體情境。</summary>
    internal static void Run()
    {
        VerifyMeasurements();
        VerifyHierarchy();
        VerifyLabels();
        VerifyLinkRuns();
        VerifyWithoutHierarchy();
        VerifyRejections();
        VerifyOutputLimits();
    }

    /// <summary>區分輪廓多邊形面積與亮像素數，並核對近似、封閉周長及偏移精度。</summary>
    private static void VerifyMeasurements()
    {
        byte[] samples = new byte[9 * 8];
        Fill(samples, 9, new Rectangle(2, 1, 5, 4), (byte)17);
        using var input = NativeImage.FromSamples(samples, 9, 8, ImageDepth.UInt8, 1);
        foreach (ContourApproximation approximation in Enum.GetValues<ContourApproximation>())
        {
            ContourResult[] contours = ContourAnalysis.Find(input, ContourRetrieval.External, approximation);
            Require(contours.Length == 1, "實心矩形應有一個外輪廓。");
            ContourResult rectangle = contours[0];
            Require(rectangle.Bounds == new Rectangle(2, 1, 5, 4) && rectangle.Area == 12 && rectangle.Perimeter == 14,
                "矩形應回傳 12 平方像素的多邊形面積及 14 像素的封閉周長。");
            Require(rectangle.Points.Count == (approximation == ContourApproximation.None ? 14 : 4),
                "矩形近似的點數不符。");
            CheckHierarchy(contours);
        }
        ContourResult original = ContourAnalysis.Find(input, ContourRetrieval.Tree, ContourApproximation.Simple).Single();
        foreach (Point offset in new[] { new Point(30, -20), new Point(int.MaxValue - 9, int.MinValue) })
        {
            ContourResult shifted = ContourAnalysis.Find(input, ContourRetrieval.Tree, ContourApproximation.Simple, offset).Single();
            Require(shifted.Points.SequenceEqual(original.Points.Select(point => new Point(point.X + offset.X, point.Y + offset.Y)))
                && shifted.Bounds == new Rectangle(original.Bounds.X + offset.X, original.Bounds.Y + offset.Y, 5, 4)
                && shifted.Area == original.Area && shifted.Perimeter == original.Perimeter,
                "偏移應只平移點與外框，且保持面積與周長精度。");
        }
        Require(input.CopySamples().AsSpan().SequenceEqual(samples), "輪廓擷取改動了來源影像。");

        using var blank = NativeImage.FromSamples(new byte[12], 4, 3, ImageDepth.UInt8, 1);
        using var single = NativeImage.FromSamples([255], 1, 1, ImageDepth.UInt8, 1);
        using var line = NativeImage.FromSamples([1, 1, 1, 1, 1], 5, 1, ImageDepth.UInt8, 1);
        Require(ContourAnalysis.Find(blank, ContourRetrieval.Tree, ContourApproximation.Simple).Length == 0,
            "全黑影像應成功回傳空輪廓。");
        ContourResult pixel = ContourAnalysis.Find(single, ContourRetrieval.External, ContourApproximation.Simple).Single();
        Require(pixel.Points.SequenceEqual(new[] { Point.Empty }) && pixel.Bounds == new Rectangle(0, 0, 1, 1)
            && pixel.Area == 0 && pixel.Perimeter == 0, "單像素輪廓的點、外框或退化量測不符。");
        ContourResult stroke = ContourAnalysis.Find(line, ContourRetrieval.External, ContourApproximation.None).Single();
        Require(stroke.Bounds == new Rectangle(0, 0, 5, 1) && stroke.Area == 0 && stroke.Perimeter == 8,
            "觸及圖邊的線段應保留零面積與往返封閉周長。");
    }

    /// <summary>以兩個外物件及四層巢狀邊界，核對 External、List、CComp 與 Tree 的拓撲。</summary>
    private static void VerifyHierarchy()
    {
        byte[] samples = NestedSamples();
        using var input = NativeImage.FromSamples(samples, 28, 22, ImageDepth.UInt8, 1);
        foreach (ContourRetrieval retrieval in new[] { ContourRetrieval.External, ContourRetrieval.List, ContourRetrieval.CComp, ContourRetrieval.Tree })
        {
            foreach (ContourApproximation approximation in Enum.GetValues<ContourApproximation>())
            {
                ContourResult[] contours = ContourAnalysis.Find(input, retrieval, approximation);
                CheckHierarchy(contours);
                Require(contours.Length == (retrieval == ContourRetrieval.External ? 2 : 5), $"{retrieval} 輪廓數不符。");
                int[] depths = contours.Select((_, index) => Depth(contours, index)).Order().ToArray();
                int[] expected = retrieval switch
                {
                    ContourRetrieval.External => [0, 0],
                    ContourRetrieval.List => [0, 0, 0, 0, 0],
                    ContourRetrieval.CComp => [0, 0, 0, 1, 1],
                    _ => [0, 0, 1, 2, 3]
                };
                Require(depths.SequenceEqual(expected), $"{retrieval} 的階層深度不符。");
            }
        }
        ContourResult[] tree = ContourAnalysis.Find(input, ContourRetrieval.Tree, ContourApproximation.Simple);
        int outer = Array.FindIndex(tree, contour => contour.Bounds == new Rectangle(1, 1, 17, 19));
        Require(outer >= 0, "巢狀外輪廓的外框不符。");
        int hole = tree[outer].FirstChild;
        int island = hole < 0 ? -1 : tree[hole].FirstChild;
        int inner = island < 0 ? -1 : tree[island].FirstChild;
        Require(hole >= 0 && island >= 0 && inner >= 0
            && tree[hole].Bounds == new Rectangle(3, 3, 13, 15)
            && tree[island].Bounds == new Rectangle(7, 7, 5, 7)
            && tree[inner].Bounds == new Rectangle(7, 8, 5, 5), "完整樹的孔洞與島嶼位置不符。");
        Require(input.CopySamples().AsSpan().SequenceEqual(samples), "階層擷取改動了來源影像。");
    }

    /// <summary>以相鄰的不同整數標籤確認未先二值化，並核對 CComp 與 FloodFill 的一致結果。</summary>
    private static void VerifyLabels()
    {
        int[] samples = new int[9 * 5];
        Fill(samples, 9, new Rectangle(1, 1, 3, 3), 2);
        Fill(samples, 9, new Rectangle(4, 1, 3, 3), 1073741823);
        byte[] bytes = MemoryMarshal.AsBytes(samples.AsSpan()).ToArray();
        using var input = NativeImage.FromSamples(bytes, 9, 5, ImageDepth.Int32, 1);
        foreach (ContourApproximation approximation in Enum.GetValues<ContourApproximation>())
        {
            ContourResult[] ccomp = ContourAnalysis.Find(input, ContourRetrieval.CComp, approximation);
            ContourResult[] flood = ContourAnalysis.Find(input, ContourRetrieval.FloodFill, approximation);
            CheckHierarchy(ccomp);
            Require(ccomp.Length == 3, "兩個相鄰標籤應保留兩個物件及一個背景輪廓。");
            Require(ccomp.Any(contour => contour.Bounds == new Rectangle(1, 1, 3, 3) && contour.Area == 4 && contour.Perimeter == 8)
                && ccomp.Any(contour => contour.Bounds == new Rectangle(4, 1, 3, 3) && contour.Area == 4 && contour.Perimeter == 8),
                "標籤物件不應合併成單一二值區塊。");
            Require(Equal(ccomp, flood), "32SC1 的 CComp 與 FloodFill 應回傳相同輪廓與階層。");
        }
        Require(input.CopySamples().AsSpan().SequenceEqual(bytes), "輪廓擷取改動了 32SC1 標籤樣本。");

        using var edge = NativeImage.FromSamples([0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0], 2, 2, ImageDepth.Int32, 1);
        foreach (ContourRetrieval retrieval in new[] { ContourRetrieval.CComp, ContourRetrieval.FloodFill })
        {
            ContourResult[] boundary = ContourAnalysis.Find(edge, retrieval, ContourApproximation.Simple);
            Require(boundary.Length == 2 && boundary[0].Points.SequenceEqual(new[] { new Point(1, 1), new Point(0, 2), new Point(-1, 1), Point.Empty })
                && boundary[0].Bounds == new Rectangle(-1, 0, 3, 3)
                && boundary[1].Points.SequenceEqual(new[] { new Point(0, 1) }),
                "標籤圖背景應保留負座標與超出圖幅的合法輪廓點。");
            ContourResult[] shifted = ContourAnalysis.Find(edge, retrieval, ContourApproximation.Simple, new Point(-5, -7));
            Require(shifted[0].Points.SequenceEqual(boundary[0].Points.Select(point => new Point(point.X - 5, point.Y - 7))),
                "標籤圖背景的負座標偏移不符。");
            ContourResult[] limit = ContourAnalysis.Find(edge, retrieval, ContourApproximation.Simple, new Point(int.MaxValue - 2, int.MinValue));
            Require(limit[0].Bounds.Right == int.MaxValue && limit[0].Bounds.Top == int.MinValue,
                "恰好可表示的標籤輪廓外框不應被拒絕。");
            Reject(() => ContourAnalysis.Find(edge, retrieval, ContourApproximation.Simple, new Point(int.MinValue, int.MinValue)));
            Reject(() => ContourAnalysis.Find(edge, retrieval, ContourApproximation.Simple, new Point(int.MaxValue - 1, 0)));
        }
    }

    /// <summary>核對固定 SDK 的 LinkRuns 原始平面階層、矩形量測與來源不變性。</summary>
    private static void VerifyLinkRuns()
    {
        byte[] samples = NestedSamples();
        using var input = NativeImage.FromSamples(samples, 28, 22, ImageDepth.UInt8, 1);
        ContourResult[] contours = ContourAnalysis.Find(input, ContourRetrieval.CComp, ContourApproximation.Simple, linkRuns: true);
        CheckHierarchy(contours);
        // OpenCV 5.2 的 LinkRunner::convertLinks 將外邊界與孔洞都串為根節點的兄弟。
        Require(contours.Length == 5 && contours.All(contour => contour.Parent == -1 && contour.FirstChild == -1),
            "固定 SDK 的 LinkRuns 應保留五個輪廓與原始平面階層。");
        Require(input.CopySamples().AsSpan().SequenceEqual(samples), "LinkRuns 改動了來源影像。");
        byte[] rectangle = new byte[8 * 6];
        Fill(rectangle, 8, new Rectangle(1, 1, 5, 4), (byte)3);
        using var solid = NativeImage.FromSamples(rectangle, 8, 6, ImageDepth.UInt8, 1);
        ContourResult result = ContourAnalysis.Find(solid, ContourRetrieval.CComp, ContourApproximation.Simple, linkRuns: true).Single();
        Require(result.Bounds == new Rectangle(1, 1, 5, 4) && result.Area == 12 && result.Perimeter == 14,
            "LinkRuns 矩形的量測不符。");
    }

    /// <summary>核對不輸出階層的重載、8 位元有號遮罩和原始資料保護。</summary>
    private static void VerifyWithoutHierarchy()
    {
        byte[] mask = NestedSamples();
        using var input = NativeImage.FromSamples(mask, 28, 22, ImageDepth.UInt8, 1);
        foreach (ContourRetrieval retrieval in new[] { ContourRetrieval.External, ContourRetrieval.List,
            ContourRetrieval.CComp, ContourRetrieval.Tree })
        {
            foreach (ContourApproximation approximation in Enum.GetValues<ContourApproximation>())
            {
                ContourResult[] results = ContourAnalysis.FindWithoutHierarchy(input, retrieval, approximation);
                Require(results.Length == (retrieval == ContourRetrieval.External ? 2 : 5)
                    && results.All(item => item is { Next: -1, Previous: -1, FirstChild: -1, Parent: -1 }),
                    $"{retrieval} 無階層輸出的輪廓數或索引不符。");
            }
        }

        var signedMask = mask.Select(value => value == 0 ? (byte)0 : (byte)128).ToArray();
        using var signed = NativeImage.FromSamples(signedMask, 28, 22, ImageDepth.Int8, 1);
        ContourResult[] original = ContourAnalysis.Find(input, ContourRetrieval.CComp, ContourApproximation.Simple, linkRuns: true);
        ContourResult[] signedHierarchy = ContourAnalysis.Find(signed, ContourRetrieval.CComp, ContourApproximation.Simple, linkRuns: true);
        ContourResult[] flat = ContourAnalysis.FindWithoutHierarchy(signed, ContourRetrieval.CComp, ContourApproximation.Simple, linkRuns: true);
        Require(Equal(original, signedHierarchy) && flat.Length == original.Length
            && flat.Zip(original).All(pair => pair.First.Points.SequenceEqual(pair.Second.Points)
                && pair.First is { Next: -1, Previous: -1, FirstChild: -1, Parent: -1 }),
            "8SC1 LinkRuns 的正負樣本語意、點序或無階層索引不符。");

        using var labels = NativeImage.FromSamples([0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0],
            2, 2, ImageDepth.Int32, 1);
        ContourResult[] shifted = ContourAnalysis.FindWithoutHierarchy(labels, ContourRetrieval.FloodFill,
            ContourApproximation.Simple, new Point(7, -3));
        Require(shifted.Length == 2 && shifted[0].Bounds == new Rectangle(6, -3, 3, 3),
            "無階層標籤的外框及偏移不符。");
        Reject(() => ContourAnalysis.FindWithoutHierarchy(labels, ContourRetrieval.FloodFill,
            ContourApproximation.Simple, new Point(int.MinValue, 0)));
        Require(input.CopySamples().AsSpan().SequenceEqual(mask) && signed.CopySamples().AsSpan().SequenceEqual(signedMask),
            "無階層提取改動了來源樣本。");
    }

    /// <summary>確認型別、模式、標籤旗標、圖幅與偏移的無效組合在橋接邊界被拒絕。</summary>
    private static void VerifyRejections()
    {
        using var input = NativeImage.FromSamples([0, 255, 0], 3, 1, ImageDepth.UInt8, 1);
        using var color = NativeImage.FromSamples([0, 255, 0], 1, 1, ImageDepth.UInt8, 3);
        using var signed = NativeImage.FromSamples([0], 1, 1, ImageDepth.Int8, 1);
        using var boolean = NativeImage.FromSamples([1], 1, 1, ImageDepth.Boolean, 1);
        using var label = NativeImage.FromSamples([1, 0, 0, 0], 1, 1, ImageDepth.Int32, 1);
        using var negativeLabel = NativeImage.FromSamples([255, 255, 255, 255], 1, 1, ImageDepth.Int32, 1);
        using var flagLabel = NativeImage.FromSamples([0, 0, 0, 64], 1, 1, ImageDepth.Int32, 1);
        using var wide = NativeImage.FromSamples(new byte[16385], 16385, 1, ImageDepth.UInt8, 1);
        Reject(() => ContourAnalysis.Find(input, (ContourRetrieval)(-1), ContourApproximation.Simple));
        Reject(() => ContourAnalysis.Find(input, (ContourRetrieval)5, ContourApproximation.Simple));
        Reject(() => ContourAnalysis.Find(input, ContourRetrieval.Tree, (ContourApproximation)0));
        Reject(() => ContourAnalysis.Find(input, ContourRetrieval.Tree, (ContourApproximation)5));
        Reject(() => ContourAnalysis.Find(input, ContourRetrieval.FloodFill, ContourApproximation.Simple));
        foreach (NativeImage invalid in new[] { color, signed, boolean, label })
            Reject(() => ContourAnalysis.Find(invalid, ContourRetrieval.Tree, ContourApproximation.Simple));
        foreach (NativeImage invalid in new[] { negativeLabel, flagLabel })
            Reject(() => ContourAnalysis.Find(invalid, ContourRetrieval.FloodFill, ContourApproximation.Simple));
        Reject(() => ContourAnalysis.Find(wide, ContourRetrieval.Tree, ContourApproximation.Simple));
        Reject(() => ContourAnalysis.Find(input, ContourRetrieval.Tree, ContourApproximation.Simple, new Point(int.MaxValue, 0)));
        Reject(() => ContourAnalysis.Find(input, ContourRetrieval.CComp, ContourApproximation.Simple, new Point(1, 0), linkRuns: true));
        Reject(() => ContourAnalysis.Find(input, ContourRetrieval.Tree, ContourApproximation.Simple, linkRuns: true));
        Reject(() => ContourAnalysis.Find(input, ContourRetrieval.CComp, ContourApproximation.None, linkRuns: true));
        Reject(() => ContourAnalysis.Find(label, ContourRetrieval.CComp, ContourApproximation.Simple, linkRuns: true));
        Reject(() => ContourAnalysis.Find(null!, ContourRetrieval.Tree, ContourApproximation.Simple));
        var disposed = NativeImage.FromSamples([1], 1, 1, ImageDepth.UInt8, 1);
        disposed.Dispose();
        Reject(() => ContourAnalysis.Find(disposed, ContourRetrieval.Tree, ContourApproximation.Simple));
        Require(ContourAnalysis.Find(input, ContourRetrieval.Tree, ContourApproximation.Simple).Length == 1,
            "拒絕無效輸入後應仍可成功擷取。");
    }

    /// <summary>在搬移至受控陣列前拒絕過多物件或頂點，並確認改用 Simple 可保留同一物件。</summary>
    private static void VerifyOutputLimits()
    {
        var noise = new byte[203 * 203];
        for (int y = 0; y < 203; y += 2)
            for (int x = 0; x < 203; x += 2)
                noise[y * 203 + x] = 255;
        using var crowded = NativeImage.FromSamples(noise, 203, 203, ImageDepth.UInt8, 1);
        Reject(() => ContourAnalysis.Find(crowded, ContourRetrieval.External, ContourApproximation.Simple));
        var snake = new byte[1200 * 1000];
        for (int y = 0; y < 1000; y++)
            if (y % 2 == 0)
                snake.AsSpan(y * 1200, 1200).Fill(255);
            else
                snake[y * 1200 + (y % 4 == 1 ? 1199 : 0)] = 255;
        using var dense = NativeImage.FromSamples(snake, 1200, 1000, ImageDepth.UInt8, 1);
        Reject(() => ContourAnalysis.Find(dense, ContourRetrieval.External, ContourApproximation.None));
        Require(ContourAnalysis.Find(dense, ContourRetrieval.External, ContourApproximation.Simple).Length == 1,
            "頂點超限的單一蛇形物件應可改用 Simple 近似。");
    }

    /// <summary>產生兩個物件與四層巢狀輪廓，供一般掃描與 LinkRuns 共用。</summary>
    private static byte[] NestedSamples()
    {
        var samples = new byte[28 * 22];
        Fill(samples, 28, new Rectangle(1, 1, 17, 19), (byte)255);
        Fill(samples, 28, new Rectangle(4, 4, 11, 13), (byte)0);
        Fill(samples, 28, new Rectangle(7, 7, 5, 7), (byte)255);
        Fill(samples, 28, new Rectangle(8, 9, 3, 3), (byte)0);
        Fill(samples, 28, new Rectangle(21, 2, 4, 5), (byte)255);
        return samples;
    }

    /// <summary>直接填入測試像素或標籤，不經其他影像演算法產生預期圖案。</summary>
    private static void Fill<T>(T[] samples, int width, Rectangle rectangle, T value)
    {
        for (int y = rectangle.Top; y < rectangle.Bottom; y++)
            samples.AsSpan(y * width + rectangle.Left, rectangle.Width).Fill(value);
    }

    /// <summary>核對索引範圍、兄弟雙向連結、父子關係與階層無循環。</summary>
    private static void CheckHierarchy(ContourResult[] contours)
    {
        for (int i = 0; i < contours.Length; i++)
        {
            ContourResult contour = contours[i];
            foreach (int index in new[] { contour.Next, contour.Previous, contour.FirstChild, contour.Parent })
                Require(index >= -1 && index < contours.Length && index != i, "輪廓階層含無效索引或自我連結。");
            if (contour.Next >= 0)
                Require(contours[contour.Next].Previous == i && contours[contour.Next].Parent == contour.Parent,
                    "輪廓的下一個兄弟未正確連回。");
            if (contour.Previous >= 0)
                Require(contours[contour.Previous].Next == i && contours[contour.Previous].Parent == contour.Parent,
                    "輪廓的上一個兄弟未正確連回。");
            if (contour.FirstChild >= 0)
                Require(contours[contour.FirstChild].Parent == i && contours[contour.FirstChild].Previous == -1,
                    "輪廓的首個子項未指回父項。");
            if (contour.Parent >= 0)
            {
                int sibling = contours[contour.Parent].FirstChild;
                int steps = 0;
                while (sibling >= 0 && sibling != i && steps++ < contours.Length)
                    sibling = contours[sibling].Next;
                Require(sibling == i, "父輪廓的子項鏈未包含目前輪廓。");
            }
            _ = Depth(contours, i);
        }
    }

    /// <summary>沿父項計算深度，並拒絕循環或越界的階層。</summary>
    private static int Depth(ContourResult[] contours, int index)
    {
        int depth = 0;
        while (contours[index].Parent >= 0)
        {
            index = contours[index].Parent;
            Require(index < contours.Length && ++depth < contours.Length, "輪廓父項鏈越界或循環。");
        }
        return depth;
    }

    /// <summary>逐項比對點序、階層與量測，避免以集合排序掩蓋索引差異。</summary>
    private static bool Equal(ContourResult[] left, ContourResult[] right) => left.Length == right.Length
        && left.Zip(right).All(pair => pair.First with { Points = pair.Second.Points } == pair.Second
            && pair.First.Points.SequenceEqual(pair.Second.Points));

    /// <summary>確認預期無效的輸入失敗，不吞掉記憶體或 DLL 載入等非預期例外。</summary>
    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ObjectDisposedException) { return; }
        throw new InvalidOperationException("不合法的輪廓輸入被接受。");
    }

    /// <summary>在驗收條件不符時回報能定位情境的訊息。</summary>
    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
