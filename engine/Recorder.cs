using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Kernel;
using Microsoft.Diagnostics.Tracing.Session;

namespace AppRecipes;

/// <summary>
/// Record what an installer does, the way Microsoft's MSIX Packaging Tool
/// does: we start the installer and record, through Windows' event tracing,
/// the files and registry values that it and every process it starts write
/// and delete. We also count the processes of the Windows Installer service
/// (msiexec.exe) that start during the recording, because an MSI installer
/// hands its work to that service, which is not a child of the installer.
/// Other programs on the PC are left out by their process.
///
/// Windows allows a kernel trace only with administrator rights. The
/// recording goes to recording.json in the output folder, and we draft a
/// recipe from it into the folder draft next to it.
/// </summary>
static class Recorder
{
    public static int Run(string output, string name, string installer, IReadOnlyList<string> arguments, Log log)
    {
        output = Path.GetFullPath(output);
        installer = Path.GetFullPath(installer);
        if (!File.Exists(installer)) throw new RecipeException($"The installer {installer} does not exist.");
        if (Directory.Exists(output) || File.Exists(output)) throw new RecipeException($"{output} already exists. The recording goes only into a new folder.");
        if (TraceEventSession.IsElevated() != true)
            throw new RecipeException("Recording an installer needs administrator rights, because Windows allows its event tracing only to administrators.");

        var written = new Dictionary<int, HashSet<string>>();
        var deleted = new Dictionary<int, HashSet<string>>();
        var setValues = new Dictionary<int, HashSet<(string Key, string Name)>>();
        var deletedValues = new Dictionary<int, HashSet<(string Key, string Name)>>();
        var renamed = new Dictionary<int, HashSet<string>>();
        var hardLinks = new Dictionary<int, HashSet<string>>();
        var createdKeys = new Dictionary<int, HashSet<(string Base, string Relative)>>();
        var deletedKeys = new Dictionary<int, HashSet<string>>();
        var openedKeys = new Dictionary<int, HashSet<(string Base, string Relative)>>();
        var gate = new object();
        var keyNames = new Dictionary<ulong, string>();
        // A key with a name in the event, or the handle until we know the name.
        static string Key(ulong handle, string? name) => string.IsNullOrEmpty(name) ? "#" + handle.ToString("x") : name!;
        // The processes of the recording that run now. We decide when a process
        // starts whether it belongs to the recording: the installer, a process
        // started by a running member, or msiexec.exe of the Windows Installer
        // service. Windows reuses process IDs, so we never decide this later.
        // A member that ended stays a member until Windows gives its ID to a
        // new process, because the Kernel-File events arrive later than the
        // kernel events.
        var members = new HashSet<int>();
        var ended = new HashSet<int>();
        var recordedProcesses = 0;
        var rootId = -1;
        void Add<T>(Dictionary<int, HashSet<T>> map, int process, T item)
        {
            lock (gate)
            {
                if (!members.Contains(process)) return;
                if (!map.TryGetValue(process, out var set)) map[process] = set = new HashSet<T>();
                set.Add(item);
            }
        }

        PlaceKernelTraceControl();
        using var session = new TraceEventSession(KernelTraceEventParser.KernelSessionName);
        session.EnableKernelProvider(
            // With the thread events, TraceEvent can tell which process each file event came from.
            KernelTraceEventParser.Keywords.Process | KernelTraceEventParser.Keywords.Thread | KernelTraceEventParser.Keywords.FileIOInit |
            KernelTraceEventParser.Keywords.FileIO | KernelTraceEventParser.Keywords.Registry);
        var kernel = session.Source.Kernel;
        kernel.ProcessStart += e =>
        {
            lock (gate)
            {
                if (e.ProcessID == rootId || members.Contains(e.ParentID)
                    || Path.GetFileName(e.ImageFileName ?? "").Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase))
                {
                    if (members.Add(e.ProcessID)) recordedProcesses++;
                    ended.Remove(e.ProcessID);
                }
                else members.Remove(e.ProcessID);
            }
        };
        kernel.ProcessStop += e => { lock (gate) if (members.Contains(e.ProcessID)) ended.Add(e.ProcessID); };
        kernel.FileIOWrite += e => { if (!string.IsNullOrEmpty(e.FileName)) Add(written, e.ProcessID, e.FileName); };
        kernel.FileIOCreate += e =>
        {
            // A file that the process creates or overwrites, even when it writes nothing into it.
            if (!string.IsNullOrEmpty(e.FileName) && e.CreateDisposition is CreateDisposition.CREATE_NEW or CreateDisposition.CREATE_ALWAYS
                    or CreateDisposition.TRUNCATE_EXISTING or CreateDisposition.SUPERSEDE)
                Add(written, e.ProcessID, e.FileName);
        };
        kernel.FileIODelete += e => { if (!string.IsNullOrEmpty(e.FileName)) Add(deleted, e.ProcessID, e.FileName); };
        // In a live recording, Windows gives the set and delete events only a
        // handle for the key. The key names come from the events for loading
        // a key and from the list of loaded keys at the end of the recording.
        kernel.RegistrySetValue += e => Add(setValues, e.ProcessID, (Key(e.KeyHandle, e.KeyName), e.ValueName ?? ""));
        kernel.RegistryDeleteValue += e => Add(deletedValues, e.ProcessID, (Key(e.KeyHandle, e.KeyName), e.ValueName ?? ""));
        // A create event has the name relative to the key in its handle. Opening
        // an existing key with RegCreateKeyEx gives the same event.
        kernel.RegistryCreate += e => { if (!string.IsNullOrEmpty(e.KeyName)) Add(createdKeys, e.ProcessID, (Key(e.KeyHandle, null), e.KeyName)); };
        kernel.RegistryDelete += e => Add(deletedKeys, e.ProcessID, Key(e.KeyHandle, e.KeyName));
        // Windows often names a deleted key only after the recording, when the
        // key leaves its cache. A key that a member opened and that is gone at
        // the end was deleted, so we keep the keys that members opened.
        kernel.RegistryOpen += e => { if (e.Status == 0 && !string.IsNullOrEmpty(e.KeyName)) Add(openedKeys, e.ProcessID, (Key(e.KeyHandle, null), e.KeyName)); };
        void Name(RegistryTraceData e) { if (!string.IsNullOrEmpty(e.KeyName)) lock (gate) keyNames[e.KeyHandle] = e.KeyName; }
        kernel.RegistryKCBCreate += Name;
        kernel.RegistryKCBRundownBegin += Name;
        kernel.RegistryKCBRundownEnd += Name;
        kernel.RegistryKCBDelete += Name;
        var reader = new Thread(() => session.Source.Process()) { IsBackground = true };
        reader.Start();

