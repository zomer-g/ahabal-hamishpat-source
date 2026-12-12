#!/usr/bin/env dotnet run
#:property UseAppHost=false
// No apphost: `dotnet run` then starts this through dotnet.exe, which Microsoft signs, instead
// of through a freshly built, unsigned release-crypto.exe in %TEMP% — which Smart App Control,
// in enforcement mode on the release machine, blocks ("An Application Control policy has
// blocked this file"), and with it every release.
//
// The signing half of the release scripts, in C# rather than in PowerShell.
//
// Not a preference. The scripts in this folder run under Windows PowerShell 5.1, which is
// .NET Framework 4.8 — and every API this needs arrived later: ExportSubjectPublicKeyInfo
// in .NET Core 3.0, ImportFromPem and the DSASignatureFormat overloads in .NET 5,
// ExportECPrivateKeyPem in .NET 7. Written inline, the scripts parse cleanly and then fail
// at the moment of signing, which is the worst possible time to discover it. PowerShell 7
// would have them, and it is not installed here.
//
// A file-based app (`dotnet run release-crypto.cs`), so there is no project to add to the
// solution and nothing for `dotnet test Ahabal.slnx` to pick up. The SDK is already a
// prerequisite for building a release at all.
//
// Verification lives in Ahabal.Core/Updates/ManifestSignature.cs. The two agree on curve,
// hash and signature format by being written to the same three lines — and the `sign`
// command below re-verifies what it just produced, so a disagreement fails here rather
// than on a lawyer's machine.

using System.Security.Cryptography;
using System.Text;

if (args.Length == 0) return Usage();

switch (args[0])
{
    case "newkey" when args.Length == 2:
        return NewKey(args[1]);

    case "encrypt" when args.Length == 2:
        return Encrypt(args[1]);

    case "sign" when args.Length == 4:
        return Sign(keyPath: args[1], manifestPath: args[2], signaturePath: args[3]);

    default:
        return Usage();
}

static int Usage()
{
    Console.Error.WriteLine("usage: release-crypto.cs newkey <private-key-path>");
    Console.Error.WriteLine("       release-crypto.cs encrypt <private-key-path>");
    Console.Error.WriteLine("       release-crypto.cs sign <key> <manifest> <signature-out>");
    return 2;
}

// The private key is stored encrypted with a passphrase, and never otherwise.
//
// File permissions alone do not tell the release author apart from anything else running as
// them: an npm postinstall script, a NuGet package's build step, a tool with shell access. Any
// of those could copy a plain PEM, and with it sign an "update" that every installation would
// install (docs/SECURITY-AUDIT.md, S9). Encrypted, the copy is useless without the
// passphrase, which is typed at signing time and exists only in this process's memory.
//
// PKCS#8, AES-256-CBC, key derived with PBKDF2-SHA256 at 600,000 iterations — slow enough
// that guessing a reasonable passphrase from a stolen file is not a weekend's work.
static PbeParameters Protection() =>
    new(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 600_000);

static int NewKey(string path)
{
    using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    var passphrase = AskNew();
    if (passphrase is null) return 1;

    try
    {
        // No BOM. The PEM is read back by ImportFromEncryptedPem, which does not want one.
        File.WriteAllText(path, ecdsa.ExportEncryptedPkcs8PrivateKeyPem(passphrase, Protection()), new UTF8Encoding(false));
    }
    finally
    {
        Array.Clear(passphrase);
    }

    PrintPublic(ecdsa);
    return 0;
}

// Encrypts an existing plain key where it is. The key itself does not change, so neither does
// the public half that installations trust: nothing needs rebuilding.
static int Encrypt(string path)
{
    var pem = File.ReadAllText(path);
    if (IsEncrypted(pem))
    {
        Console.Error.WriteLine("המפתח כבר מוצפן.");
        return 0;
    }

    using var ecdsa = ECDsa.Create();
    ecdsa.ImportFromPem(pem);
    var before = ecdsa.ExportSubjectPublicKeyInfo();

    var passphrase = AskNew();
    if (passphrase is null) return 1;

    try
    {
        var encrypted = ecdsa.ExportEncryptedPkcs8PrivateKeyPem(passphrase, Protection());

        // Read back before anything is replaced: an encrypted file that does not open with the
        // passphrase just typed would be a key lost, not a key protected.
        using var check = ECDsa.Create();
        check.ImportFromEncryptedPem(encrypted, passphrase);
        if (!check.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(before))
        {
            Console.Error.WriteLine("המפתח המוצפן אינו זהה למקורי. הקובץ לא שונה.");
            return 1;
        }

        // Overwritten in place, so the file keeps the owner-only permissions it was given.
        File.WriteAllText(path, encrypted, new UTF8Encoding(false));
    }
    finally
    {
        Array.Clear(passphrase);
    }

    Console.Error.WriteLine("המפתח הוצפן. המפתח הציבורי לא השתנה:");
    PrintPublic(ecdsa);
    return 0;
}

