using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using ZXing;
using ZXing.Common;

namespace VisionPro
{
    internal enum IndustrialCodeKind
    {
        Qr         = 0,
        DataMatrix = 1,
        Code39     = 2,
        Code128    = 3,
        Ean8       = 4,
        Ean13      = 5,
        UpcA       = 6,
        UpcE       = 7,
    }

    /// <summary>解碼器的定位點（原圖座標）；一維碼通常為掃描線端點，非四個外框角點。</summary>
    internal sealed record IndustrialCodeObservation(IndustrialCodeKind Kind, string Text, PointF[] Points)
    {
        internal bool Matches(string expected) => string.Equals(Text, expected, StringComparison.Ordinal);
    }

    internal static class IndustrialCodes
    {
        /// <summary>
        ///     指定碼制解碼。多碼搜尋可能合併相同內容或漏檢，不應作為實體碼數量保證。
        ///     16-bit 影像固定轉為 8-bit 解碼資料；回傳實際定位點而非推估角點。
        /// </summary>
        internal static IndustrialCodeObservation[] Decode(VisionImage image, Roi? roi, IndustrialCodeKind kind)
        {
            ArgumentNullException.ThrowIfNull(image);

            BarcodeFormat format = kind switch
                                   {
                                       IndustrialCodeKind.Qr         => BarcodeFormat.QR_CODE,
                                       IndustrialCodeKind.DataMatrix => BarcodeFormat.DATA_MATRIX,
                                       IndustrialCodeKind.Code39     => BarcodeFormat.CODE_39,
                                       IndustrialCodeKind.Code128    => BarcodeFormat.CODE_128,
                                       IndustrialCodeKind.Ean8       => BarcodeFormat.EAN_8,
                                       IndustrialCodeKind.Ean13      => BarcodeFormat.EAN_13,
                                       IndustrialCodeKind.UpcA       => BarcodeFormat.UPC_A,
                                       IndustrialCodeKind.UpcE       => BarcodeFormat.UPC_E,
                                       var _                         => throw new ArgumentOutOfRangeException(nameof(kind)),
                                   };
            using var bitmap = CodeImage.Crop(image, roi, out var region);
            byte[]    pixels = CodeImage.BgrPixels(bitmap);
            var       reader = new BarcodeReaderGeneric { Options = new DecodingOptions { PossibleFormats = [format], TryHarder = true, TryInverted = true, UseCode39ExtendedMode = false } };

            // 先讓 multi decoder 搜尋，再以單碼解碼補足不支援 multi 的碼制。
            var results = reader.DecodeMultiple(pixels, bitmap.Width, bitmap.Height, RGBLuminanceSource.BitmapFormat.BGR24);

            if(results is not { Length: > 0 })
            {
                var single = reader.Decode(pixels, bitmap.Width, bitmap.Height, RGBLuminanceSource.BitmapFormat.BGR24);

                if(single is null)
                {
                    return [];
                }
                results = [single];
            }
            var observations = new List<IndustrialCodeObservation>();

            foreach(var result in results)
            {
                if(result.BarcodeFormat != format || string.IsNullOrEmpty(result.Text))
                {
                    continue;
                }

                var points = (result.ResultPoints ?? []).Where(p => p is not null)
                                                        .Select(p =>
                                                        {
                                                            if(!float.IsFinite(p.X) || !float.IsFinite(p.Y) || p.X < 0 || p.Y < 0 || p.X >= bitmap.Width || p.Y >= bitmap.Height)
                                                            {
                                                                throw new InvalidDataException("條碼定位點超出解碼區域。");
                                                            }
                                                            return new PointF(p.X + region.X, p.Y + region.Y);
                                                        })
                                                        .ToArray();
                observations.Add(new IndustrialCodeObservation(kind, result.Text, points));
            }
            return observations.ToArray();
        }
    }

    /// <summary>解碼與 OCR 共用的 ROI 8-bit BGR 影像；原始 VisionImage 不變更。</summary>
    internal static class CodeImage
    {
        internal static Bitmap Crop(VisionImage image, Roi? roi, out Roi region)
        {
            region = roi ?? new Roi(0, 0, image.Width, image.Height);

            if(!region.Fits(image.Width, image.Height))
            {
                throw new InvalidDataException("文字／條碼 ROI 必須完全位於影像內。");
            }
            var preview = NativeInspector.Preview(image);

            if(region.X == 0 && region.Y == 0 && region.Width == image.Width && region.Height == image.Height)
            {
                return preview;
            }

            using(preview)
                return preview.Clone(new Rectangle(region.X, region.Y, region.Width, region.Height), PixelFormat.Format24bppRgb);
        }

        internal static byte[] BgrPixels(Bitmap bitmap)
        {
            int rowLength = checked(bitmap.Width * 3);
            var pixels    = new byte[checked(rowLength * bitmap.Height)];
            var data      = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);

            try
            {
                if(Math.Abs((long)data.Stride) < rowLength)
                {
                    throw new InvalidDataException("解碼影像 stride 無效。");
                }

                for(int y = 0; y < bitmap.Height; y++)
                    Marshal.Copy(IntPtr.Add(data.Scan0, checked(y * data.Stride)), pixels, y * rowLength, rowLength);
                return pixels;
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
        }
    }
}
