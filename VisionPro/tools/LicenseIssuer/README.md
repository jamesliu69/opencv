# VisionPro offline license issuer (internal use only)

Build this project independently of the product. Do not distribute the issuer or private keys with VisionPro. The key must be supplied by the authorized issuer as an unencrypted PEM EC private key or PKCS#8 private key, using named NIST P-256. Protect the file with operating-system access controls; do not put it in the repository. No production key is provided or generated.

```powershell
dotnet build VisionPro/tools/LicenseIssuer/LicenseIssuer.csproj -c Release
```

Run the built console application with these positional arguments:

1. Private-key PEM **file path**.
2. New output license file path (existing files are refused).
3. Unique nonempty GUID in D format.
4. Edition: Trial, Standard, Professional, Enterprise.
5. Validity start UTC, format `yyyy-MM-ddTHH:mm:ss.fffffffZ`.
6. Validity end UTC, same format, strictly after start.
7. Comma-separated feature names: Inspect, EditRecipes, PublishRecipes, ExportResults, Communication, Camera, UserManagement. Use `-` for no features.
8. Optional machine fingerprint: uppercase 64-character SHA-256 hex. Omit for unbound license.

The edition is descriptive; only explicitly signed features are enabled. A verifier must pin the issuer's DER SubjectPublicKeyInfo public key through a trusted distribution channel, obtain the UTC time and explicit local identity independently, and fail closed on missing or invalid licenses. The fingerprint is SHA-256 over the exact UTF-8 identity; it is not hardware attestation. The validity interval is inclusive at start and exclusive at end. Offline checks do not provide trusted time or revocation.

The version 1 UTF-8 JSON document has an ordered `payload` object and a Base64 `signature` field; no BOM, extra fields, whitespace or duplicate names are permitted. The signature is ECDSA P-256 with SHA-256 over the canonical UTF-8 payload bytes, in 64-byte IEEE P1363 format. The canonical payload order is schema, version, licenseId, edition, validFromUtc, validUntilUtc, features, machineFingerprint. Features are sorted by their declared enum order; an unbound license uses JSON null. The app and issuer share the canonical encoder to avoid divergence.
