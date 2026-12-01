using System.Security.Cryptography;
using System.Text;

namespace VisionPro.Security
{
    /// <summary>Offline verification using in-memory ephemeral keys only.</summary>
    internal static class LicenseVerification
    {
        internal static int Run()
        {
            using var      issuer           = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var      wrongIssuer      = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var      otherCurve       = ECDsa.Create(ECCurve.NamedCurves.nistP384);
            byte[]         pinned           = issuer.ExportSubjectPublicKeyInfo();
            DateTimeOffset start            = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            DateTimeOffset end              = start.AddDays(30);
            var            claims           = new LicenseClaims(Guid.ParseExact("bfe4a73e-fd23-4d59-a842-64010df5d335", "D"), LicenseEdition.Professional, start, end, [LicenseFeature.ExportResults, LicenseFeature.Inspect]);
            const string   canonicalPayload = "<payload><schema>visionpro.offline-license</schema><version>1</version>" + "<licenseId>bfe4a73e-fd23-4d59-a842-64010df5d335</licenseId><edition>Professional</edition>" + "<validFromUtc>2026-01-01T00:00:00.0000000Z</validFromUtc>" + "<validUntilUtc>2026-01-31T00:00:00.0000000Z</validUntilUtc>" + "<features><feature>Inspect</feature><feature>ExportResults</feature></features>" + "<machineFingerprint></machineFingerprint></payload>";
            Check(OfflineLicense.EncodePayload(claims).SequenceEqual(Encoding.UTF8.GetBytes(canonicalPayload)), "fixed signed bytes");
            byte[] document = Sign(claims, issuer);
            string text     = Encoding.UTF8.GetString(document);
            LicenseValidation Verify(byte[]  bytes, DateTimeOffset? now = null, string? fingerprint = null) => OfflineLicense.Verify(bytes, pinned, now ?? start, fingerprint);
            void              Invalid(string value, string          name) => Check(Verify(Encoding.UTF8.GetBytes(value)).Status == LicenseStatus.Invalid, name);
            var valid = Verify(document);
            Check(valid.Status == LicenseStatus.Valid  && valid.Claims?.LicenseId == claims.LicenseId && valid.Claims.Edition == LicenseEdition.Professional,                        "valid signed claims");
            Check(valid.Allows(LicenseFeature.Inspect) && valid.Allows(LicenseFeature.ExportResults)  && !valid.Allows(LicenseFeature.Camera) && !valid.Allows((LicenseFeature)999), "explicit features");
            Check(valid.Claims!.Features.SequenceEqual(new[] { LicenseFeature.Inspect, LicenseFeature.ExportResults }),                                                              "canonical feature ordering");
            Check(Verify(document, start.AddTicks(-1)).Status == LicenseStatus.NotYetValid,                                                                                          "before start");
            Check(Verify(document, start).Status              == LicenseStatus.Valid,                                                                                                "inclusive start");
            Check(Verify(document, end.AddTicks(-1)).Status   == LicenseStatus.Valid,                                                                                                "before end");
            var expired = Verify(document, end);
            Check(expired.Status == LicenseStatus.Expired && !expired.Allows(LicenseFeature.Inspect),                               "exclusive end");
            Check(OfflineLicense.Verify(document, wrongIssuer.ExportSubjectPublicKeyInfo(), start).Status == LicenseStatus.Invalid, "wrong issuer");
            Check(OfflineLicense.Verify(document, otherCurve.ExportSubjectPublicKeyInfo(),  start).Status == LicenseStatus.Invalid, "wrong curve");
            Check(OfflineLicense.Verify(document, [.. pinned, 0],                           start).Status == LicenseStatus.Invalid, "trailing SPKI data");
            Check(OfflineLicense.Verify(document, [],                                       start).Status == LicenseStatus.Invalid, "missing pin");
            Check(OfflineLicense.Verify(document, [1, 2, 3],                                start).Status == LicenseStatus.Invalid, "malformed pin");
            Invalid(text.Replace("Professional",                 "Enterprise",                               StringComparison.Ordinal), "tampered edition");
            Invalid(text.Replace("ExportResults",                "Camera",                                   StringComparison.Ordinal), "tampered features");
            Invalid(text.Replace(claims.LicenseId.ToString("D"), Guid.NewGuid().ToString("D"),               StringComparison.Ordinal), "tampered ID");
            Invalid(text.Replace("<version>1</version>",         "<version>2</version>",                     StringComparison.Ordinal), "unsupported version");
            Invalid(text.Replace("<version>1</version>",         "<version>1</version><version>1</version>", StringComparison.Ordinal), "duplicate payload field");
            int sigStart = text.IndexOf("<signature>", StringComparison.Ordinal);
            Invalid(text[..^"</license>".Length] + text[sigStart..^"</license>".Length] + "</license>",                                                                                 "duplicate envelope field");
            Invalid(text.Replace("<version>1</version>",                                       "<version>1</version><extra>true</extra>",                    StringComparison.Ordinal), "unknown field");
            Invalid(text.Replace("<feature>ExportResults</feature>",                           "<feature>Inspect</feature>",                                 StringComparison.Ordinal), "duplicate feature");
            Invalid(text.Replace("<feature>Inspect</feature><feature>ExportResults</feature>", "<feature>ExportResults</feature><feature>Inspect</feature>", StringComparison.Ordinal), "noncanonical feature ordering");
            Invalid(text.Replace("<feature>Inspect</feature>",                                 "<feature>1</feature>",                                       StringComparison.Ordinal), "numeric enum string");
            Invalid(text.Replace("<feature>Inspect</feature>",                                 "<feature>UnknownFeature</feature>",                          StringComparison.Ordinal), "unknown feature");
            Invalid(text.Replace("<version>1</version>",                                       "<version>1.0</version>",                                     StringComparison.Ordinal), "noncanonical version");
            Invalid(text.Replace("<version>1</version>",                                       "",                                                           StringComparison.Ordinal), "missing required field");
            Invalid(text.Replace("<license>",                                                  "<license extra=\"true\">",                                   StringComparison.Ordinal), "unknown attribute");
            Invalid(text.Replace("<license>",                                                  "<license xmlns=\"urn:unexpected\">",                         StringComparison.Ordinal), "unexpected namespace");
            Invalid(text.Replace("<version>1</version>",                                       "<version><![CDATA[1]]></version>",                           StringComparison.Ordinal), "CDATA rejected");
            Invalid(text.Replace("<version>1</version>",                                       "<version>&#49;</version>",                                   StringComparison.Ordinal), "entity encoding rejected");
            Invalid(text.Replace("<version>1</version>",                                       "<!--comment--><version>1</version>",                         StringComparison.Ordinal), "comment rejected");
            Invalid(text.Replace("<version>1</version>",                                       "<?extra data?><version>1</version>",                         StringComparison.Ordinal), "processing instruction rejected");
            Invalid(text.Replace("<machineFingerprint></machineFingerprint>",                  "<machineFingerprint/>",                                      StringComparison.Ordinal), "noncanonical empty element");
            Invalid("<?xml version=\"1.0\" encoding=\"utf-8\"?>"                    + text,                                                                                             "XML declaration rejected");
            Invalid("<!DOCTYPE license>"                                            + text,                                                                                             "DTD rejected");
            Invalid("<!DOCTYPE license [<!ENTITY probe '1'>]>"                      + text.Replace("<version>1</version>", "<version>&probe;</version>", StringComparison.Ordinal),     "internal entity rejected");
            Invalid("<!DOCTYPE license SYSTEM \"file:///nonexistent-license-dtd\">" + text,                                                                                             "external DTD rejected");
            Invalid("{\"payload\":{},\"signature\":\"\"}",                                                                                                                              "legacy JSON rejected");
            Invalid(text.Replace("<payload>",          "<payload>\n",             StringComparison.Ordinal),                                                                            "formatting whitespace rejected");
            Invalid(text.Replace("T00:00:00.0000000Z", "T00:00:00.0000000+00:00", StringComparison.Ordinal),                                                                            "noncanonical UTC");
            Invalid(text + "\n",                                                                                                                                                        "trailing whitespace");
            Invalid(" "  + text,                                                                                                                                                        "leading whitespace");
            Check(Verify([0xEF, 0xBB, 0xBF, .. document]).Status                   == LicenseStatus.Invalid, "BOM rejected");
            Check(Verify(new byte[OfflineLicense.MaximumDocumentBytes + 1]).Status == LicenseStatus.Invalid, "size limit");
            Check(Verify([]).Status                                                == LicenseStatus.Invalid, "missing license");
            Check(Verify(Encoding.Unicode.GetBytes(text)).Status                   == LicenseStatus.Invalid, "UTF-16 rejected");
            Check(Verify([0xFF, 0xFE]).Status                                      == LicenseStatus.Invalid, "invalid UTF-8");
            byte[] tamperedSignature = new byte[64];
            Check(Verify(OfflineLicense.EncodeDocument(claims, tamperedSignature)).Status == LicenseStatus.Invalid, "invalid signature");
            string machine       = OfflineLicense.ComputeMachineFingerprint("explicit-test-machine-A");
            string different     = OfflineLicense.ComputeMachineFingerprint("explicit-test-machine-B");
            var    bound         = claims with { MachineFingerprint = machine };
            byte[] boundDocument = Sign(bound, issuer);
            Check(Verify(boundDocument, fingerprint: machine).Status == LicenseStatus.Valid, "bound machine");
            var mismatch = Verify(boundDocument, fingerprint: different);
            Check(mismatch.Status == LicenseStatus.MachineMismatch && !mismatch.Allows(LicenseFeature.Inspect),                                                                     "machine mismatch");
            Check(Verify(boundDocument).Status                                          == LicenseStatus.MachineMismatch,                                                           "missing machine");
            Check(Verify(boundDocument, fingerprint: machine.ToLowerInvariant()).Status == LicenseStatus.MachineMismatch,                                                           "noncanonical fingerprint");
            Check(Verify(document,      fingerprint: different).Status                  == LicenseStatus.Valid,                                                                     "unbound license");
            Check(machine                                                               == Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("explicit-test-machine-A"))), "exact SHA256 fingerprint");

