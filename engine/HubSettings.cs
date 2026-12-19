using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace AppRecipes;

/// <summary>When and where the hub last backed up the saves of one app.</summary>
sealed class LastBackup
{
    public string Time { get; set; } = "";
    public string Folder { get; set; } = "";
}

/// <summary>
/// What the hub remembers between starts, in hub.json in the data folder:
/// the folder that the person chose for backups, and the last backup of
/// each app, by the file name of its install record.
/// </summary>
sealed class HubSettings
{
    public string? BackupFolder { get; set; }
    public Dictionary<string, LastBackup> LastBackups { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    static string FilePath => Path.Combine(InstallRecord.StateDirectory, "hub.json");

    public static HubSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new HubSettings();
            var settings = new JavaScriptSerializer().Deserialize<HubSettings>(File.ReadAllText(FilePath)) ?? new HubSettings();
            settings.LastBackups = new Dictionary<string, LastBackup>(settings.LastBackups ?? new(), StringComparer.OrdinalIgnoreCase);
            return settings;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException)
        {
            return new HubSettings();
        }
    }

    /// <summary>Write the settings to a new file and then replace the old one, so a crash never leaves half a file.</summary>
    public void Save()
    {
        Directory.CreateDirectory(InstallRecord.StateDirectory);
        var temporary = FilePath + ".new";
        File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(this), new UTF8Encoding(false));
        if (File.Exists(FilePath)) File.Replace(temporary, FilePath, null);
        else File.Move(temporary, FilePath);
    }

    /// <summary>The last backup of an app, or of one of its parts.</summary>
    public LastBackup? LastBackupOf(InstalledApp app, string? partId = null) =>
        LastBackups.TryGetValue(Key(app, partId), out var last) ? last : null;

    public void RememberBackup(InstalledApp app, string folder, string? partId = null)
    {
        LastBackups[Key(app, partId)] = new LastBackup { Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm"), Folder = folder };
    }

    static string Key(InstalledApp app, string? partId) => Path.GetFileName(app.RecordPath) + (partId == null ? "" : "#" + partId);
}
