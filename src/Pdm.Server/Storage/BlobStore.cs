using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Pdm.Server.Storage;

/// <summary>Ablage der Dateiinhalte. Inhalte werden ueber ihren SHA-256 adressiert und nie ueberschrieben.</summary>
public interface IBlobStore
{
    bool Exists(string hash);

    /// <summary>
    /// Speichert den Datenstrom, wenn sein SHA-256 dem erwarteten Hash entspricht.
    /// Liefert die Groesse; wirft <see cref="BlobHashMismatchException"/>, wenn der Inhalt nicht passt.
    /// Existiert der Inhalt bereits, wird nichts geschrieben (Deduplizierung).
    /// </summary>
    Task<long> PutAsync(string expectedHash, Stream content, CancellationToken ct);

    Stream OpenRead(string hash);
}

public sealed class BlobHashMismatchException(string expected, string actual)
    : Exception($"Hash passt nicht zum Inhalt: erwartet {expected}, berechnet {actual}.")
{
    public string Expected { get; } = expected;

    public string Actual { get; } = actual;
}

public static partial class BlobHash
{
    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex HashPattern();

    public static bool IsValid(string? hash) => hash is not null && HashPattern().IsMatch(hash);
}

/// <summary>
/// Tresor im Dateisystem: &lt;root&gt;/ab/cd/abcd...ef. Schreiben ueber eine Temp-Datei und atomares Verschieben,
/// fertige Inhalte werden schreibgeschuetzt.
/// </summary>
public sealed class FileSystemBlobStore : IBlobStore
{
    private readonly string _root;
    private readonly string _temp;

    public FileSystemBlobStore(string root)
    {
        _root = Path.GetFullPath(root);
        _temp = Path.Combine(_root, ".tmp");
        Directory.CreateDirectory(_temp);
    }

    public bool Exists(string hash) => BlobHash.IsValid(hash) && File.Exists(PathOf(hash));

    public async Task<long> PutAsync(string expectedHash, Stream content, CancellationToken ct)
    {
        if (!BlobHash.IsValid(expectedHash)) throw new ArgumentException("Ungueltiger Hash.", nameof(expectedHash));

        var tempFile = Path.Combine(_temp, Guid.NewGuid().ToString("N"));
        long size;
        string actual;
        try
        {
            using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            await using (var target = new FileStream(tempFile, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                var buffer = new byte[1 << 16];
                int read;
                while ((read = await content.ReadAsync(buffer, ct)) > 0)
                {
                    sha.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), ct);
                }
                size = target.Length;
                actual = Convert.ToHexStringLower(sha.GetHashAndReset());
            }

            if (actual != expectedHash) throw new BlobHashMismatchException(expectedHash, actual);

            var finalPath = PathOf(expectedHash);
            if (File.Exists(finalPath)) return size;          // schon vorhanden: dedupliziert

            Directory.CreateDirectory(Path.GetDirectoryName(finalPath)!);
            try
            {
                File.Move(tempFile, finalPath);
            }
            catch (IOException) when (File.Exists(finalPath))
            {
                return size;                                    // parallel von jemand anderem abgelegt
            }
            File.SetAttributes(finalPath, FileAttributes.ReadOnly);
            return size;
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    public Stream OpenRead(string hash)
    {
        if (!Exists(hash)) throw new FileNotFoundException("Inhalt nicht im Tresor.", hash);
        return new FileStream(PathOf(hash), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
    }

    /// <summary>Wurzelordner des Tresors.</summary>
    public string Root => _root;

    public string PathOf(string hash) => Path.Combine(_root, RelativePath(hash));

    /// <summary>Ablage relativ zur Wurzel: ab/cd/abcd...ef (gleich in Tresor und Sicherung).</summary>
    public static string RelativePath(string hash) => Path.Combine(hash[..2], hash[2..4], hash);
}