            foreach(var edition in Enum.GetValues<LicenseEdition>())
            {
                var noFeatures = Verify(Sign(claims with { Edition = edition, Features = [] }, issuer));
                Check(noFeatures.Status == LicenseStatus.Valid && !noFeatures.Allows(LicenseFeature.Inspect), "edition grants no implicit features");
            }
            Throws<ArgumentException>(() => OfflineLicense.EncodePayload(claims with { LicenseId = Guid.Empty }));
            Throws<ArgumentException>(() => OfflineLicense.EncodePayload(claims with { ValidUntilUtc = start }));
            Throws<ArgumentException>(() => OfflineLicense.EncodePayload(claims with { ValidFromUtc = start.ToOffset(TimeSpan.FromHours(8)) }));
            Throws<ArgumentException>(() => OfflineLicense.EncodePayload(claims with { MachineFingerprint = "invalid" }));
            Throws<ArgumentException>(() => OfflineLicense.EncodePayload(claims with { Features = [LicenseFeature.Inspect, LicenseFeature.Inspect] }));
            Console.WriteLine("PASS LicenseVerification: ECDSA P-256, canonical XML, tampering, issuer pin, UTC validity, features and machine binding");
            return 0;
        }

        private static byte[] Sign(LicenseClaims claims, ECDsa issuer) => OfflineLicense.EncodeDocument(claims, issuer.SignData(OfflineLicense.EncodePayload(claims), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

        private static void Check(bool value, string name)
        {
            if(!value)
            {
                throw new InvalidOperationException("License verification failed: " + name);
            }
        }

        private static void Throws<T>(Action action) where T : Exception
        {
            try
            {
                action();
            }
            catch(T)
            {
                return;
            }
            throw new InvalidOperationException("Expected exception: " + typeof(T).Name);
        }
    }
}
