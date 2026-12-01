using Microsoft.Win32;

namespace VisionPro.Security
{
    /// <summary>Production trust is compiled into the binary; a license cannot supply its own trust key.</summary>
    internal sealed class LicensePolicy
    {
        private const    string       ResourceName = "VisionPro.IssuerPublicKey.der";
        private readonly TimeProvider _clock;
        private readonly byte[]?      _document;
        private readonly string?      _fingerprint;
        private readonly byte[]?      _publicKey;

        private LicensePolicy(byte[]? key, byte[]? document, string? fingerprint, TimeProvider clock) => (_publicKey, _document, _fingerprint, _clock) = (key, document, fingerprint, clock);

        internal bool IsValid { get => Validate() is not { Status: not LicenseStatus.Valid }; }

        internal string Display { get => Validate() is { } result ? $"授權版 · {result.Claims?.Edition.ToString() ?? "無效"} · {result.Status}" : "Alpha 開發驗證版（非商用授權）"; }

        internal static LicensePolicy Open(string dataRoot)
        {
            #if VISIONPRO_LICENSED
        using var resource = typeof(LicensePolicy).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidDataException("正式授權版缺少編譯內建公鑰。");
        using var buffer = new MemoryStream();
        resource.CopyTo(buffer);
        string path = Path.Combine(dataRoot, "Licenses", "License.xml");
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length is <= 0 or > OfflineLicense.MaximumDocumentBytes)
            throw new InvalidDataException("授權檔大小無效。");
        var document = new byte[(int)input.Length];
        input.ReadExactly(document);
        var policy = new LicensePolicy(buffer.ToArray(), document, MachineFingerprint(), TimeProvider.System);
        policy.RequireValid();
        return policy;
            #else
            return new LicensePolicy(null, null, null, TimeProvider.System);
            #endif
        }

        // Only used by isolated verification with ephemeral keys, not by the product entry point.
        internal static LicensePolicy VerifyForTest(byte[] key, byte[] document, string? fingerprint, TimeProvider clock) => new((byte[])key.Clone(), (byte[])document.Clone(), fingerprint, clock);

        internal static string MachineFingerprint()
        {
            using var key       = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography", false);
            string    machineId = key?.GetValue("MachineGuid") as string ?? throw new InvalidOperationException("無法取得 Windows 裝置識別。");
            return OfflineLicense.ComputeMachineFingerprint(machineId);
        }

        private LicenseValidation? Validate() => _publicKey is null ? null : OfflineLicense.Verify(_document!, _publicKey, _clock.GetUtcNow(), _fingerprint);

        internal bool Allows(LicenseFeature feature) => Validate()?.Allows(feature) ?? _publicKey is null;

        internal void RequireValid()
        {
            if(Validate() is { Status: not LicenseStatus.Valid } result)
            {
                throw new UnauthorizedAccessException($"離線授權無效：{result.Status}。請更新 Licenses/License.xml 後重新啟動。");
            }
        }

        internal void Require(LicenseFeature feature)
        {
            RequireValid();

            if(!Allows(feature))
            {
                throw new UnauthorizedAccessException($"授權未包含功能：{feature}。");
            }
        }
    }
}
