using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using ServerPatch.Core;

namespace ServerPatch.Windows;

internal static class FeedFiles
{
    public static FeedSnapshot Read(string path, bool machine, CancellationToken token,
        Action<ProgressEvent> progress = null, ISet<string> dependencies = null)
    {
        var folder = new DirectoryInfo(path);
        StoreDirectory.CheckParents(folder);
        if (machine) StoreDirectory.VerifyDirectory(folder.FullName);

        var files = folder.EnumerateFileSystemInfos()
            .Where(entry => !(entry is FileInfo && entry.Name.Equals(FeedPackage.IndexName, StringComparison.OrdinalIgnoreCase)))
            .Take(FeedPackage.MaxCount + 1).ToList();
        if (files.Count == 0 || files.Count > FeedPackage.MaxCount)
            throw new InvalidDataException("Scegli una cartella senza sottocartelle che contenga da 1 a 1000 pacchetti Chocolatey.");

        var rows = new List<PackageInfo>();
        long remaining = FeedPackage.MaxBytes;
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            if (!(file is FileInfo info) || !file.Name.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"La cartella dei pacchetti contiene un elemento imprevisto ({file.Name}).");
            if (info.Length > remaining)
                throw new InvalidOperationException("I pacchetti superano il limite di 5 GiB per l’archivio.");
            remaining -= info.Length;
            if (machine) StoreDirectory.VerifyFile(file.FullName);
            rows.Add(FeedPackage.Read(file.FullName, dependencies));
            Notify(progress, "Verifica", file.Name, rows.Count, files.Count);
        }

        var snapshot = Describe(rows);
        if (snapshot.Packages.Count != rows.Count)
            throw new InvalidDataException("L’archivio contiene pacchetti duplicati.");
        snapshot.Path = folder.FullName;
        var index = Path.Combine(folder.FullName, FeedPackage.IndexName);
        if (machine || File.Exists(index))
        {
            if (machine) StoreDirectory.VerifyFile(index);
            FeedPackage.RejectLink(index);
            using var input = File.OpenRead(index);
            if (input.Length > 1024 * 1024 || FeedPackage.Digest(input) != snapshot.Hash)
                throw new InvalidDataException("Le impronte in SHA256SUMS non corrispondono ai file dei pacchetti.");
        }

        snapshot.Message = machine
            ? "Verifica dell’archivio protetto e delle impronte dei pacchetti completata."
            : "Impronte dei pacchetti calcolate. Prima di approvarli, controlla che i pacchetti e le relative dipendenze siano utilizzabili offline.";
        return snapshot;
    }

    public static FeedSnapshot Describe(IEnumerable<PackageInfo> packages)
    {
        var unique = new Dictionary<string, PackageInfo>(StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in packages)
        {
            var key = item.Id + "|" + Versions.Parse(item.Version);
            if (unique.TryGetValue(key, out var existing))
            {
                if (item.Hash != existing.Hash)
                    throw new InvalidDataException($"Il pacchetto {item.Id} {item.Version} è presente con contenuti diversi.");
                continue;
            }
            if (!names.Add(item.FileName))
                throw new InvalidDataException($"Più pacchetti usano il nome di file {item.FileName}.");
            unique.Add(key, item);
        }

        var rows = unique.Values.OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(p => Versions.Parse(p.Version)).ToList();
        if (rows.Count > FeedPackage.MaxCount || rows.Sum(p => p.Size) > FeedPackage.MaxBytes)
            throw new InvalidOperationException("L’archivio può contenere al massimo 1000 pacchetti per un totale di 5 GiB.");

        using var manifest = new MemoryStream(FeedPackage.Manifest(rows));
        return new FeedSnapshot { Packages = rows, Hash = FeedPackage.Digest(manifest) };
    }

    public static void Copy(FeedSnapshot source, string directory, int reserveGb, bool machine,
        Action<ProgressEvent> progress, CancellationToken token)
    {
        CheckSpace(directory, source.Packages.Sum(p => p.Size), reserveGb);
        int copied = 0;
        foreach (var package in source.Packages)
        {
            token.ThrowIfCancellationRequested();
            string sourcePath = Path.Combine(package.Source, package.FileName);
            string targetPath = Path.Combine(directory, package.FileName);
            FeedPackage.RejectLink(sourcePath);
            using var input = File.OpenRead(sourcePath);
            if (input.Length != package.Size)
                throw new InvalidDataException($"Il pacchetto {package.FileName} è cambiato durante la copia.");
            using var output = OpenNew(targetPath, machine);
            input.CopyTo(output);
            output.Flush(true);
            output.Position = 0;
            if (FeedPackage.Digest(output) != package.Hash)
                throw new InvalidDataException($"Verifica della copia di {package.FileName} non riuscita.");
            Notify(progress, "Copia", package.FileName, ++copied, source.Packages.Count);
        }
        token.ThrowIfCancellationRequested();
        using var index = OpenNew(Path.Combine(directory, FeedPackage.IndexName), machine);
        var manifest = FeedPackage.Manifest(source.Packages);
        index.Write(manifest, 0, manifest.Length);
        index.Flush(true);
    }

    static FileStream OpenNew(string path, bool machine) => machine
        ? StoreDirectory.CreateFile(path)
        : new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);

    public static void CheckSpace(string path, long bytes, int reserveGb)
    {
        var volume = new DriveInfo(Path.GetPathRoot(path));
        bool system = Environment.OSVersion.Platform == PlatformID.Win32NT &&
            string.Equals(volume.Name, Path.GetPathRoot(Environment.SystemDirectory),
                StringComparison.OrdinalIgnoreCase);
        long reserve = system ? Math.Max(reserveGb, 10) * FeedPackage.GiB : FeedPackage.GiB;
        if (volume.AvailableFreeSpace - bytes < reserve + 1024 * 1024)
            throw new IOException($"Spazio insufficiente sull’unità {volume.Name} per copiare e verificare i pacchetti.");
    }

    public static void Notify(Action<ProgressEvent> report, string stage, string message, int done, int total) =>
        report?.Invoke(new ProgressEvent { Stage = stage, Message = message, Percent = done * 100 / total });
}
