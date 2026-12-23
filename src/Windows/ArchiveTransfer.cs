using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Threading;
using ServerPatch.Core;

namespace ServerPatch.Windows;

internal sealed partial class PackageArchive
{
    // The operator authenticates the entire ZIP against the hash obtained from the
    // trusted sender. Only the protected local copy ever supplies an installer.
    private static string Digest(Stream stream, CancellationToken token)
    {
        using var sha = SHA256.Create();
        var buffer = new byte[81920];
        stream.Position = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) != 0)
        {
            token.ThrowIfCancellationRequested();
            sha.TransformBlock(buffer, 0, read, buffer, 0);
        }
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        stream.Position = 0;
        return BitConverter.ToString(sha.Hash).Replace("-", "");
    }

    private static void Copy(Stream input, Stream output, long expected, long limit, CancellationToken token)
    {
        if (expected <= 0 || expected > limit) throw new InvalidDataException("Dimensione del file in archivio non valida.");
        var buffer = new byte[81920];
        long total = 0;
        int count;
        while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
        {
            token.ThrowIfCancellationRequested();
            total += count;
            if (total > expected) throw new InvalidDataException("Il file in archivio supera la dimensione dichiarata.");
            output.Write(buffer, 0, count);
        }
        if (total != expected) throw new InvalidDataException("File in archivio incompleto.");
    }

    private static void Report(IProgress<ProgressEvent> progress, string stage, int completed, int count, string message) =>
        progress?.Report(new ProgressEvent { Stage = stage, Percent = 100 * completed / count, Message = message });

    public string Export(string path, IProgress<ProgressEvent> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var directory = Open();
        var packages = Read(directory).Values.OrderBy(item => item.Variant, StringComparer.Ordinal).ToList();
        if (packages.Count == 0) throw new InvalidOperationException("L’archivio è vuoto. Scarica almeno un pacchetto.");
        string hash = null;
        StoreJson.ExportNew(path, output =>
        {
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
            {
                using (var bytes = new MemoryStream())
                {
                    StoreJson.Write(bytes, new Index { Packages = packages }, IndexLimit);
                    bytes.Position = 0;
                    using var index = zip.CreateEntry(IndexName).Open();
                    bytes.CopyTo(index);
                }
                var written = new HashSet<string>();
                int count = 0;
                foreach (var item in packages)
                {
                    token.ThrowIfCancellationRequested();
                    Report(progress, "Esportazione", count++, packages.Count, item.Variant);
                    if (!written.Add(item.Hash)) continue;
                    using var input = OpenVerified(directory, item, token);
                    using var payload = zip.CreateEntry(Payload(item.Hash), CompressionLevel.NoCompression).Open();
                    Copy(input, payload, input.Length, PublisherInstaller.MaxBytes, token);
                }
            }
            hash = Digest(output, token);
        });
        return hash;
    }

    private static Index ReadIndex(ZipArchive zip, CancellationToken token)
    {
        var entry = zip.GetEntry(IndexName) ?? throw new InvalidDataException("Manca Indice.json nell’archivio.");
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        Copy(stream, buffer, entry.Length, IndexLimit, token);
        buffer.Position = 0;
        try { return (Index)new DataContractJsonSerializer(typeof(Index)).ReadObject(buffer); }
        catch (SerializationException ex) { throw new InvalidDataException("Indice dell’archivio non valido.", ex); }
    }

    public int Import(string path, string hash, int reserveGb, IProgress<ProgressEvent> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!ValidHash(hash)) throw new InvalidDataException("Inserisci l’impronta SHA-256 ricevuta dal mittente fidato.");
        if (reserveGb is < 10 or > 9999) throw new ArgumentOutOfRangeException(nameof(reserveGb));
        path = Path.GetFullPath(path);
        StoreDirectory.CheckParents(Directory.GetParent(path));
        if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new InvalidDataException("Scegli un file ZIP ordinario.");
        using var file = File.OpenRead(path);
        if (file.Length == 0 || file.Length > (Variants.Count + 1L) * PublisherInstaller.MaxBytes ||
            !string.Equals(Digest(file, token), hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("L’impronta SHA-256 dell’archivio non corrisponde. Importazione annullata.");
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        if (zip.Entries.Count > Variants.Count + 1)
            throw new InvalidDataException("Troppi file nell’archivio.");
        var index = ReadIndex(zip, token);
        var entries = ResolveIndex(index, true);
        var expected = new HashSet<string>(index.Packages.Select(item => Payload(item.Hash))) { IndexName };
        if (zip.Entries.Any(e => !expected.Remove(e.FullName)) || expected.Count != 0)
            throw new InvalidDataException("L’archivio contiene file duplicati, mancanti o non previsti dall’indice.");

        var directory = Open();
        var existing = Read(directory);
        foreach (var item in entries.Values) CheckReplacement(existing, item);
        // Never extract a ZIP path. Staging names are generated here, in private storage.
        var staged = new Dictionary<string, string>();
        var drive = new DriveInfo(Path.GetPathRoot(directory));
        try
        {
            int count = 0;
            foreach (var item in entries.Values)
            {
                token.ThrowIfCancellationRequested();
                Report(progress, "Importazione", count++, entries.Count, item.Variant);
                var name = Payload(item.Hash);
                if (!staged.TryGetValue(name, out var temporary))
                {
                    var entry = zip.GetEntry(name);
                    if (entry.Length is <= 0 or > PublisherInstaller.MaxBytes)
                        throw new InvalidDataException("Dimensione del pacchetto non valida.");
                    if (drive.AvailableFreeSpace < ((long)reserveGb << 30) + entry.Length)
                        throw new IOException("Spazio insufficiente per importare l’archivio rispettando la riserva.");
                    temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + "." + Variants[item.Variant].Installer);
                    staged.Add(name, temporary);
                    using var input = entry.Open();
                    using var output = StoreDirectory.CreateFile(temporary);
                    Copy(input, output, entry.Length, PublisherInstaller.MaxBytes, token);
                    output.Flush(true);
                }
                StoreDirectory.VerifyFile(temporary);
                using var package = File.OpenRead(temporary);
                PublisherInstaller.Verify(package, Variants[item.Variant].Installer, item.Hash, token);
            }
            token.ThrowIfCancellationRequested();
            foreach (var pair in staged)
            {
                var destination = Path.Combine(directory, pair.Key);
                if (File.Exists(destination))
                {
                    StoreDirectory.VerifyFile(destination);
                    File.Replace(pair.Value, destination, null);
                }
                else File.Move(pair.Value, destination);
            }
            Publish(directory, existing, entries.Values);
            return entries.Count;
        }
        finally
        {
            foreach (var temporary in staged.Values) File.Delete(temporary);
        }
    }
}
