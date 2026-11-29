using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VisionPro.Security;

internal enum LicenseEdition { Trial, Standard, Professional, Enterprise }
internal enum LicenseFeature { Inspect, EditRecipes, PublishRecipes, ExportResults, Communication, Camera, UserManagement }
internal enum LicenseStatus { Valid, Invalid, Expired, NotYetValid, MachineMismatch }

internal sealed record LicenseClaims(Guid LicenseId, LicenseEdition Edition, DateTimeOffset ValidFromUtc,
    DateTimeOffset ValidUntilUtc, IReadOnlyList<LicenseFeature> Features, string? MachineFingerprint = null);

internal sealed class LicenseValidation
{
    internal LicenseValidation(LicenseStatus status, LicenseClaims? claims = null) =>
        (Status, Claims) = (status, claims);
    internal LicenseStatus Status { get; }
    internal LicenseClaims? Claims { get; }
    internal bool Allows(LicenseFeature feature) =>
        Status == LicenseStatus.Valid && Enum.IsDefined(feature) && Claims?.Features.Contains(feature) == true;
}

/// <summary>
/// Verifies a canonical version-1 license against a caller-pinned DER SubjectPublicKeyInfo.
/// The caller supplies the current UTC time and the optional local machine fingerprint.
/// No issuer key is read from the license or shipped by this class.
/// </summary>
internal static class OfflineLicense
{
    internal const int MaximumDocumentBytes = 16_384;
    internal const string Schema = "visionpro.offline-license";
    internal const int Version = 1;
    internal const string UtcFormat = "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'";
    private const string P256Oid = "1.2.840.10045.3.1.7";
    private const int SignatureSize = 64;

