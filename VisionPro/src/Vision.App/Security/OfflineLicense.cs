using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro.Security
{
    internal enum LicenseEdition
    {
        Trial,
        Standard,
        Professional,
        Enterprise,
    }

    internal enum LicenseFeature
    {
        Inspect,
        EditRecipes,
        PublishRecipes,
        ExportResults,
        Communication,
        Camera,
        UserManagement,
    }

    internal enum LicenseStatus
    {
        Valid,
        Invalid,
        Expired,
        NotYetValid,
        MachineMismatch,
    }

    internal sealed record LicenseClaims(Guid LicenseId, LicenseEdition Edition, DateTimeOffset ValidFromUtc, DateTimeOffset ValidUntilUtc, IReadOnlyList<LicenseFeature> Features, string? MachineFingerprint = null);

    internal sealed class LicenseValidation
    {
        internal LicenseValidation(LicenseStatus status, LicenseClaims? claims = null) => (Status, Claims) = (status, claims);

        internal LicenseStatus  Status { get; }
        internal LicenseClaims? Claims { get; }

        internal bool Allows(LicenseFeature feature) => Status == LicenseStatus.Valid && Enum.IsDefined(feature) && Claims?.Features.Contains(feature) == true;
    }

    /// <summary>
    ///     Verifies a canonical version-1 license against a caller-pinned DER SubjectPublicKeyInfo.
    ///     The caller supplies the current UTC time and the optional local machine fingerprint.
    ///     No issuer key is read from the license or shipped by this class.
    /// </summary>
    internal static class OfflineLicense
    {
        internal const int    MaximumDocumentBytes = 16_384;
        internal const string Schema               = "visionpro.offline-license";
        internal const int    Version              = 1;
        internal const string UtcFormat            = "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'";
        private const  string P256Oid              = "1.2.840.10045.3.1.7";
        private const  int    SignatureSize        = 64;

        internal static LicenseValidation Verify(ReadOnlySpan<byte> document, ReadOnlySpan<byte> pinnedIssuerPublicKeySpki, DateTimeOffset nowUtc, string? machineFingerprint = null)
        {
            if(document.IsEmpty || document.Length > MaximumDocumentBytes || pinnedIssuerPublicKeySpki.IsEmpty || pinnedIssuerPublicKeySpki.Length > 1024)
            {
                return new LicenseValidation(LicenseStatus.Invalid);
            }

            try
            {
                using MemoryStream input  = new(document.ToArray(), writable: false);
                using XmlReader    reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaximumDocumentBytes });
                XElement           root   = XDocument.Load(reader, LoadOptions.PreserveWhitespace).Root ?? throw new FormatException("Missing XML root.");

                if(root.Name != "license")
                {
                    throw new FormatException("Invalid XML root.");
                }
                XElement[]    fields        = RequireFields(root, "payload", "signature");
                LicenseClaims claims        = ParsePayload(fields[0]);
                string        signatureText = RequiredString(fields[1]);
                byte[]        signature     = Convert.FromBase64String(signatureText);

                if(signature.Length != SignatureSize || !document.SequenceEqual(EncodeDocument(claims, signature)))
                {
                    return new LicenseValidation(LicenseStatus.Invalid);
                }
                using ECDsa issuer = ECDsa.Create();
                issuer.ImportSubjectPublicKeyInfo(pinnedIssuerPublicKeySpki, out int consumed);

                if(consumed != pinnedIssuerPublicKeySpki.Length || !IsP256(issuer) || !issuer.VerifyData(EncodePayload(claims), signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                {
                    return new LicenseValidation(LicenseStatus.Invalid);
                }

                if(nowUtc < claims.ValidFromUtc)
                {
                    return new LicenseValidation(LicenseStatus.NotYetValid, claims);
                }

                if(nowUtc >= claims.ValidUntilUtc)
                {
                    return new LicenseValidation(LicenseStatus.Expired, claims);
                }

                if(claims.MachineFingerprint is not null && (!ValidFingerprint(machineFingerprint) || !string.Equals(claims.MachineFingerprint, machineFingerprint, StringComparison.Ordinal)))
                {
                    return new LicenseValidation(LicenseStatus.MachineMismatch, claims);
                }
                return new LicenseValidation(LicenseStatus.Valid, claims);
            }
            catch(Exception ex) when(ex is XmlException or ArgumentException or FormatException or InvalidOperationException or CryptographicException or NotSupportedException)
            {
                return new LicenseValidation(LicenseStatus.Invalid);
            }
        }

        /// <summary>Hashes the exact caller-provided identity as strict UTF-8; no hardware is queried.</summary>
        internal static string ComputeMachineFingerprint(string explicitMachineIdentity)
        {
            if(string.IsNullOrWhiteSpace(explicitMachineIdentity))
            {
                throw new ArgumentException("Machine identity must be explicitly supplied.", nameof(explicitMachineIdentity));
            }
            return Convert.ToHexString(SHA256.HashData(new UTF8Encoding(false, true).GetBytes(explicitMachineIdentity)));
        }

        // The same canonical encoder is linked into the separately built issuer CLI.
        internal static byte[] EncodePayload(LicenseClaims claims)
        {
            LicenseFeature[] features = ValidateClaims(claims);
            return Encode(writer => WritePayload(writer, claims, features));
        }

        internal static byte[] EncodeDocument(LicenseClaims claims, ReadOnlySpan<byte> signature)
        {
            if(signature.Length != SignatureSize)
            {
                throw new ArgumentException("Expected a 64-byte P-256 signature.");
            }
            LicenseFeature[] features      = ValidateClaims(claims);
            string           signatureText = Convert.ToBase64String(signature);

            return Encode(writer =>
            {
                writer.WriteStartElement("license");
                WritePayload(writer, claims, features);
                WriteField(writer, "signature", signatureText);
                writer.WriteFullEndElement();
            });
        }

        // Protocol canonical XML: UTF-8, no BOM/declaration, fixed element order,
        // no formatting whitespace, and explicit closing tags even for empty fields.
        private static byte[] Encode(Action<XmlWriter> write)
        {
            using MemoryStream output = new();

            using(XmlWriter writer = XmlWriter.Create(output, new XmlWriterSettings { Encoding = new UTF8Encoding(false, true), OmitXmlDeclaration = true, Indent = false, NewLineHandling = NewLineHandling.None }))
            {
                write(writer);
            }
            return output.ToArray();
        }

        internal static bool IsP256(ECDsa key) => key.KeySize == 256 && string.Equals(key.ExportParameters(false).Curve.Oid.Value, P256Oid, StringComparison.Ordinal);

        internal static DateTimeOffset ParseUtc(string value)
        {
            if(!DateTimeOffset.TryParseExact(value, UtcFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset utc))
            {
                throw new FormatException("Expected UTC timestamp yyyy-MM-ddTHH:mm:ss.fffffffZ.");
            }
            return utc;
        }

        internal static T ParseName<T>(string value) where T : struct, Enum
        {
            foreach(T item in Enum.GetValues<T>())
            {
                if(string.Equals(item.ToString(), value, StringComparison.Ordinal))
                {
                    return item;
                }
            }
            throw new FormatException("Unsupported enum name.");
        }

        private static LicenseClaims ParsePayload(XElement payload)
        {
            XElement[] fields = RequireFields(payload, "schema", "version", "licenseId", "edition", "validFromUtc", "validUntilUtc", "features", "machineFingerprint");

            if(RequiredString(fields[0]) != Schema || RequiredString(fields[1]) != Version.ToString(CultureInfo.InvariantCulture))
            {
                throw new FormatException("Unsupported license schema or version.");
            }

            if(!Guid.TryParseExact(RequiredString(fields[2]), "D", out Guid id))
            {
                throw new FormatException("Invalid license ID.");
            }
            LicenseEdition edition      = ParseName<LicenseEdition>(RequiredString(fields[3]));
            DateTimeOffset from         = ParseUtc(RequiredString(fields[4]));
            DateTimeOffset until        = ParseUtc(RequiredString(fields[5]));
            XElement[]     featureNodes = ChildElements(fields[6]);

            if(featureNodes.Length > Enum.GetValues<LicenseFeature>().Length || featureNodes.Any(x => x.Name != "feature"))
            {
                throw new FormatException("Invalid feature list.");
            }
            LicenseFeature[] features = featureNodes.Select(x => ParseName<LicenseFeature>(RequiredString(x))).ToArray();
            string           binding  = RequiredString(fields[7]);
            LicenseClaims    claims   = new(id, edition, from, until, Array.AsReadOnly(features), binding.Length == 0 ? null : binding);
            ValidateClaims(claims);
            return claims;
        }

        private static XElement[] ChildElements(XElement element)
        {
            if(element.HasAttributes || element.Nodes().Any(node => node is not XElement))
            {
                throw new FormatException("Expected XML elements without attributes or other content.");
            }
            return element.Elements().ToArray();
        }

        private static XElement[] RequireFields(XElement element, params string[] names)
        {
            XElement[] fields = ChildElements(element);

            if(fields.Length != names.Length || fields.Where((field, index) => field.Name != names[index]).Any())
            {
                throw new FormatException("Missing, unknown, duplicate or out-of-order XML field.");
            }
            return fields;
        }

        private static string RequiredString(XElement element)
        {
            if(element.HasAttributes || element.Nodes().Any(node => node.GetType() != typeof(XText)))
            {
                throw new FormatException("Expected XML text without attributes or other content.");
            }
            return element.Value;
        }

        private static LicenseFeature[] ValidateClaims(LicenseClaims claims)
        {
            ArgumentNullException.ThrowIfNull(claims);

            if(claims.LicenseId == Guid.Empty || !Enum.IsDefined(claims.Edition) || claims.ValidFromUtc.Offset != TimeSpan.Zero || claims.ValidUntilUtc.Offset != TimeSpan.Zero || claims.ValidFromUtc >= claims.ValidUntilUtc || (claims.MachineFingerprint is not null && !ValidFingerprint(claims.MachineFingerprint)))
            {
                throw new ArgumentException("Invalid license claims.");
            }

            if(claims.Features is null || claims.Features.Count > Enum.GetValues<LicenseFeature>().Length)
            {
                throw new ArgumentException("Invalid feature list.");
            }
            LicenseFeature[] features = claims.Features.ToArray();

            if(features.Any(x => !Enum.IsDefined(x)) || features.Distinct().Count() != features.Length)
            {
                throw new ArgumentException("Unknown or duplicate license feature.");
            }
            Array.Sort(features);
            return features;
        }

        private static bool ValidFingerprint(string? fingerprint) => fingerprint is { Length: 64 } && fingerprint.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');

        private static void WritePayload(XmlWriter writer, LicenseClaims claims, LicenseFeature[] features)
        {
            writer.WriteStartElement("payload");
            WriteField(writer, "schema",        Schema);
            WriteField(writer, "version",       Version.ToString(CultureInfo.InvariantCulture));
            WriteField(writer, "licenseId",     claims.LicenseId.ToString("D"));
            WriteField(writer, "edition",       claims.Edition.ToString());
            WriteField(writer, "validFromUtc",  claims.ValidFromUtc.ToString(UtcFormat, CultureInfo.InvariantCulture));
            WriteField(writer, "validUntilUtc", claims.ValidUntilUtc.ToString(UtcFormat, CultureInfo.InvariantCulture));
            writer.WriteStartElement("features");

            foreach(LicenseFeature feature in features)
            {
                WriteField(writer, "feature", feature.ToString());
            }
            writer.WriteFullEndElement();
            WriteField(writer, "machineFingerprint", claims.MachineFingerprint ?? "");
            writer.WriteFullEndElement();
        }

        private static void WriteField(XmlWriter writer, string name, string value)
        {
            writer.WriteStartElement(name);
            writer.WriteString(value);
            writer.WriteFullEndElement();
        }
    }
}
