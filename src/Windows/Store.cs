using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using ServerPatch.Core;

namespace ServerPatch.Windows;

/// <summary>One immutable snapshot per commit. Only the current job document defines its lifecycle.</summary>
public sealed class FileStore : IStore
{
    const int ProfileLimit = 1024 * 1024;
    readonly string jobs;
    readonly string settingsFile;
    readonly string locks;
    public string Root { get; }

    public FileStore(string root)
    {
        Root = StoreDirectory.Create(root);
        jobs = StoreDirectory.Create(Path.Combine(Root, "Jobs"));
        locks = StoreDirectory.Create(Path.Combine(Root, "Locks"));
        settingsFile = Path.Combine(Root, "Settings.json");
    }

    // The coordinator controls lease lifetimes across the read, decision and commit.
    // A stale file left by a crashed process is inert; the open handle owns the lease.
    public IDisposable Acquire() => OpenLock("coordinator");
    public IDisposable Lease(string jobId) => OpenLock(JobKey(jobId));

    FileStream OpenLock(string name)
    {
        string path = Path.Combine(locks, name + ".lock");
        if (File.Exists(path)) StoreDirectory.VerifyFile(path);
        return StoreDirectory.OpenExclusive(path, FileMode.OpenOrCreate);
    }

    internal static string JobKey(string id)
    {
        if (!Guid.TryParseExact(id, "N", out var value) || value.ToString("N") != id || value == Guid.Empty)
            throw new InvalidDataException("Specifica un ID attività non vuoto nel formato previsto.");
        return id;
    }

    string JobPath(string id) => Path.Combine(jobs, JobKey(id) + ".json");

    public void Save(Job job)
    {
        using var access = StoreDirectory.SnapshotLock(locks, write: true);
        StoreJson.Commit(JobPath(job.Id), output => StoreJson.Write(output, job));
    }

    public Job Load(string id)
    {
        using var access = StoreDirectory.SnapshotLock(locks, write: false);
        return ReadJob(id);
    }

    private Job ReadJob(string id)
    {
        var job = StoreJson.Read<Job>(JobPath(id), true);
        if (job.Id != id || !Enum.IsDefined(typeof(Phase), job.Phase) ||
            job.Baseline == null || job.Log == null || job.Results == null || job.Warnings == null ||
            job.Apps == null || job.Updates == null)
            throw new InvalidDataException("Dati non validi per l'attività " + id);
        return job;
    }

    public List<Job> History()
    {
        using var access = StoreDirectory.SnapshotLock(locks, write: false);
        StoreDirectory.VerifyDirectory(jobs);
        return Directory.EnumerateFiles(jobs, "*.json")
            .Select(path => ReadJob(Path.GetFileNameWithoutExtension(path)))
            .OrderByDescending(job => job.UpdatedUtc)
            .ThenBy(job => job.Id, StringComparer.Ordinal)
            .ToList();
    }

    public Settings ReadSettings()
    {
        using var access = StoreDirectory.SnapshotLock(locks, write: false);
        Settings settings;
        try { settings = StoreJson.Read<Settings>(settingsFile, true); }
        catch (FileNotFoundException) { return new Settings(); }
        Input.Validate(settings);
        return settings;
    }

    public void SaveSettings(Settings settings)
    {
        Input.Validate(settings);
        using var access = StoreDirectory.SnapshotLock(locks, write: true);
        StoreJson.Commit(settingsFile, stream => StoreJson.Write(stream, settings));
    }

    // The profile carries timing, disk reserve and exclusions. Version policies stay on this server.
    public Settings ImportSettings(string path)
    {
        var profile = StoreJson.Read<PortableProfile>(path, false, ProfileLimit);
        if (profile.Schema != 1) throw new InvalidDataException("Versione del profilo non supportata.");
        var settings = ReadSettings();
        settings.ReserveGb = profile.ReserveGb;
        settings.StartHour = profile.StartHour;
        settings.StartMinute = profile.StartMinute;
        settings.WindowMinutes = profile.WindowMinutes;
        settings.RestartAfterMinutes = profile.RestartAfterMinutes;
        settings.GraceMinutes = profile.GraceMinutes;
        settings.Exclusions = profile.Exclusions;
        Input.Validate(settings);
        return settings;
    }

