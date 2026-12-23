using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using ServerPatch.Core;

namespace ServerPatch.Windows;

// Read the package identity without extracting any files or running package scripts.
// Chocolatey is responsible for dependency resolution and installation.
internal static class FeedPackage
{
    public const string IndexName = "SHA256SUMS";
    public const long GiB = 1024L * 1024 * 1024;
    public const long MaxBytes = 5 * GiB;
    public const int MaxCount = 1000;

    public static PackageInfo Read(string path) => Read(path, null);

    public static PackageInfo Read(string path, ISet<string> dependencies)
    {
        RejectLink(path);
        using var file = File.OpenRead(path);
        if (file.Length == 0 || file.Length > MaxBytes)
            throw new InvalidDataException("Dimensione del pacchetto non valida.");

        using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        var manifests = zip.Entries.Where(entry =>
            entry.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase)).ToList();
        if (manifests.Count != 1 || manifests[0].FullName.IndexOfAny(new[] { '/', '\\' }) >= 0 ||
            manifests[0].Length > 1024 * 1024)
            throw new InvalidDataException("La radice del pacchetto deve contenere un solo file .nuspec di dimensioni non superiori a 1 MiB.");

        using var xml = manifests[0].Open();
        using var reader = XmlReader.Create(xml, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 1024 * 1024
        });
        var package = XElement.Load(reader);
        XNamespace ns = package.Name.Namespace;
        var metadata = package.Elements(ns + "metadata").SingleOrDefault();
        if (package.Name.LocalName != "package" || metadata == null)
            throw new InvalidDataException("Metadati del pacchetto NuGet non validi.");

        var id = metadata.Elements(ns + "id").SingleOrDefault()?.Value.Trim();
        var version = metadata.Elements(ns + "version").SingleOrDefault()?.Value.Trim();
        if (!Input.PackageId(id) || !Versions.Valid(version) ||
            !string.Equals(Path.GetFileName(path), $"{id}.{version}.nupkg", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Il file {Path.GetFileName(path)} deve contenere una versione stabile e avere il nome <id>.<versione>.nupkg.");

        foreach (var dep in metadata.Descendants(ns + "dependency"))
        {
            var dependency = dep.Attribute("id")?.Value.Trim();
            if (!Input.PackageId(dependency))
                throw new InvalidDataException($"Il pacchetto {id} contiene un ID di dipendenza non valido.");
            dependencies?.Add(dependency);
        }

        file.Position = 0;
        return new PackageInfo
        {
            Id = id, Version = version, Source = Path.GetDirectoryName(path),
            FileName = Path.GetFileName(path), Size = file.Length, Hash = Digest(file)
        };
    }

    public static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("L’archivio può contenere solo file e cartelle senza collegamenti.");
    }

    // LF and ordinal sorting keep the digest independent of locale and filesystem order.
    public static byte[] Manifest(IEnumerable<PackageInfo> packages) =>
        Encoding.UTF8.GetBytes(string.Concat(packages.OrderBy(p => p.FileName, StringComparer.Ordinal)
            .Select(p => $"{p.Hash}  {p.FileName}\n")));

    public static string Digest(Stream data)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
    }
}
