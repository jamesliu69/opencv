# 第三方授權與散布清單

本清單用於審查，不是法律授權核准或完整 SBOM。以當前 build-lock.json、src/Vision.App/packages.lock.json、build-windows.ps1 及外層 OpenCV vendored license 原文為準。商業發行前必須審查實際產物、第三方傳遞相依及 Windows runtime 散布條件。

| 元件 | 版本或來源 | 原文/審查方式 |
|---|---|---|
| OpenCV | 5.2.0 / b38a5ae71e482a33c288d66edd2a41945cb4ece4 | 外層 LICENSE；Apache-2.0 及實際組態所需第三方條款 |
| libjpeg-turbo | pinned OpenCV vendored source | 3rdparty/libjpeg-turbo/LICENSE.md（多項授權） |
| libpng | pinned vendored source | 3rdparty/libpng/LICENSE |
| zlib | pinned vendored source | 3rdparty/zlib/README |
| Serilog | 4.4.0 | NuGet nuspec / license；以實際 restore 套件原文確認 |
| Serilog.Sinks.File | 7.0.0 | 同上 |
| Serilog.Sinks.Async | 2.1.0 | 同上 |
| Microsoft.ML.OnnxRuntime | 1.23.2 | NuGet 內附 LICENSE；CPU 推論及實際 native DLL 傳遞相依需審查 |
| ZXing.Net | 0.16.9 | NuGet Apache-2.0 license expression |
| Tesseract | 5.2.0 | NuGet Apache-2.0；OCR native binaries 與 traineddata 逐項核對授權 |
| System.IO.Ports | 10.0.0 | NuGet MIT license expression |
| OPCFoundation.NetStandard.Opc.Ua.Server / Client | 2.0.2 | NuGet 內附 LICENSE.txt；核對實際 server/client 與傳遞套件條款，不視為 OPC UA 商業合規認證 |
| Microsoft.Extensions.Hosting | 10.0.13 | 依 packages.lock.json 及實際 NuGet metadata 核對授權、傳遞套件 |
| .NET Windows Desktop Runtime | 10.0.15（自含式） | .NET 發行物授權/ThirdPartyNotices，需依實際 bundle 核對 |
| Inno Setup | 6.7.1（2026-11-29 證據）；本機現為 7.1.0（2026-12-02 證據） | 編譯器輸出 Non-commercial use only；商業使用授權 BLOCKED；產品 installer 編譯 PASS（I、I1，未簽章） |
| MSVC 靜態 CRT | toolset 14.52.37025 | Microsoft Visual Studio/VC runtime 散布條件與實際鏈結產物 |

目前不使用 OpenCvSharp、Emgu CV、SQLite、ORM 或 DB runtime。OpenCV build list：core,imgproc,imgcodecs,objdetect,calib,video；禁用部分選配 codec/backend，仍需以實際 link map、DLL 與 SBOM 驗證。不可只因禁用設定就宣稱沒有第三方散布義務。

build-windows.ps1 會複製 OpenCV/libjpeg-turbo/libpng/zlib 原文及找到的 NuGet notices，從 lock 產生 CycloneDX bom.json，產生 recursive build-manifest.json SHA-256 清單、DEVELOPMENT ZIP 與 ZIP SHA-256，並將高危/重大 NuGet audit 警告視為建置錯誤。完整最新產物與 notices 審查 PENDING；乾淨 Windows NOT_RUN。installer.ps1 驗證發行報告、pin、ZIP/逐檔 SHA-256、x64 self-contained，再產 unsigned DEVELOPMENT installer；正式產品 compile/安裝未執行。正式發行須核對所有元件、版本、授權文本、來源、必要 attribution/修改聲明、漏洞、簽章及商標。不得散布 LicenseIssuer、私鑰或客戶樣本；公開上游唯讀。VisionPro 暫定代號須確認商標及命名，不冒充其他產品。
