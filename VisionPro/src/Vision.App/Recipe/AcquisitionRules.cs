using System.Xml;

namespace VisionPro
{
    internal static class AcquisitionRules
    {
        internal static FramePixelFormat FormatOf(VisionImage image) => (image.Channels, image.BitDepth) switch
                                                                        {
                                                                            (1, 8)  => FramePixelFormat.Mono8,
                                                                            (1, 16) => FramePixelFormat.Mono16,
                                                                            (3, 8)  => FramePixelFormat.Bgr24,
                                                                            (3, 16) => FramePixelFormat.Bgr48,
                                                                            var _   => throw new InvalidDataException("原生影像像素格式無效。"),
                                                                        };

        internal static void Validate(Recipe recipe)
        {
            if(recipe.Acquisition is { } requirement)
            {
                if(requirement.CameraId is { } id && (id.Length is < 1 or > 128 || id.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_' or '.'))))
                {
                    throw new ArgumentException("相機識別請使用 1–128 個英數字、點、底線或連字號；不可使用設備路徑。");
                }

                if(requirement.Width is < 1 or > 16384 || requirement.Height is < 1 or > 16384 || (long)requirement.Width * requirement.Height > 40_000_000 || !Enum.IsDefined(requirement.PixelFormat))
                {
                    throw new ArgumentException("取像尺寸或像素格式無效（最多 40MP）。");
                }

                if(recipe.Calibration is { } intrinsics && (intrinsics.Model.Width != requirement.Width || intrinsics.Model.Height != requirement.Height || requirement.PixelFormat is not (FramePixelFormat.Mono8 or FramePixelFormat.Bgr24)))
                {
                    throw new ArgumentException("取像規格必須符合內參校正的尺寸及 8-bit 格式。");
                }

                if(recipe.PlanarCalibration is { } planar && (planar.Model.Width != requirement.Width || planar.Model.Height != requirement.Height))
                {
                    throw new ArgumentException("取像規格必須符合平面校正的影像尺寸。");
                }
            }

            if(recipe.Lighting is { } light)
            {
                if(string.IsNullOrWhiteSpace(light.Name) || light.Name.Length > 100 || light.Name.Any(char.IsControl) || light.SetupNotes is null || light.SetupNotes.Length > 1000)
                {
                    throw new ArgumentException("手動光源名稱與設定說明無效（100／1000 字元）。");
                }

                try
                {
                    XmlConvert.VerifyXmlChars(light.Name);
                    XmlConvert.VerifyXmlChars(light.SetupNotes);
                }
                catch(XmlException error)
                {
                    throw new ArgumentException("光源說明包含不支援的 XML 字元。", error);
                }
            }
        }

        internal static void CheckCamera(AcquisitionRequirement? requirement, string cameraId)
        {
            if(requirement?.CameraId is { } expected && !string.Equals(expected, cameraId, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"取像相機識別不符：需要 {expected}，實際 {cameraId}。");
            }
        }

        internal static void CheckFrame(AcquisitionRequirement? requirement, FrameMetadata frame)
        {
            if(requirement is null)
            {
                return;
            }

            if(frame.Width != requirement.Width || frame.Height != requirement.Height || frame.PixelFormat != requirement.PixelFormat)
            {
                throw new InvalidDataException($"取像規格不符：需要 {requirement.Width}×{requirement.Height} {requirement.PixelFormat}，實際 {frame.Width}×{frame.Height} {frame.PixelFormat}。");
            }
        }

        internal static string? HistoryBlockReason(AcquisitionRequirement? requirement, string? originalCameraId, FrameMetadata? frame)
        {
            if(requirement is null)
            {
                return null;
            }

            if(frame is null || string.IsNullOrWhiteSpace(originalCameraId) || frame.CameraId != originalCameraId)
            {
                return "原始取像識別或影格資訊不足，不能驗證配方取像規格。";
            }

            try
            {
                CheckCamera(requirement, originalCameraId);
                CheckFrame(requirement, frame);
                return null;
            }
            catch(InvalidDataException error)
            {
                return error.Message;
            }
        }
    }
}
