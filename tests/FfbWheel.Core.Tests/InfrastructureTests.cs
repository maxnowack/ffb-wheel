using FfbWheel.Config;
using FfbWheel.Input;

namespace FfbWheel.Core.Tests;

public class ConfigStoreTests
{
    [Fact]
    public void Round_trips_through_json()
    {
        var config = new AppConfig
        {
            Input = new InputSettings { PedalMode = PedalMode.Combined, ButtonMap = [1, 0] },
            Output = new OutputSettings { Mode = OutputMode.Xbox360, RegisterAsWheel = false },
            ForceFeedback = new Ffb.FfbSettings { Strength = 0.5, InvertForces = true },
        };

        var json = ConfigStore.Serialize(config);
        var loaded = ConfigStore.Deserialize(json)!;

        Assert.Contains("\"Combined\"", json);
        Assert.Equal(PedalMode.Combined, loaded.Input.PedalMode);
        Assert.Equal([1, 0], loaded.Input.ButtonMap);
        Assert.Equal(OutputMode.Xbox360, loaded.Output.Mode);
        Assert.False(loaded.Output.RegisterAsWheel);
        Assert.Equal(0.5, loaded.ForceFeedback.Strength);
        Assert.True(loaded.ForceFeedback.InvertForces);
    }

    [Fact]
    public void Broken_file_falls_back_to_defaults()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ffbwheel-{Guid.NewGuid()}.json");
        File.WriteAllText(path, "{ not json");
        try
        {
            var config = new ConfigStore(path).Load();
            Assert.Equal(OutputMode.Native, config.Output.Mode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Save_then_load()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ffbwheel-{Guid.NewGuid()}", "config.json");
        try
        {
            var store = new ConfigStore(path);
            store.Save(new AppConfig { StartWithWindows = true });
            Assert.True(store.Load().StartWithWindows);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }
}
