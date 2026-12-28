using FfbWheel.Setup;

namespace FfbWheel.Core.Tests;

public sealed class GameFilesTests : IDisposable
{
    private const string Name = "dinput8.dll";
    private readonly string _root = Directory.CreateTempSubdirectory("ffbwheel-test-").FullName;
    private readonly string _source;
    private readonly string _game;

    public GameFilesTests()
    {
        _source = Path.Combine(_root, "source.dll");
        _game = Directory.CreateDirectory(Path.Combine(_root, "game")).FullName;
        File.WriteAllText(_source, "ours");
    }

    private string Target => Path.Combine(_game, Name);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Restores_the_games_own_dll_even_after_installing_twice()
    {
        File.WriteAllText(Target, "theirs");

        GameFiles.Put(_source, _game, Name);
        GameFiles.Put(_source, _game, Name);
        Assert.Equal("ours", File.ReadAllText(Target));
        Assert.True(GameFiles.IsInstalled(_game, Name));

        GameFiles.RemoveAll(_game);
        Assert.Equal("theirs", File.ReadAllText(Target));
        Assert.Equal([Target], Directory.GetFiles(_game));
    }

    [Fact]
    public void Leaves_nothing_behind_if_the_game_had_no_such_dll()
    {
        GameFiles.Put(_source, _game, Name);
        GameFiles.RemoveAll(_game);
        Assert.Empty(Directory.GetFiles(_game));
    }

    [Fact]
    public void Changes_nothing_if_the_source_is_missing()
    {
        File.WriteAllText(Target, "theirs");
        Assert.Throws<FileNotFoundException>(() => GameFiles.Put(Path.Combine(_root, "missing.dll"), _game, Name));
        Assert.Equal("theirs", File.ReadAllText(Target));
        Assert.Equal([Target], Directory.GetFiles(_game));
    }

    [Fact]
    public void Notices_a_dll_from_an_older_version()
    {
        GameFiles.Put(_source, _game, Name);
        Assert.True(GameFiles.IsUpToDate(_game, [_source]));

        File.WriteAllText(_source, "newer");
        Assert.False(GameFiles.IsUpToDate(_game, [_source]));

        GameFiles.Put(_source, _game, Name);
        Assert.True(GameFiles.IsUpToDate(_game, [_source]));
    }

    /// <summary>
    /// Setups up to 0.3.3 read their own adapter in the game folder, took it for a sign that the game
    /// loads the SDK as a DLL, and never updated the adapter again.
    /// </summary>
    [Fact]
    public void Scan_ignores_our_own_dlls()
    {
        File.WriteAllText(Path.Combine(_game, "game.exe"), "xx LogiSteeringInitialize xx");
        File.WriteAllText(_source, "xx LogitechSteeringWheelEnginesWrapper.dll xx");
        GameFiles.Put(_source, _game, Name);

        var scan = Logi.GameScanner.Scan(_game);

        Assert.Empty(scan.LogitechDlls);
        Assert.True(scan.HasSdkFunctionNames);
        Assert.True(GameSetupPolicy.Choose(scan.LogitechDlls.Count > 0, scan, true).Adapter);
    }

    [Fact]
    public void Removes_dlls_that_are_no_longer_needed()
    {
        GameFiles.Put(_source, _game, Name);
        GameFiles.Put(_source, _game, "LogitechSteeringWheel.dll");

        GameFiles.RemoveAll(_game, Name);

        Assert.True(GameFiles.IsInstalled(_game, Name));
        Assert.False(File.Exists(Path.Combine(_game, "LogitechSteeringWheel.dll")));
    }

    /// <summary>Setup 0.2.0 could have moved the game's DLL away and then failed to copy its own.</summary>
    [Fact]
    public void Repairs_a_half_finished_installation()
    {
        File.WriteAllText(Target + GameFiles.BackupSuffix, "theirs");
        GameFiles.Put(_source, _game, Name);
        Assert.Equal("ours", File.ReadAllText(Target));
        GameFiles.RemoveAll(_game);
        Assert.Equal("theirs", File.ReadAllText(Target));
    }
}
