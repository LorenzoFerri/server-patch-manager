using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace ServerPatch.Windows;

// Scheduled processes must continue to use the approved build after the
// portable application is moved, upgraded, or removed.
internal static class SchedulerRuntime
{
    private const string EntryPoint = "ServerPatch.exe";
    private const string Configuration = EntryPoint + ".config";
    private static readonly string[] Required =
    {
        EntryPoint, "ServerPatch.Core.dll", "ServerPatch.Windows.dll", "ServerPatch.Desktop.dll"
    };

    private static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "");

    private static string[] Files(string directory)
    {
        var files = Directory.GetFileSystemEntries(directory);
        var names = files.Select(Path.GetFileName).ToArray();
        if (Required.Except(names).Any() || names.Except(Required).Any(name => name != Configuration))
            throw new InvalidDataException("Nella copia del programma usata per le attività pianificate mancano alcuni file o sono presenti file imprevisti.");
        return files;
    }

    internal static string Fingerprint(string directory)
    {
        using var sha = SHA256.Create();
        var manifest = new StringBuilder();
        foreach (var path in Files(directory).OrderBy(path => path, StringComparer.Ordinal))
        {
            using var input = File.OpenRead(path);
            manifest.Append(Path.GetFileName(path)).Append(' ').Append(Hex(sha.ComputeHash(input))).Append('\n');
        }
        return Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(manifest.ToString())));
    }

    internal static string Stage(string root)
    {
        string source = Assembly.GetEntryAssembly().Location;
        if (!string.Equals(Path.GetFileName(source), EntryPoint, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Per pianificare gli interventi è necessario il pacchetto completo di ServerPatch.");

        var runtime = StoreDirectory.Create(Path.Combine(root, "Runtime"));
        var scratch = StoreDirectory.Create(Path.Combine(runtime, Guid.NewGuid().ToString("N")));
        try
        {
            foreach (var name in Required.Concat(new[] { Configuration }))
            {
                var file = Path.Combine(Path.GetDirectoryName(source), name);
                if (name == Configuration && !File.Exists(file)) continue;
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("I file del programma non possono essere collegamenti.");

                using var input = File.OpenRead(file);
                if (name != Configuration && AssemblyName.GetAssemblyName(file).Name != Path.GetFileNameWithoutExtension(name))
                    throw new InvalidDataException("L’identità dell’assembly non corrisponde a quella prevista per " + name);
                using var output = StoreDirectory.CreateFile(Path.Combine(scratch, name));
                input.CopyTo(output);
                output.Flush(true);
            }

            var hash = Fingerprint(scratch);
            var destination = Path.Combine(runtime, hash);
            if (!Directory.Exists(destination)) Directory.Move(scratch, destination);
            return hash;
        }
        finally
        {
            if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
        }
    }

    internal static string Validate(string root, string hash)
    {
        if (hash == null || hash.Length != 64 || hash.Any(c => !Uri.IsHexDigit(c)))
            throw new InvalidDataException("L’impronta della copia del programma per le attività pianificate non è valida.");
        var runtime = Path.Combine(root, "Runtime");
        var directory = Path.Combine(runtime, hash);
        StoreDirectory.VerifyDirectory(runtime);
        StoreDirectory.VerifyDirectory(directory);
        foreach (var path in Files(directory)) StoreDirectory.VerifyFile(path);
        if (Fingerprint(directory) != hash)
            throw new InvalidDataException("I file del programma per le attività pianificate sono cambiati dopo l’approvazione.");
        return Path.Combine(directory, EntryPoint);
    }
}
