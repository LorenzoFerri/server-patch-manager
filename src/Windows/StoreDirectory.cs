using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace ServerPatch.Windows;

/// <summary>Private storage shared by elevated operators and the scheduled SYSTEM worker.</summary>
public static class StoreDirectory
{
    static bool Windows => Environment.OSVersion.Platform == PlatformID.Win32NT;
    static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    static readonly SecurityIdentifier SystemAccount = new(WellKnownSidType.LocalSystemSid, null);

    public static string OpenMachine()
    {
        if (!Windows)
            throw new PlatformNotSupportedException("L'archivio locale richiede Windows.");
        string parent = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (string.IsNullOrEmpty(parent))
            throw new DirectoryNotFoundException("La cartella di sistema dei dati delle applicazioni non è disponibile.");
        return Create(Path.Combine(parent, "ServerPatchManager"));
    }

    // Only create the requested directory. Never silently change ownership on an existing path.
    public static string Create(string path) => Create(path, null);

    internal static string Create(string path, string readerSid)
    {
        SecurityIdentifier reader = Windows && readerSid != null ? new SecurityIdentifier(readerSid) : null;
        string full = Path.GetFullPath(path);
        DirectoryInfo parent = Directory.GetParent(full);
        if (parent == null || !parent.Exists)
            throw new DirectoryNotFoundException("La cartella superiore deve già esistere.");
        if (Windows && new DriveInfo(Path.GetPathRoot(full)).DriveType != DriveType.Fixed)
            throw new IOException("Per l'archivio protetto è necessario un disco locale fisso.");
        CheckParents(parent);
        if (Windows)
        {
            var acl = new DirectorySecurity();
            const InheritanceFlags inherited = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            Restrict(acl, inherited);
            if (reader != null)
                acl.AddAccessRule(new FileSystemAccessRule(reader, FileSystemRights.ReadAndExecute,
                    inherited, PropagationFlags.None, AccessControlType.Allow));
            Directory.CreateDirectory(full, acl);
        }
        else
        {
            // Mono tests use a private temporary tree. OpenMachine never enters this branch.
            Directory.CreateDirectory(full);
        }
        VerifyDirectory(full, reader);
        return full;
    }

    internal static void CheckParents(DirectoryInfo directory)
    {
        for (var item = directory; item != null; item = item.Parent)
            if ((File.GetAttributes(item.FullName) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Il percorso dell'archivio non può contenere collegamenti ad altre cartelle.");
    }

    internal static void VerifyDirectory(string path, SecurityIdentifier reader = null)
    {
        if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != FileAttributes.Directory)
            throw new IOException("Per l'archivio è necessaria una cartella ordinaria.");
        if (Windows) VerifyAccess(Directory.GetAccessControl(path), reader);
    }

    public static void VerifyFile(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new IOException("Per l'archivio è necessario un file ordinario.");
        if (Windows) VerifyAccess(File.GetAccessControl(path));
    }

    public static FileStream CreateFile(string path) => OpenExclusive(path, FileMode.CreateNew);

    internal static FileStream OpenExclusive(string path, FileMode mode)
    {
        if (!Windows)
            return new FileStream(path, mode, FileAccess.ReadWrite, FileShare.None);
        var acl = new FileSecurity();
        Restrict(acl, InheritanceFlags.None);
        return new FileStream(path, mode, FileSystemRights.Read | FileSystemRights.Write,
            FileShare.None, 8192, FileOptions.None, acl);
    }

    static void Restrict(FileSystemSecurity acl, InheritanceFlags inheritance)
    {
        acl.SetAccessRuleProtection(true, false);
        using var identity = WindowsIdentity.GetCurrent();
        acl.SetOwner(identity.IsSystem ? SystemAccount : Administrators);
        foreach (SecurityIdentifier id in new[] { Administrators, SystemAccount })
            acl.AddAccessRule(new FileSystemAccessRule(id, FileSystemRights.FullControl,
                inheritance, PropagationFlags.None, AccessControlType.Allow));
    }

    static void VerifyAccess(FileSystemSecurity acl, SecurityIdentifier reader = null)
    {
        var owner = acl.GetOwner(typeof(SecurityIdentifier));
        if (!acl.AreAccessRulesProtected || !(Administrators.Equals(owner) || SystemAccount.Equals(owner)))
            throw new UnauthorizedAccessException("L'archivio locale richiede un elenco di controllo degli accessi (ACL) protetto e un proprietario attendibile.");

        bool system = false, admin = false;
        bool canRead = reader == null || Administrators.Equals(reader) || SystemAccount.Equals(reader);
        foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow ||
                (rule.PropagationFlags & PropagationFlags.InheritOnly) != 0)
                throw new UnauthorizedAccessException("Regola di accesso imprevista nell'archivio protetto.");
            if (Administrators.Equals(rule.IdentityReference)) admin = rule.FileSystemRights == FileSystemRights.FullControl;
            else if (SystemAccount.Equals(rule.IdentityReference)) system = rule.FileSystemRights == FileSystemRights.FullControl;
            else if (rule.IdentityReference.Equals(reader) &&
                rule.FileSystemRights == (FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize)) canRead = true;
            else throw new UnauthorizedAccessException("L'archivio protetto concede autorizzazioni non previste.");
        }
        if (!admin || !system || !canRead)
            throw new UnauthorizedAccessException("Nell'archivio locale mancano le autorizzazioni necessarie.");
    }
}
