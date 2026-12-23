using System;
using System.Runtime.InteropServices;

namespace ServerPatch.Windows;

// WinRAR uses the same English version string table in localized packages.
// Its two menu resources identify the actual UI language independently of Windows.
internal static class WinRarLanguage
{
    private const uint LoadAsDataFileExclusive = 0x40;
    private const uint ResourceEnumLn = 1, ResourceEnumValidate = 8;
    private static readonly IntPtr Menu = new(4);

    private delegate bool LanguageCallback(IntPtr module, IntPtr type, IntPtr name, ushort language, IntPtr context);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool EnumResourceLanguagesExW(IntPtr module, IntPtr type, string name,
        LanguageCallback callback, IntPtr context, uint flags, ushort language);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool FreeLibrary(IntPtr module);

    internal static string Read(string path)
    {
        // Map the local file as data only. Never execute the program or load its dependencies.
        var file = LoadLibraryExW(path, IntPtr.Zero, LoadAsDataFileExclusive);
        if (file == IntPtr.Zero) return "";
        try { return Locale(MenuLanguage(file, "MAIN_MENU"), MenuLanguage(file, "VIEW_MENU")); }
        finally { FreeLibrary(file); }
    }

    private static ushort MenuLanguage(IntPtr file, string name)
    {
        ushort id = 0;
        int count = 0;
        bool Record(IntPtr module, IntPtr type, IntPtr resource, ushort language, IntPtr context)
        {
            id = language;
            return ++count == 1;
        }

        // Enumerate the binary's own resources, excluding external system language packs.
        bool complete = EnumResourceLanguagesExW(file, Menu, name, Record, IntPtr.Zero,
            ResourceEnumLn | ResourceEnumValidate, 0);
        return complete && count == 1 ? id : (ushort)0;
    }

    internal static string Locale(ushort main, ushort view) => main != view ? "" : main switch
    {
        1040 => "it",
        1033 => "en",
        _ => ""
    };
}
