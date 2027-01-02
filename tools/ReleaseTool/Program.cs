// Release helper for Amethyst Toolkit. Commands:
//   keygen <private-key-out.pem>         Create an ECDSA P-256 signing key. Prints the public key for AppInfo.ReleaseSigningPublicKey.
//   checksums <out-file> <file>...       Write sha256sum-style lines ("<hash>  <name>") for the given files.
//   sign <file> <private-key.pem> <out>  Sign a file (base64 IEEE P1363 ECDSA-SHA256), e.g. SHA256SUMS.txt -> SHA256SUMS.txt.sig.
//                                        The key can also come from the AMETHYST_SIGNING_KEY environment variable (pass "-" as the path).
//   verify <file> <sig> <public-key-b64> Check a signature the same way the app does.
//   check-playbook <apbx> <digest> <out>  Check a downloaded .apbx against GitHub's "sha256:..." digest, open it with
//                                        the app's own reader, require the official Amethyst playbook, then copy it to <out>.
//   check-profiles <file-or-folder>...    Check BIOS profiles the way the app does before it uses one.
//   pack-profiles <folder> <out.json>    Build the BIOS profile package from <folder>/package.json and <folder>/profiles/*.json. Sign it with "sign".
using System.Security.Cryptography;
using System.Text;

return args.FirstOrDefault() switch
{
    "keygen" when args.Length == 2 => KeyGen(args[1]),
    "checksums" when args.Length >= 3 => Checksums(args[1], args[2..]),
    "sign" when args.Length == 4 => Sign(args[1], args[2], args[3]),
    "verify" when args.Length == 4 => Verify(args[1], args[2], args[3]),
    "check-playbook" when args.Length == 4 => CheckPlaybook(args[1], args[2], args[3]),
    "check-profiles" when args.Length >= 2 => CheckProfiles(args[1..]),
    "pack-profiles" when args.Length == 3 => PackProfiles(args[1], args[2]),
    _ => Usage(),
};

static int Usage()
{
    Console.Error.WriteLine("usage: ReleaseTool keygen <key.pem> | checksums <out> <files...> | sign <file> <key.pem|-> <out.sig> | verify <file> <sig> <pubkey-b64> | check-playbook <apbx> <digest> <out> | check-profiles <file|folder>... | pack-profiles <folder> <out.json>");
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

static int CheckProfiles(string[] paths)
{
    var failed = 0;
    var ids = new Dictionary<string, string>();
    foreach (var f in paths.SelectMany(p => Directory.Exists(p) ? Directory.EnumerateFiles(p, "*.json", SearchOption.AllDirectories).Where(f => Path.GetFileName(f) is not ("package.json" or Amethyst.Core.Bios.BiosProfileStore.PackageName)).Order(StringComparer.Ordinal).AsEnumerable() : new[] { p }))
    {
        try
        {
            var p = Amethyst.Core.Bios.BiosProfiles.Parse(File.ReadAllBytes(f));
            if (!ids.TryAdd(p.Id, f)) throw new InvalidDataException($"The id {p.Id} is also used by {ids[p.Id]}.");
            Console.WriteLine($"OK      {f}: {p.Id} version {p.Version}, {p.Settings.Count} settings, {p.Verification}");
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            failed++;
            Console.Error.WriteLine($"FAILED  {f}\n        {ex.Message.Replace("\n", "\n        ")}");
        }
    }
    Console.WriteLine($"{ids.Count} valid, {failed} failed");
    return failed == 0 ? 0 : 1;
}

static int PackProfiles(string folder, string outPath)
{
    try
    {
        var json = Amethyst.Core.Infrastructure.Json.Options;
        var package = System.Text.Json.JsonSerializer.Deserialize<Amethyst.Core.Bios.BiosProfilePackage>(File.ReadAllText(Path.Combine(folder, "package.json")), json) ?? throw new InvalidDataException("package.json is empty.");
        if (package.Profiles.Count > 0) throw new InvalidDataException("package.json holds the sequence, withdrawals and changes. Profiles are separate files.");
        var profiles = Path.Combine(folder, "profiles");
        if (Directory.Exists(profiles)) package.Profiles = Directory.EnumerateFiles(profiles, "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(f => Amethyst.Core.Bios.BiosProfiles.Parse(File.ReadAllBytes(f))).ToList();
        if (File.Exists(outPath) && Amethyst.Core.Bios.BiosProfileStore.Check(File.ReadAllBytes(outPath)).Sequence >= package.Sequence) throw new InvalidDataException("Raise the sequence in package.json: installed copies only accept a higher one.");
        var data = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(package, json);
        Amethyst.Core.Bios.BiosProfileStore.Check(data);
        File.WriteAllBytes(outPath, data);
        Console.WriteLine($"Package {package.Sequence}: {package.Profiles.Count} profiles, {package.Revoked.Count} withdrawn -> {outPath}. Sign it before publishing.");
        return 0;
    }
    catch (Exception ex) when (ex is InvalidDataException or IOException or System.Text.Json.JsonException) { Console.Error.WriteLine(ex.Message); return 1; }
}

static int CheckPlaybook(string apbx, string digest, string outPath)
{
    if (!File.Exists(apbx)) { Console.Error.WriteLine($"{apbx} was not downloaded."); return 1; }
    string hash;
    using (var s = File.OpenRead(apbx)) hash = Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
    if (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
    {
        Console.Error.WriteLine($"GitHub published no sha256 digest for {Path.GetFileName(apbx)} (got '{digest}'), so the download can't be verified.");
        return 1;
    }
    if (!digest[7..].Equals(hash, StringComparison.OrdinalIgnoreCase))
    {
        Console.Error.WriteLine($"{Path.GetFileName(apbx)} does not match GitHub's digest ({digest[7..]} expected, {hash} downloaded).");
        return 1;
    }
    var temp = Path.Combine(Path.GetTempPath(), "amethyst-playbook-" + Guid.NewGuid().ToString("N")[..8]);
    try
    {
        Amethyst.Core.Playbooks.ApbxArchive.Extract(apbx, temp);
        var parsed = Amethyst.Core.Playbooks.PlaybookParser.Parse(temp);
        if (!parsed.Config.Name.Equals(Amethyst.Core.Playbooks.PlaybookSources.OfficialName, StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"{Path.GetFileName(apbx)} is the playbook '{parsed.Config.Name}', not the official '{Amethyst.Core.Playbooks.PlaybookSources.OfficialName}' playbook.");
            return 1;
        }
        if (parsed.Actions.Count == 0) { Console.Error.WriteLine($"{Path.GetFileName(apbx)} contains no actions."); return 1; }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
        File.Copy(apbx, outPath, overwrite: true);
        Console.WriteLine($"OK  {Path.GetFileName(outPath)}  {parsed.Config.DisplayName} (playbook.conf version {parsed.Config.Version}), {parsed.Actions.Count} actions, sha256 {hash}");
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"{Path.GetFileName(apbx)} is not a valid playbook: {ex.Message}");
        return 1;
    }
    finally
    {
        try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
    }
}
