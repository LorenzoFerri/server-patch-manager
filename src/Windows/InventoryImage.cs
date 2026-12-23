using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Text.RegularExpressions;

namespace ServerPatch.Windows;

internal static class InventoryImage
{
    // Only inspect the product's known application binaries. An uninstall icon often
    // points to a setup program with a different architecture from the application.
    public static string Probe(string[] processes, string installLocation, string displayIcon)
    {
        try
        {
            string icon = Regex.Replace(displayIcon, @",\s*-?[0-9]+$", "").Trim('"');
            string folder = installLocation.Trim('"');
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string process in processes)
            {
                string file = process + ".exe";
                if (icon.EndsWith(@"\" + file, StringComparison.OrdinalIgnoreCase))
                    paths.Add(icon);
                if (folder != "")
                    paths.Add(Path.Combine(folder, file));
            }

            // Chrome's updater can register a 64-bit browser in the 32-bit view.
            if (processes.Contains("chrome"))
            {
                foreach (var root in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
                {
                    var location = Environment.GetFolderPath(root);
                    if (location.Length > 0)
                        paths.Add(Path.Combine(location, @"Google\Chrome\Application\chrome.exe"));
                }
            }

            string measured = "";
            foreach (var path in paths)
            {
                if (!Regex.IsMatch(path, @"\A[A-Za-z]:\\")) continue;
                var file = new FileInfo(path);
                var root = file.Directory.Root;
                if (new DriveInfo(root.FullName).DriveType != DriveType.Fixed) continue;
                // Walk from the root so an inventory read cannot follow a directory junction.
                var parents = new Stack<DirectoryInfo>();
                for (var d = file.Directory; d != null; d = d.Parent) parents.Push(d);
                foreach (var directory in parents)
                {
                    if (!directory.Exists) break;
                    if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint)) return "unknown";
                }
                if (!file.Exists) continue;
                if (file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return "unknown";
                using var image = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var arch = Architecture(image);
                if (measured != "" && measured != arch) return "unknown";
                measured = arch;
            }
            return measured;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException
            or ArgumentException or NotSupportedException)
        {
            return "unknown";
        }
    }

    internal static string Architecture(Stream image)
    {
        // DOS signature, e_lfanew, PE signature, then IMAGE_FILE_HEADER.Machine.
        using var data = new BinaryReader(image, System.Text.Encoding.ASCII, leaveOpen: true);
        image.Position = 0;
        if (image.Length < 64 || data.ReadUInt16() != 0x5a4d) return "unknown";
        image.Position = 0x3c;
        uint header = data.ReadUInt32();
        if (header < 64 || header > image.Length - 24) return "unknown";
        image.Position = header;
        if (data.ReadUInt32() != 0x4550) return "unknown";
        return data.ReadUInt16() switch
        {
            0x014c => "x86",
            0x8664 => "x64",
            _ => "unknown"
        };
    }
}
