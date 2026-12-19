using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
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
    sealed class ProcessStart
    {
        public int Id;
        public int Parent;
        public string Image = "";
    }

    public static int Run(string output, string name, string installer, IReadOnlyList<string> arguments, Log log)
    {
        output = Path.GetFullPath(output);
        installer = Path.GetFullPath(installer);
        if (!File.Exists(installer)) throw new RecipeException($"The installer {installer} does not exist.");
        if (Directory.Exists(output) || File.Exists(output)) throw new RecipeException($"{output} already exists. The recording goes only into a new folder.");
        if (TraceEventSession.IsElevated() != true)
            throw new RecipeException("Recording an installer needs administrator rights, because Windows allows its event tracing only to administrators.");

        var starts = new List<ProcessStart>();
        var written = new Dictionary<int, HashSet<string>>();
        var deleted = new Dictionary<int, HashSet<string>>();
        var setValues = new Dictionary<int, HashSet<(string Key, string Name)>>();
        var deletedValues = new Dictionary<int, HashSet<(string Key, string Name)>>();
        var gate = new object();
        var keyNames = new Dictionary<ulong, string>();
        // A key with a name in the event, or the handle until we know the name.
        static string Key(ulong handle, string? name) => string.IsNullOrEmpty(name) ? "#" + handle.ToString("x") : name!;
        void Add<T>(Dictionary<int, HashSet<T>> map, int process, T item)
        {
            lock (gate)
            {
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
        kernel.ProcessStart += e => { lock (gate) starts.Add(new ProcessStart { Id = e.ProcessID, Parent = e.ParentID, Image = e.ImageFileName ?? "" }); };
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
        void Name(RegistryTraceData e) { if (!string.IsNullOrEmpty(e.KeyName)) lock (gate) keyNames[e.KeyHandle] = e.KeyName; }
        kernel.RegistryKCBCreate += Name;
        kernel.RegistryKCBRundownBegin += Name;
        kernel.RegistryKCBRundownEnd += Name;
        var reader = new Thread(() => session.Source.Process()) { IsBackground = true };
        reader.Start();
        Thread.Sleep(1000);

        log.Info($"Recording {installer}");
        using var process = Process.Start(new ProcessStartInfo(installer, string.Join(" ", arguments.Select(Quote)))
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(installer)!,
        })!;
        var started = DateTime.Now;

        // We stop when the installer and every process it started have ended.
        while (true)
        {
            Thread.Sleep(1000);
            HashSet<int> tree;
            lock (gate) tree = Tree(process.Id, starts);
            if (tree.All(id => !IsRunning(id, started))) break;
        }
        Thread.Sleep(1000);
        session.Stop();
        reader.Join(TimeSpan.FromSeconds(10));

        HashSet<int> recorded;
        lock (gate) recorded = Tree(process.Id, starts);
        var windowsInstaller = starts.Where(s => Path.GetFileName(s.Image).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase)).Select(s => s.Id).ToList();
        recorded.UnionWith(windowsInstaller);
        log.Info($"Recorded {recorded.Count} processes: the installer, the processes it started, and {windowsInstaller.Count} of the Windows Installer service");

        IEnumerable<T> Of<T>(Dictionary<int, HashSet<T>> map) => map.Where(p => recorded.Contains(p.Key)).SelectMany(p => p.Value).Distinct();
        string KeyName(string key) =>
            key.StartsWith("#") && keyNames.TryGetValue(Convert.ToUInt64(key.Substring(1), 16), out var name) ? name : key;
        List<Dictionary<string, object>> Values(Dictionary<int, HashSet<(string Key, string Name)>> map) => Of(map)
            .Select(v => (Key: KeyName(v.Key), v.Name)).Distinct()
            .Select(v => new Dictionary<string, object> { ["key"] = v.Key, ["name"] = v.Name }).ToList();
        var recording = new Dictionary<string, object>
        {
            ["installer"] = installer,
            ["files"] = new Dictionary<string, object>
            {
                // Creating a folder also counts as a write, so we leave out the folders.
                ["written"] = Of(written).Where(f => !Directory.Exists(f)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList(),
                ["deleted"] = Of(deleted).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList(),
            },
            ["registry"] = new Dictionary<string, object>
            {
                ["set"] = Values(setValues),
                ["deleted"] = Values(deletedValues),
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

    /// <summary>The installer and every process that it, or one of its processes, started.</summary>
    static HashSet<int> Tree(int root, List<ProcessStart> starts)
    {
        var tree = new HashSet<int> { root };
        bool grew;
        do
        {
            grew = false;
            foreach (var start in starts)
                if (tree.Contains(start.Parent) && tree.Add(start.Id)) grew = true;
        } while (grew);
        return tree;
    }

    /// <summary>Whether a process of the recording still runs. A process ID that Windows gave to a later process counts as ended.</summary>
    static bool IsRunning(int id, DateTime recordingStarted)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return !process.HasExited && process.StartTime >= recordingStarted.AddSeconds(-5);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    static string Quote(string argument) => argument.Contains(' ') && !argument.StartsWith("\"") ? $"\"{argument}\"" : argument;
}