    internal static LicenseValidation Verify(ReadOnlySpan<byte> document, ReadOnlySpan<byte> pinnedIssuerPublicKeySpki,
        DateTimeOffset nowUtc, string? machineFingerprint = null)
    {
        if (document.IsEmpty || document.Length > MaximumDocumentBytes ||
            pinnedIssuerPublicKeySpki.IsEmpty || pinnedIssuerPublicKeySpki.Length > 1024)
            return new(LicenseStatus.Invalid);
        try
        {
            using var json = JsonDocument.Parse(document.ToArray(), new JsonDocumentOptions { MaxDepth = 8 });
            var root = json.RootElement;
            RequireFields(root, "payload", "signature");
            LicenseClaims claims = ParsePayload(root.GetProperty("payload"));
            string signatureText = RequiredString(root.GetProperty("signature"));
            byte[] signature = Convert.FromBase64String(signatureText);
            if (signature.Length != SignatureSize || !document.SequenceEqual(EncodeDocument(claims, signature)))
                return new(LicenseStatus.Invalid);

            using var issuer = ECDsa.Create();
            issuer.ImportSubjectPublicKeyInfo(pinnedIssuerPublicKeySpki, out int consumed);
            if (consumed != pinnedIssuerPublicKeySpki.Length || !IsP256(issuer) ||
                !issuer.VerifyData(EncodePayload(claims), signature, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                return new(LicenseStatus.Invalid);

            if (nowUtc < claims.ValidFromUtc) return new(LicenseStatus.NotYetValid, claims);
            if (nowUtc >= claims.ValidUntilUtc) return new(LicenseStatus.Expired, claims);
            if (claims.MachineFingerprint is not null &&
                (!ValidFingerprint(machineFingerprint) ||
                 !string.Equals(claims.MachineFingerprint, machineFingerprint, StringComparison.Ordinal)))
                return new(LicenseStatus.MachineMismatch, claims);
            return new(LicenseStatus.Valid, claims);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or FormatException or
            InvalidOperationException or CryptographicException or NotSupportedException)
        {
            return new(LicenseStatus.Invalid);
        }
    }

    /// <summary>Hashes the exact caller-provided identity as strict UTF-8; no hardware is queried.</summary>
    internal static string ComputeMachineFingerprint(string explicitMachineIdentity)
    {
        if (string.IsNullOrWhiteSpace(explicitMachineIdentity))
            throw new ArgumentException("Machine identity must be explicitly supplied.", nameof(explicitMachineIdentity));
        return Convert.ToHexString(SHA256.HashData(new UTF8Encoding(false, true).GetBytes(explicitMachineIdentity)));
    }

    // The same canonical encoder is linked into the separately built issuer CLI.
    internal static byte[] EncodePayload(LicenseClaims claims)
    {
        var features = ValidateClaims(claims);
        using var output = new MemoryStream();
        using (var writer = new Utf8JsonWriter(output))
            WritePayload(writer, claims, features);
        return output.ToArray();
    }

    internal static byte[] EncodeDocument(LicenseClaims claims, ReadOnlySpan<byte> signature)
    {
        if (signature.Length != SignatureSize) throw new ArgumentException("Expected a 64-byte P-256 signature.");
        var features = ValidateClaims(claims);
        using var output = new MemoryStream();
        using (var writer = new Utf8JsonWriter(output))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("payload");
            WritePayload(writer, claims, features);
            writer.WriteBase64String("signature", signature);
            writer.WriteEndObject();
        }
        return output.ToArray();
    }

    internal static bool IsP256(ECDsa key) => key.KeySize == 256 &&
        string.Equals(key.ExportParameters(false).Curve.Oid.Value, P256Oid, StringComparison.Ordinal);

    internal static DateTimeOffset ParseUtc(string value)
    {
        if (!DateTimeOffset.TryParseExact(value, UtcFormat, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc))
            throw new FormatException("Expected UTC timestamp yyyy-MM-ddTHH:mm:ss.fffffffZ.");
        return utc;
    }

    internal static T ParseName<T>(string value) where T : struct, Enum
    {
        foreach (var item in Enum.GetValues<T>())
            if (string.Equals(item.ToString(), value, StringComparison.Ordinal)) return item;
        throw new FormatException("Unsupported enum name.");
    }

    private static LicenseClaims ParsePayload(JsonElement payload)
    {
        RequireFields(payload, "schema", "version", "licenseId", "edition",
            "validFromUtc", "validUntilUtc", "features", "machineFingerprint");
        if (RequiredString(payload.GetProperty("schema")) != Schema ||
            payload.GetProperty("version").GetInt32() != Version)
            throw new FormatException("Unsupported license schema or version.");
        string idText = RequiredString(payload.GetProperty("licenseId"));
        if (!Guid.TryParseExact(idText, "D", out var id)) throw new FormatException("Invalid license ID.");
        var edition = ParseName<LicenseEdition>(RequiredString(payload.GetProperty("edition")));
        var from = ParseUtc(RequiredString(payload.GetProperty("validFromUtc")));
        var until = ParseUtc(RequiredString(payload.GetProperty("validUntilUtc")));
        var featureNode = payload.GetProperty("features");
        if (featureNode.ValueKind != JsonValueKind.Array ||
            featureNode.GetArrayLength() > Enum.GetValues<LicenseFeature>().Length)
            throw new FormatException("Invalid feature list.");
        var features = featureNode.EnumerateArray().Select(x => ParseName<LicenseFeature>(RequiredString(x))).ToArray();
        var binding = payload.GetProperty("machineFingerprint");
        string? fingerprint = binding.ValueKind == JsonValueKind.Null ? null : RequiredString(binding);
        var claims = new LicenseClaims(id, edition, from, until, Array.AsReadOnly(features), fingerprint);
        ValidateClaims(claims);
        return claims;
    }

    private static void RequireFields(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object) throw new FormatException("Expected JSON object.");
        var remaining = new HashSet<string>(names, StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
            if (!remaining.Remove(property.Name)) throw new FormatException("Unknown or duplicate JSON field.");
        if (remaining.Count != 0) throw new FormatException("Required JSON field missing.");
    }

    private static string RequiredString(JsonElement element) =>
        element.ValueKind == JsonValueKind.String && element.GetString() is { } value
            ? value : throw new FormatException("Expected JSON string.");

    private static LicenseFeature[] ValidateClaims(LicenseClaims claims)
    {
        ArgumentNullException.ThrowIfNull(claims);
        if (claims.LicenseId == Guid.Empty || !Enum.IsDefined(claims.Edition) ||
            claims.ValidFromUtc.Offset != TimeSpan.Zero || claims.ValidUntilUtc.Offset != TimeSpan.Zero ||
            claims.ValidFromUtc >= claims.ValidUntilUtc ||
            (claims.MachineFingerprint is not null && !ValidFingerprint(claims.MachineFingerprint)))
            throw new ArgumentException("Invalid license claims.");
        if (claims.Features is null || claims.Features.Count > Enum.GetValues<LicenseFeature>().Length)
            throw new ArgumentException("Invalid feature list.");
        var features = claims.Features.ToArray();
        if (features.Any(x => !Enum.IsDefined(x)) || features.Distinct().Count() != features.Length)
            throw new ArgumentException("Unknown or duplicate license feature.");
        Array.Sort(features);
        return features;
    }

    private static bool ValidFingerprint(string? fingerprint) => fingerprint is { Length: 64 } &&
        fingerprint.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');

    private static void WritePayload(Utf8JsonWriter writer, LicenseClaims claims, LicenseFeature[] features)
    {
        writer.WriteStartObject();
        writer.WriteString("schema", Schema);
        writer.WriteNumber("version", Version);
        writer.WriteString("licenseId", claims.LicenseId.ToString("D"));
        writer.WriteString("edition", claims.Edition.ToString());
        writer.WriteString("validFromUtc", claims.ValidFromUtc.ToString(UtcFormat, CultureInfo.InvariantCulture));
        writer.WriteString("validUntilUtc", claims.ValidUntilUtc.ToString(UtcFormat, CultureInfo.InvariantCulture));
        writer.WriteStartArray("features");
        foreach (var feature in features) writer.WriteStringValue(feature.ToString());
        writer.WriteEndArray();
        if (claims.MachineFingerprint is null) writer.WriteNull("machineFingerprint");
        else writer.WriteString("machineFingerprint", claims.MachineFingerprint);
        writer.WriteEndObject();
    }
}