static int Sign(string keyPath, string manifestPath, string signaturePath)
{
    var pem = File.ReadAllText(keyPath);

    // A plain key is refused, not used with a warning. A warning is read once and then
    // scrolled past at every release after it.
    if (!IsEncrypted(pem))
    {
        Console.Error.WriteLine("מפתח החתימה שמור ללא הצפנה, ולא ייחתם בו. הצפינו אותו פעם אחת:");
        Console.Error.WriteLine("  .\\scripts\\new-release-key.ps1 -Encrypt");
        return 3;
    }

    using var ecdsa = ECDsa.Create();
    var passphrase = Ask("סיסמת מפתח החתימה: ");
    try
    {
        ecdsa.ImportFromEncryptedPem(pem, passphrase);
    }
    catch (CryptographicException)
    {
        Console.Error.WriteLine("הסיסמה שגויה, או שהקובץ פגום. לא נחתם דבר.");
        return 1;
    }
    finally
    {
        Array.Clear(passphrase);
    }

    // The bytes of the file as they sit on disk, which is what the application verifies.
    // Anything that rewrites the manifest afterwards — an editor adding a BOM, a tool
    // normalising line endings — invalidates this and the update is refused.
    var manifest = File.ReadAllBytes(manifestPath);

    var signature = ecdsa.SignData(
        manifest, HashAlgorithmName.SHA256,
        DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

    if (!ecdsa.VerifyData(
            manifest, signature, HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
    {
        Console.Error.WriteLine("החתימה שנוצרה אינה מאמתת את עצמה. אל תפרסמו.");
        return 1;
    }

    File.WriteAllText(
        signaturePath, Convert.ToBase64String(signature), new UTF8Encoding(false));

    Console.WriteLine($"FINGERPRINT {Fingerprint(ecdsa)}");
    return 0;
}

static bool IsEncrypted(string pem) => pem.Contains("-----BEGIN ENCRYPTED PRIVATE KEY-----", StringComparison.Ordinal);

// Two machine-readable lines, because the caller has to paste one of them into a source file
// and show the other to a human.
static void PrintPublic(ECDsa ecdsa)
{
    Console.WriteLine($"PUBLIC {Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo())}");
    Console.WriteLine($"FINGERPRINT {Fingerprint(ecdsa)}");
}

static char[]? AskNew()
{
    var first = Ask("סיסמה חדשה למפתח (12 תווים לפחות): ");
    if (first.Length < 12)
    {
        Console.Error.WriteLine("הסיסמה קצרה מ-12 תווים.");
        Array.Clear(first);
        return null;
    }

    var second = Ask("שוב, לאימות: ");
    var same = first.AsSpan().SequenceEqual(second);
    Array.Clear(second);
    if (!same)
    {
        Console.Error.WriteLine("שתי הסיסמאות אינן זהות.");
        Array.Clear(first);
        return null;
    }

    return first;
}

// Typed without an echo, to stderr so it never lands in the output the release script reads.
// Characters, not a string: a char array can be cleared once it has been used.
static char[] Ask(string prompt)
{
    Console.Error.Write(prompt);

    // Piped in, as a test does: a line from stdin. Still never an argument, which any other
    // process on the machine can read from the process list.
    if (Console.IsInputRedirected)
    {
        var line = Console.In.ReadLine() ?? "";
        Console.Error.WriteLine();
        return line.ToCharArray();
    }

    var typed = new List<char>();

    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter) break;
        if (key.Key == ConsoleKey.Backspace)
        {
            if (typed.Count > 0) typed.RemoveAt(typed.Count - 1);
            continue;
        }
        if (!char.IsControl(key.KeyChar)) typed.Add(key.KeyChar);
    }

    Console.Error.WriteLine();
    var result = typed.ToArray();
    typed.Clear();
    return result;
}

/// <summary>The same eight bytes ReleaseKeys.Fingerprint produces, so the two can be compared by eye.</summary>
static string Fingerprint(ECDsa key)
{
    var digest = SHA256.HashData(key.ExportSubjectPublicKeyInfo());
    return Convert.ToHexString(digest.AsSpan(0, 8)).ToLowerInvariant();
}
