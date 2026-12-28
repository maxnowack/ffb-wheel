using FfbWheel.Config;
using FfbWheel.Input;
using FfbWheel.Logi;
using FfbWheel.Setup;

namespace FfbWheel.Core.Tests;

public class SetupTests
{
    private static readonly GameScanResult Nothing = new([]);
    private static readonly GameScanResult SdkBuiltIn =
        new([new GameFileReport("game.exe", [], [GameScanner.SdkFunctionMarker])]);

    [Theory]
    [InlineData("Need for Speed Payback", "NFS Payback")]
    [InlineData("Need for Speed™ Payback", "NFS Payback")]
    [InlineData("Need for Speed(TM) Heat", "NFS Heat")]
    [InlineData("Need for Speed Heat", "NFS Heat")]
    [InlineData("Need for Speed Unbound", null)]
    [InlineData("Heat", null)]
    public void Recognizes_the_games_to_set_up(string name, string? expected) =>
        Assert.Equal(expected, GameSetupPolicy.KnownGame(name));

    [Fact]
    public void Chooses_what_the_game_can_load()
    {
        Assert.Equal(new GameSetupChoice(true, false), GameSetupPolicy.Choose(true, Nothing, true));
        Assert.Equal(new GameSetupChoice(false, true), GameSetupPolicy.Choose(false, SdkBuiltIn, true));
        Assert.Equal(new GameSetupChoice(true, true), GameSetupPolicy.Choose(false, Nothing, null));
        Assert.Equal(new GameSetupChoice(false, true), GameSetupPolicy.Choose(true, Nothing, false));
    }

    [Fact]
    public void Notices_an_anti_cheat()
    {
        var folder = Directory.CreateTempSubdirectory("ffbwheel-test");
        try
        {
            Assert.False(GameSetupPolicy.HasAntiCheat(folder.FullName));
            File.WriteAllText(Path.Combine(folder.FullName, "EAAntiCheat.GameServiceLauncher.exe"), "");
            Assert.True(GameSetupPolicy.HasAntiCheat(folder.FullName));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Reads_old_steam_library_folders()
    {
        const string vdf = """
            "LibraryFolders" { "TimeNextStatsReport" "1600000000" "1" "D:\\SteamLibrary" }
            """;
        Assert.Equal([@"D:\SteamLibrary"], SteamLibraries.Parse(vdf));
    }

    [Fact]
    public void Ignores_app_sizes_in_the_library_list()
    {
        const string vdf = """
            "0" { "path" "E:\\Spiele" "apps" { "1262580" "32212254720" "1222680" "50000000000" } }
            """;
        Assert.Equal([@"E:\Spiele"], SteamLibraries.Parse(vdf));
    }

    [Theory]
    [InlineData(1262580, "NFS Payback")]
    [InlineData(1222680, "NFS Heat")]
    [InlineData(730, null)]
    public void Recognizes_steam_games_by_id_whatever_the_folder_is_called(int id, string? expected)
    {
        var acf = $$"""
            "AppState" { "appid" "{{id}}" "universe" "1" "name" "Anything" "installdir" "Some Folder" }
            """;
        Assert.Equal((id, "Some Folder"), SteamLibraries.ParseManifest(acf));
        Assert.Equal(expected, GameSetupPolicy.KnownSteamGame(id));
    }

    [Fact]
    public void Ignores_a_damaged_steam_manifest() => Assert.Null(SteamLibraries.ParseManifest("\"appid\" \"1262580\""));

    [Fact]
    public void Reads_steam_library_folders()
    {
        const string vdf = """
            "libraryfolders"
            {
                "0" { "path"  "C:\\Program Files (x86)\\Steam"  "label" "" }
                "1" { "path"  "D:\\Games" }
            }
            """;
        Assert.Equal([@"C:\Program Files (x86)\Steam", @"D:\Games"], SteamLibraries.Parse(vdf));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(270, 0)]
    [InlineData(276, -5000)]
    [InlineData(300, -10000)]
    [InlineData(-276, 5000)]
    [InlineData(-450, 10000)]
    public void End_stop_pushes_back_to_the_center_past_the_limit(double degrees, int force) =>
        Assert.Equal(force, SteeringRange.StopForce(degrees / 450, 900, 540));

    [Fact]
    public void No_end_stop_at_the_full_rotation() => Assert.Equal(0, SteeringRange.StopForce(1, 900, 900));

    [Fact]
    public void End_stop_goes_to_the_adapter_unless_the_bridge_carries_the_forces()
    {
        var memory = new ArraySharedMemory(new byte[LogiBridgeLayout.Size]);
        var session = new LogiBridgeSession(memory, () => [], _ => { }, () => 0);
        session.Initialize();

        Assert.True(session.TakeEndStop(-7000));
        Assert.Equal(-7000, memory.ReadInt32(LogiBridgeLayout.EndStopForceOffset));

        memory.WriteInt32(LogiBridgeLayout.GameHeartbeatOffset, 1);
        session.Poll();
        Assert.False(session.TakeEndStop(-7000));
        Assert.Equal(0, memory.ReadInt32(LogiBridgeLayout.EndStopForceOffset));
    }

    [Fact]
    public void Gamepad_steering_reaches_full_lock_after_270_of_900_degrees()
    {
        var input = new AppConfig().Input;
        double Pad(double degrees) =>
            SteeringRange.Scale(degrees / 450, input.WheelDegrees, input.GamepadSteeringDegrees);

        Assert.Equal(0, Pad(0));
        Assert.Equal(0.5, Pad(67.5), 3);
        Assert.Equal(1, Pad(135), 3);
        Assert.Equal(-1, Pad(-450), 3);
    }
}
