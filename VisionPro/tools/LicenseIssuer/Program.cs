using System.Security.Cryptography;
using VisionPro.Security;
if(args.Length is not (7 or 8))
{
    Console.Error.WriteLine("Usage: LicenseIssuer <private-key-pem-path> <new-output-xml-file> <license-id-guid> <edition> <start-utc> <end-utc> <comma-separated-features-or-dash> [machine-sha256]");
    Console.Error.WriteLine("UTC format: yyyy-MM-ddTHH:mm:ss.fffffffZ; edition: " + string.Join(", ", Enum.GetNames<LicenseEdition>()));
    Console.Error.WriteLine("Features: "                                          + string.Join(", ", Enum.GetNames<LicenseFeature>()) + "; use '-' for no features.");
    return 2;
}

try
{
    if(!string.Equals(Path.GetExtension(args[1]), ".xml", StringComparison.OrdinalIgnoreCase))
    {
        throw new ArgumentException("The output file must have an .xml extension.");
    }
    var    claims  = new LicenseClaims(Guid.ParseExact(args[2], "D"), OfflineLicense.ParseName<LicenseEdition>(args[3]), OfflineLicense.ParseUtc(args[4]), OfflineLicense.ParseUtc(args[5]), args[6] == "-" ? [] : args[6].Split(',').Select(OfflineLicense.ParseName<LicenseFeature>).ToArray(), args.Length == 8 ? args[7] : null);
    byte[] payload = OfflineLicense.EncodePayload(claims);

    // Read only the explicitly selected private key file. No key generation or built-in key.
    using var key = ECDsa.Create();
    key.ImportFromPem(File.ReadAllText(args[0]));

    if(!OfflineLicense.IsP256(key))
    {
        throw new CryptographicException("Issuer must use a named NIST P-256 key.");
    }
    byte[] signature = key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    byte[] document  = OfflineLicense.EncodeDocument(claims, signature);
    var    verified  = OfflineLicense.Verify(document, key.ExportSubjectPublicKeyInfo(), claims.ValidFromUtc, claims.MachineFingerprint);

    if(verified.Status != LicenseStatus.Valid)
    {
        throw new CryptographicException("Generated license did not verify.");
    }

    using(var output = new FileStream(args[1], FileMode.CreateNew, FileAccess.Write, FileShare.None))
    {
        output.Write(document);
        output.Flush(flushToDisk: true);
    }
    Console.WriteLine("Issued XML license " + claims.LicenseId.ToString("D"));
    return 0;
}
catch(Exception ex) when(ex is ArgumentException or FormatException or InvalidOperationException or IOException or UnauthorizedAccessException or CryptographicException or NotSupportedException)
{
    // Do not print key material, command line, or private key paths.
    Console.Error.WriteLine("License issuance failed (" + ex.GetType().Name + "). Check the arguments, P-256 private key file, and new output path.");
    return 1;
}