        // The kernel trace has the old name of a renamed file only. The new
        // name, and the name of a new hard link, come from the Kernel-File
        // provider: RenamePath (27) and SetLinkPath (28), with its keyword
        // KERNEL_FILE_KEYWORD_RENAME_SETLINK_PATH.
        using var fileSession = new TraceEventSession("AppRecipes-Recording-" + Process.GetCurrentProcess().Id);
        fileSession.EnableProvider("Microsoft-Windows-Kernel-File", TraceEventLevel.Verbose, 0x800);
        var fileEvents = new RegisteredTraceEventParser(fileSession.Source);
        fileEvents.All += e =>
        {
            if ((int)e.ID is not (27 or 28) || e.PayloadByName("FilePath") is not string path || path.Length == 0) return;
            Add((int)e.ID == 27 ? renamed : hardLinks, e.ProcessID, DevicePaths.ToDrivePath(path));
        };
        var fileReader = new Thread(() => fileSession.Source.Process()) { IsBackground = true };
        fileReader.Start();
        Thread.Sleep(1000);

        log.Info($"Recording {installer}");
        using var process = Process.Start(new ProcessStartInfo(installer, string.Join(" ", arguments.Select(Quote)))
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(installer)!,
        })!;
        lock (gate)
        {
            rootId = process.Id;
            if (members.Add(rootId)) recordedProcesses++;
        }

        // We stop when the installer and every process it started have ended.
        while (true)
        {
            Thread.Sleep(1000);
            lock (gate)
            {
                // A member whose stop event we missed counts as ended when it is gone.
                foreach (var id in members.Where(id => id != process.Id && !ended.Contains(id) && !Exists(id)).ToList()) ended.Add(id);
                if (process.HasExited && members.All(id => id == process.Id || ended.Contains(id))) break;
            }
        }
        // The Kernel-File events arrive about a second after the kernel events.
        Thread.Sleep(3000);
        session.Stop();
        fileSession.Stop();
        reader.Join(TimeSpan.FromSeconds(10));
        fileReader.Join(TimeSpan.FromSeconds(10));

        log.Info($"Recorded {recordedProcesses} processes: the installer, the processes it started, and those of the Windows Installer service");

        IEnumerable<T> Of<T>(Dictionary<int, HashSet<T>> map) => map.SelectMany(p => p.Value).Distinct();
        string KeyName(string key) =>
            key.StartsWith("#") && keyNames.TryGetValue(Convert.ToUInt64(key.Substring(1), 16), out var name) ? name : key;
        List<Dictionary<string, object>> Values(Dictionary<int, HashSet<(string Key, string Name)>> map) => Of(map)
            .Select(v => (Key: KeyName(v.Key), v.Name)).Distinct()
            .Select(v => new Dictionary<string, object> { ["key"] = v.Key, ["name"] = v.Name }).ToList();
        string CreatedKey((string Base, string Relative) key) =>
            key.Relative.StartsWith(@"\") ? key.Relative : KeyName(key.Base).TrimEnd('\\') + "\\" + key.Relative;

        List<string> DeletedKeys()
        {
            var names = Of(deletedKeys).Select(KeyName).ToList();
            if (names.Any(n => n.StartsWith("#")))
            {
                names.RemoveAll(n => n.StartsWith("#"));
                names.AddRange(Of(openedKeys).Concat(Of(createdKeys)).Select(CreatedKey).Where(k => !KeyExists(k)));
            }
            return names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        // A file moved into place counts as written. When a whole folder was
        // moved, every file in it counts.
        var writtenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Windows also logs an attempt to create a folder that exists, such as
        // each parent folder for mkdir, so a folder among the written paths is
        // not a change. Only a moved folder brings its files along.
        foreach (var path in Of(written).Concat(Of(renamed)).Concat(Of(hardLinks)))
        {
            if (File.Exists(path) && !NativeFiles.IsReparsePoint(path)) writtenFiles.Add(path);
        }
        foreach (var path in Of(renamed))
        {
            if (Directory.Exists(path) && !NativeFiles.IsReparsePoint(path)) writtenFiles.UnionWith(FilesIn(path));
        }
        // Junctions and symbolic links are created like files and folders, so
        // we find them among the written paths.
        var junctions = new List<Dictionary<string, object>>();
        var symbolicLinks = new List<string>();
        foreach (var path in Of(written).Concat(Of(renamed)).Distinct(StringComparer.OrdinalIgnoreCase).Where(p => (File.Exists(p) || Directory.Exists(p)) && NativeFiles.IsReparsePoint(p)))
        {
            var target = Directory.Exists(path) ? NativeFiles.ReadJunctionTarget(path) : null;
            if (target != null) junctions.Add(new Dictionary<string, object> { ["path"] = path, ["target"] = target });
            else symbolicLinks.Add(path);
        }

        var recording = new Dictionary<string, object>
        {
            ["installer"] = installer,
            ["files"] = new Dictionary<string, object>
            {
                ["written"] = writtenFiles.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList(),
                ["deleted"] = Of(deleted).Where(f => !writtenFiles.Contains(f)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList(),
                ["hardLinks"] = Of(hardLinks).Where(File.Exists).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList(),
                ["junctions"] = junctions,
                ["symbolicLinks"] = symbolicLinks,
            },
            ["registry"] = new Dictionary<string, object>
            {
                ["set"] = Values(setValues),
                ["deleted"] = Values(deletedValues),
                ["createdKeys"] = Of(createdKeys).Select(CreatedKey).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                ["deletedKeys"] = DeletedKeys(),
            },
            ["temporaryFolders"] = new List<string>
            {
                Path.GetTempPath(),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp"),
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                InstallRecord.StateDirectory,
            },
        };
        Directory.CreateDirectory(output);
        var recordingPath = Path.Combine(output, "recording.json");
        File.WriteAllText(recordingPath, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(recording), new UTF8Encoding(false));
        log.Change($"Recording: {recordingPath}");
        RecordingDraft.Run(recordingPath, Path.Combine(output, "draft"), name, log);
        return process.ExitCode;
    }

    /// <summary>
    /// Put KernelTraceControl.dll, which is embedded in this program, where
    /// TraceEvent loads it from to start a kernel trace: in amd64\ or x86\
    /// next to the TraceEvent library file. Costura writes that library file
    /// to a temporary folder (CreateTemporaryAssemblies in FodyWeavers.xml).
    /// </summary>
    static void PlaceKernelTraceControl()
    {
        var library = typeof(TraceEventSession).Assembly.Location;
        if (string.IsNullOrEmpty(library)) throw new InvalidOperationException("The TraceEvent library was loaded without a file.");
        var architecture = Environment.Is64BitProcess ? "amd64" : "x86";
        var target = Path.Combine(Path.GetDirectoryName(library)!, architecture, "KernelTraceControl.dll");
        if (File.Exists(target)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        using var resource = typeof(Recorder).Assembly.GetManifestResourceStream($"KernelTraceControl.{architecture}.dll")!;
        var partial = target + ".partial";
        using (var file = new FileStream(partial, FileMode.Create, FileAccess.Write)) resource.CopyTo(file);
        File.Move(partial, target);
    }

    /// <summary>The files under a folder, without following links.</summary>
    static IEnumerable<string> FilesIn(string folder)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
        {
            if (NativeFiles.IsReparsePoint(entry)) continue;
            if (Directory.Exists(entry)) { foreach (var file in FilesIn(entry)) yield return file; }
            else yield return entry;
        }
    }

    /// <summary>Whether a key, named the way Windows' event tracing names it, exists. Keys of other users count as existing.</summary>
    static bool KeyExists(string kernelName)
    {
        var name = RecordingDraft.RegistryName(kernelName);
        if (name == null || name.StartsWith("#")) return true;
        var (hive, subKey) = RegistryPaths.Split(name);
        using var root = Microsoft.Win32.RegistryKey.OpenBaseKey(hive, Microsoft.Win32.RegistryView.Registry64);
        using var key = root.OpenSubKey(subKey);
        return key != null;
    }

    static bool Exists(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return !process.HasExited;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    static string Quote(string argument) => argument.Contains(' ') && !argument.StartsWith("\"") ? $"\"{argument}\"" : argument;
}