    public void ExportSettings(Settings settings, string path)
    {
        Input.Validate(settings);
        var profile = new PortableProfile
        {
            Schema = 1,
            ReserveGb = settings.ReserveGb,
            StartHour = settings.StartHour,
            StartMinute = settings.StartMinute,
            WindowMinutes = settings.WindowMinutes,
            RestartAfterMinutes = settings.RestartAfterMinutes,
            GraceMinutes = settings.GraceMinutes,
            Exclusions = settings.Exclusions
        };
        StoreJson.ExportNew(path, stream => StoreJson.Write(stream, profile, ProfileLimit));
    }

    public IDisposable Watch(Action changed)
    {
        if (changed == null) throw new ArgumentNullException(nameof(changed));
        var watcher = new FileSystemWatcher(jobs, "*.json")
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite
        };
        // Notifications only invalidate a view. The next read always loads a full committed snapshot.
        watcher.Renamed += (_, _) => changed();
        watcher.Created += (_, _) => changed();
        watcher.Changed += (_, _) => changed();
        watcher.Deleted += (_, _) => changed();
        watcher.Error += (_, _) => changed();
        try
        {
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch
        {
            watcher.Dispose();
            throw;
        }
    }

    [DataContract]
    sealed class PortableProfile
    {
        [DataMember(IsRequired = true)] public int Schema;
        [DataMember(IsRequired = true)] public int ReserveGb;
        [DataMember(IsRequired = true)] public int StartHour;
        [DataMember(IsRequired = true)] public int StartMinute;
        [DataMember(IsRequired = true)] public int WindowMinutes;
        [DataMember(IsRequired = true)] public int RestartAfterMinutes;
        [DataMember(IsRequired = true)] public int GraceMinutes;
        [DataMember(IsRequired = true)] public List<string> Exclusions;
    }
}

internal static class StoreJson
{
    const int MaxBytes = 64 * 1024 * 1024;

    static DataContractJsonSerializer Serializer<T>() => new(typeof(T),
        new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });

    internal static T Read<T>(string path, bool machine, int limit = MaxBytes) where T : class
    {
        if (machine) StoreDirectory.VerifyFile(path);
        else if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Il profilo deve essere un file ordinario.");
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (input.Length == 0 || input.Length > limit) throw new InvalidDataException("Dimensione del documento non valida.");
        return Serializer<T>().ReadObject(input) as T ?? throw new InvalidDataException("Documento vuoto.");
    }

    internal static void Write<T>(Stream output, T value, int limit = MaxBytes)
    {
        Serializer<T>().WriteObject(output, value);
        if (output.Length > limit) throw new InvalidDataException("Il documento supera la dimensione massima consentita.");
    }

    internal static void Commit(string path, Action<Stream> write) => Publish(path, write, true);
    internal static void ExportNew(string path, Action<Stream> write) => Publish(path, write, false);

    static void Publish(string path, Action<Stream> write, bool machine)
    {
        string target = Path.GetFullPath(path);
        string parent = Path.GetDirectoryName(target);
        StoreDirectory.CheckParents(new DirectoryInfo(parent));
        if (machine) StoreDirectory.VerifyDirectory(parent);
        if (Directory.Exists(target)) throw new IOException("Il percorso di destinazione indica una cartella.");
        string temporary = Path.Combine(parent, Guid.NewGuid().ToString("N") + ".tmp");
        var output = machine ? StoreDirectory.CreateFile(temporary) :
            new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        try
        {
            using (output)
            {
                write(output);
                output.Flush(true);
            }
            if (machine && File.Exists(target))
            {
                StoreDirectory.VerifyFile(target);
                File.Replace(temporary, target, null);
            }
            else File.Move(temporary, target);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }
}
