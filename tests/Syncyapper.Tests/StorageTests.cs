using Microsoft.Data.Sqlite;

namespace Syncyapper.Tests;

public sealed class StorageTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("syncy").FullName;

    private string Dir(params string[] parts) => Directory.CreateDirectory(Path.Combine([_root, .. parts])).FullName;
    private string In(string file) => Path.Combine(_root, file);

    private static SqliteConnection Open(string path)
    {
        var c = new SqliteConnection($"Data Source={path};Pooling=False");
        c.Open();
        return c;
    }

    private static void Run(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static string Value(string path)
    {
        using var c = Open(path);
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT v FROM t";
        return (string)cmd.ExecuteScalar()!;
    }

    private static void Create(string path, string value)
    {
        using var c = Open(path);
        Run(c, $"PRAGMA journal_mode=WAL; CREATE TABLE t(v TEXT); INSERT INTO t VALUES ('{value}')");
    }

    [Fact]
    public void Folder_is_next_to_the_project_not_inside_the_build()
    {
        var build = Dir("proj", "bin", "Debug", "net10.0");
        File.WriteAllText(Path.Combine(Dir("proj"), "Bot.csproj"), "");

        Assert.Equal(Path.Combine(_root, "proj", "storage"), Storage.FolderFor(build, "storage"));
    }

    [Fact]
    public void Published_bot_keeps_it_next_to_itself()
    {
        var app = Dir("app");
        Assert.Equal(Path.Combine(app, "storage"), Storage.FolderFor(app, "storage"));
    }

    [Fact]
    public void Full_path_is_used_as_is() => Assert.Equal(_root, Storage.FolderFor(Dir("app"), _root));

    [Fact]
    public void Database_is_carried_over_and_the_old_file_kept()
    {
        Create(In("old.db"), "data");

        Assert.True(Storage.MoveDatabase(In("old.db"), In("new.db")));

        Assert.Equal("data", Value(In("new.db")));
        Assert.False(File.Exists(In("old.db")));
        Assert.Equal("data", Value(In("old.db.moved")));
        Assert.False(Storage.MoveDatabase(In("old.db"), In("new.db")));
    }

    [Fact]
    public void Existing_database_is_never_replaced()
    {
        Create(In("old.db"), "older");
        Create(In("new.db"), "current");

        Assert.False(Storage.MoveDatabase(In("old.db"), In("new.db")));

        Assert.Equal("current", Value(In("new.db")));
        Assert.True(File.Exists(In("old.db")));
    }

    [Fact]
    public void Changes_not_yet_merged_into_the_main_file_are_carried_over()
    {
        Create(In("live.db"), "before");
        using (var c = Open(In("live.db")))
        {
            Run(c, "UPDATE t SET v = 'after'");
            foreach (var end in new[] { "", "-wal", "-shm" })
            {
                using var from = new FileStream(In("live.db" + end), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var to = File.Create(In("old.db" + end));
                if (end != "-shm") from.CopyTo(to);
            }
        }

        Storage.MoveDatabase(In("old.db"), In("new.db"));

        Assert.Equal("after", Value(In("new.db")));
    }

    [Fact]
    public void Database_in_use_by_another_bot_is_left_alone()
    {
        if (!OperatingSystem.IsWindows()) return;
        Create(In("old.db"), "data");
        using var other = Open(In("old.db"));
        Run(other, "SELECT 1; BEGIN; SELECT * FROM t");

        Assert.Throws<InvalidOperationException>(() => Storage.MoveDatabase(In("old.db"), In("new.db")));

        Assert.False(File.Exists(In("new.db")));
        Assert.True(File.Exists(In("old.db")));
    }

    [Fact]
    public void Logs_are_carried_over_without_replacing_newer_ones()
    {
        File.WriteAllText(Path.Combine(Dir("old"), "a.log"), "old a");
        File.WriteAllText(Path.Combine(Dir("old"), "b.log"), "old b");
        File.WriteAllText(Path.Combine(Dir("new"), "b.log"), "new b");

        Storage.MoveLogs(Dir("old"), Dir("new"));

        Assert.Equal("old a", File.ReadAllText(Path.Combine(_root, "new", "a.log")));
        Assert.Equal("new b", File.ReadAllText(Path.Combine(_root, "new", "b.log")));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
