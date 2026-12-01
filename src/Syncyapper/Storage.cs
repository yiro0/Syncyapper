using Microsoft.Data.Sqlite;

namespace Syncyapper;

/// <summary>Where the database and logs live: outside the build folder, so cleaning or rebuilding never touches them.</summary>
public static class Storage
{
    /// <summary>A relative folder goes next to the project file, or next to the program when there's none.</summary>
    public static string FolderFor(string programFolder, string folder)
    {
        for (var dir = new DirectoryInfo(programFolder); dir is not null; dir = dir.Parent)
            if (dir.Exists && dir.EnumerateFiles("*.csproj").Any())
                return Path.Combine(dir.FullName, folder);
        return Path.Combine(programFolder, folder);
    }

    /// <summary>Brings the database from the old place. The old file is kept under another name. Returns whether anything moved.</summary>
    public static bool MoveDatabase(string oldPath, string newPath)
    {
        if (File.Exists(newPath) || !File.Exists(oldPath)) return false;

        var copy = newPath + ".copy";
        File.Delete(copy);
        using (var from = Open(oldPath))
        using (var to = Open(copy))
            from.BackupDatabase(to);

        var kept = oldPath + ".moved";
        File.Delete(kept);
        try
        {
            File.Move(oldPath, kept);
        }
        catch (IOException ex)
        {
            File.Delete(copy);
            throw new InvalidOperationException($"Can't move the database, something else is using {oldPath}. Is another copy of the bot running?", ex);
        }
        File.Move(copy, newPath);
        return true;
    }

    /// <summary>Brings the log files from the old place. Files that are in use stay there.</summary>
    public static void MoveLogs(string oldFolder, string newFolder)
    {
        if (!Directory.Exists(oldFolder)) return;
        Directory.CreateDirectory(newFolder);
        foreach (var file in Directory.EnumerateFiles(oldFolder, "*.log"))
        {
            var target = Path.Combine(newFolder, Path.GetFileName(file));
            try
            {
                if (!File.Exists(target)) File.Move(file, target);
            }
            catch (IOException)
            {
                continue;
            }
        }
    }

    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }
}
