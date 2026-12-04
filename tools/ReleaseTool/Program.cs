// Release helper for Amethyst Toolkit. Commands:
//   keygen <private-key-out.pem>         Create an ECDSA P-256 signing key. Prints the public key for AppInfo.ReleaseSigningPublicKey.
//   checksums <out-file> <file>...       Write sha256sum-style lines ("<hash>  <name>") for the given files.
//   sign <file> <private-key.pem> <out>  Sign a file (base64 IEEE P1363 ECDSA-SHA256), e.g. SHA256SUMS.txt -> SHA256SUMS.txt.sig.
//                                        The key can also come from the AMETHYST_SIGNING_KEY environment variable (pass "-" as the path).
//   verify <file> <sig> <public-key-b64> Check a signature the same way the app does.
using System.Security.Cryptography;
using System.Text;

return args.FirstOrDefault() switch
{
    "keygen" when args.Length == 2 => KeyGen(args[1]),
    "checksums" when args.Length >= 3 => Checksums(args[1], args[2..]),
    "sign" when args.Length == 4 => Sign(args[1], args[2], args[3]),
    "verify" when args.Length == 4 => Verify(args[1], args[2], args[3]),
    _ => Usage(),
};

static int Usage()
{
    Console.Error.WriteLine("usage: ReleaseTool keygen <key.pem> | checksums <out> <files...> | sign <file> <key.pem|-> <out.sig> | verify <file> <sig> <pubkey-b64>");
    return 2;
}

static int KeyGen(string keyPath)
{
    if (File.Exists(keyPath)) { Console.Error.WriteLine($"{keyPath} already exists; refusing to overwrite a signing key."); return 1; }
    using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    File.WriteAllText(keyPath, ecdsa.ExportPkcs8PrivateKeyPem());
    Console.WriteLine($"Private key written to {keyPath}. Keep it secret: add its contents as the AMETHYST_SIGNING_KEY repository secret, then delete or store it offline.");
    Console.WriteLine();
    Console.WriteLine("Public key (paste into AppInfo.ReleaseSigningPublicKey):");
    Console.WriteLine(Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo()));
    return 0;
}

static int Checksums(string outPath, string[] files)
{
    var sb = new StringBuilder();
    foreach (var f in files)
    {
        using var s = File.OpenRead(f);
        var hash = Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
        sb.Append(hash).Append("  ").Append(Path.GetFileName(f)).Append('\n');
        Console.WriteLine($"{hash}  {Path.GetFileName(f)}");
    }
    File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(false));
    return 0;
}

static int Sign(string file, string keyPath, string outPath)
{
    var pem = keyPath == "-" ? Environment.GetEnvironmentVariable("AMETHYST_SIGNING_KEY") : File.ReadAllText(keyPath);
    if (string.IsNullOrWhiteSpace(pem)) { Console.Error.WriteLine("No signing key provided."); return 1; }
    using var ecdsa = ECDsa.Create();
    ecdsa.ImportFromPem(pem);
    var sig = Convert.ToBase64String(ecdsa.SignData(File.ReadAllBytes(file), HashAlgorithmName.SHA256));
    File.WriteAllText(outPath, sig + "\n", new UTF8Encoding(false));
    Console.WriteLine($"Signed {Path.GetFileName(file)} -> {Path.GetFileName(outPath)}");
    return 0;
}

static int Verify(string file, string sigPath, string publicKey)
{
    using var ecdsa = ECDsa.Create();
    ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
    var ok = ecdsa.VerifyData(File.ReadAllBytes(file), Convert.FromBase64String(File.ReadAllText(sigPath).Trim()), HashAlgorithmName.SHA256);
    Console.WriteLine(ok ? "Signature OK" : "Signature INVALID");
    return ok ? 0 : 1;
}
