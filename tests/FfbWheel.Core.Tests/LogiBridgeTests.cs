using System.Buffers.Binary;
using System.Text;
using FfbWheel.Config;
using FfbWheel.Ffb;
using FfbWheel.Input;
using FfbWheel.Logi;
using FfbWheel.Output;

namespace FfbWheel.Core.Tests;

public class LogiInputEncodingTests
{
    private static int Int(byte[] state, int offset) => BinaryPrimitives.ReadInt32LittleEndian(state.AsSpan(offset));

    [Fact]
    public void Encodes_like_a_G29_with_separate_pedals()
    {
        var state = new byte[LogiBridgeLayout.InputSize];
        LogiBridgeSession.Encode(
            new ControllerState { Steering = -1, Gas = 1, Brake = 0, Buttons = 0b10001, Hat = 2 },
            new AppConfig().Output.LogitechButtonMap,
            state);

        Assert.Equal(-32767, Int(state, LogiBridgeLayout.StateX));
        Assert.Equal(-32768, Int(state, LogiBridgeLayout.StateY));  // gas fully pressed
        Assert.Equal(32767, Int(state, LogiBridgeLayout.StateRz));  // brake released
        Assert.Equal(32767, Int(state, LogiBridgeLayout.StateSlider0)); // no clutch
        Assert.Equal(9000, Int(state, LogiBridgeLayout.StatePov0));
        Assert.Equal(-1, Int(state, LogiBridgeLayout.StatePov0 + 4));

        // Wheel button 4 (L1) → G29 left paddle (5), wheel button 0 (X/A) → Cross (0)
        Assert.Equal(0x80, state[LogiBridgeLayout.StateButtons + 5]);
        Assert.Equal(0x80, state[LogiBridgeLayout.StateButtons + 0]);
        Assert.Equal(0, state[LogiBridgeLayout.StateButtons + 4]);
    }
}

public class LogiForceTranslatorTests
{
    private readonly List<FfbCommand> _sent = [];
    private readonly LogiForceTranslator _translator;

    public LogiForceTranslatorTests() => _translator = new LogiForceTranslator(_sent.Add);

    [Fact]
    public void Spring_is_created_updated_and_freed()
    {
        _translator.Apply(new LogiForceState { SpringActive = true, SpringOffset = 10, SpringSaturation = 80, SpringCoefficient = 50 });
        Assert.Equal(
        [
            new FfbCreateEffect(200, FfbEffectType.Spring),
            new FfbSetCondition(200, false, 1000, 5000, 5000, 8000, 8000, 0),
            new FfbSetEffect(200, FfbEffectType.Spring, null, 0, 255, 1),
            new FfbOperate(200, FfbEffectOperation.Start, 1),
        ], _sent);

        _sent.Clear();
        _translator.Apply(new LogiForceState { SpringActive = true, SpringOffset = 10, SpringSaturation = 80, SpringCoefficient = 50 });
        Assert.Empty(_sent); // nothing changed

        _translator.Apply(new LogiForceState { SpringActive = true, SpringOffset = 10, SpringSaturation = 80, SpringCoefficient = 70 });
        Assert.Equal([new FfbSetCondition(200, false, 1000, 7000, 7000, 8000, 8000, 0)], _sent);

        _sent.Clear();
        _translator.Apply(LogiForceState.Idle);
        Assert.Equal([new FfbFreeEffect(200)], _sent);
    }

    [Fact]
    public void Airborne_mutes_spring_and_slippery_road_weakens_it()
    {
        var spring = new LogiForceState { SpringActive = true, SpringSaturation = 100, SpringCoefficient = 100 };
        _translator.Apply(spring with { Airborne = true });
        Assert.Empty(_sent);

        _translator.Apply(spring with { SlipperyRoadActive = true, SlipperyRoadMagnitude = 75 });
        Assert.Contains(new FfbSetCondition(200, false, 0, 2500, 2500, 10000, 10000, 0), _sent);
    }

    [Fact]
    public void Gains_from_the_game_scale_forces()
    {
        _translator.Apply(new LogiForceState { ConstantActive = true, ConstantMagnitude = -80, OverallGain = 50 });
        Assert.Contains(new FfbSetConstant(201, 4000), _sent);
    }

    /// <summary>A game that centers the wheel sends a positive force while it is turned right.</summary>
    [Fact]
    public void Positive_constant_force_pushes_left()
    {
        _translator.Apply(new LogiForceState { ConstantActive = true, ConstantMagnitude = 30 });
        Assert.Contains(new FfbSetConstant(201, -3000), _sent);
    }

    [Fact]
    public void Collisions_play_once_per_call()
    {
        _translator.Apply(new LogiForceState { SideCollisionCount = 3 }); // already counted before: no replay
        Assert.Empty(_sent);

        _translator.Apply(new LogiForceState { SideCollisionCount = 4, SideCollisionMagnitude = 60 });
        Assert.Equal(
        [
            new FfbCreateEffect(207, FfbEffectType.Constant),
            new FfbSetConstant(207, -6000),
            new FfbSetEffect(207, FfbEffectType.Constant, LogiForceTranslator.CollisionDurationMs, 0, 255, 1),
            new FfbOperate(207, FfbEffectOperation.Start, 1),
        ], _sent);

        _sent.Clear();
        _translator.Apply(new LogiForceState { SideCollisionCount = 5, SideCollisionMagnitude = -30 });
        Assert.Equal(new FfbSetConstant(207, 3000), _sent[0]);
        Assert.DoesNotContain(_sent, c => c is FfbCreateEffect);
    }

    [Fact]
    public void Surface_and_road_effects_become_periodic_effects()
    {
        _translator.Apply(new LogiForceState
        {
            SurfaceActive = true, SurfaceType = 1, SurfaceMagnitude = 40, SurfacePeriodMs = 80,
            DirtRoadActive = true, DirtRoadMagnitude = 20,
        });
        Assert.Contains(new FfbCreateEffect(205, FfbEffectType.Square), _sent);
        Assert.Contains(new FfbSetPeriodic(205, 4000, 0, 0, 80), _sent);
        Assert.Contains(new FfbCreateEffect(203, FfbEffectType.Sine), _sent);
    }

    [Fact]
    public void Disabled_force_feedback_stops_everything()
    {
        _translator.Apply(new LogiForceState { DamperActive = true, DamperCoefficient = 50 });
        _sent.Clear();
        _translator.Apply(new LogiForceState { DamperActive = true, DamperCoefficient = 50, ForceEnabled = false });
        Assert.Equal([new FfbFreeEffect(202)], _sent);
    }
}

public class LogiBridgeSessionTests
{
    private readonly ArraySharedMemory _memory = new(new byte[LogiBridgeLayout.Size]);
    private readonly List<FfbCommand> _sent = [];
    private long _now = 1000;

    private LogiBridgeSession NewSession()
    {
        var session = new LogiBridgeSession(_memory, () => new AppConfig().Output.LogitechButtonMap, _sent.Add, () => _now);
        session.Initialize();
        return session;
    }

    /// <summary>Writes forces the way the game DLL does (sequence odd while writing).</summary>
    private void GameWrites(params (LogiForceField Field, int Value)[] values)
    {
        var sequence = _memory.ReadInt32(LogiBridgeLayout.ForceOffset) + 1;
        _memory.WriteInt32(LogiBridgeLayout.ForceOffset, sequence);
        _memory.WriteInt32(LogiBridgeLayout.ForceOffset + (int)LogiForceField.ForceEnabled * 4, 1);
        foreach (var (field, value) in values)
        {
            _memory.WriteInt32(LogiBridgeLayout.ForceOffset + (int)field * 4, value);
        }

        _memory.WriteInt32(LogiBridgeLayout.ForceOffset, sequence + 1);
    }

    private void GameUpdates() =>
        _memory.WriteInt32(LogiBridgeLayout.GameHeartbeatOffset, _memory.ReadInt32(LogiBridgeLayout.GameHeartbeatOffset) + 1);

    [Fact]
    public void Publishes_header_and_input()
    {
        var session = NewSession();
        session.WriteInput(new ControllerState { Steering = 1 });
        session.Poll();

        Assert.Equal(LogiBridgeLayout.Magic, _memory.ReadInt32(LogiBridgeLayout.MagicOffset));
        Assert.Equal(1, _memory.ReadInt32(LogiBridgeLayout.WheelConnectedOffset));
        Assert.Equal(1, _memory.ReadInt32(LogiBridgeLayout.ToolHeartbeatOffset));
        Assert.Equal(0, _memory.ReadInt32(LogiBridgeLayout.InputSequenceOffset) & 1);
        Assert.Equal(32767, _memory.ReadInt32(LogiBridgeLayout.InputOffset + LogiBridgeLayout.StateX));
    }

    [Fact]
    public void Follows_the_game_and_cleans_up_when_it_quits()
    {
        var session = NewSession();
        var changes = new List<bool>();
        session.GameActiveChanged += changes.Add;

        GameWrites((LogiForceField.SpringActive, 1), (LogiForceField.SpringCoefficient, 40), (LogiForceField.SpringSaturation, 100));
        session.Poll();
        Assert.Empty(_sent); // no game running yet

        GameUpdates();
        session.Poll();
        Assert.True(session.GameActive);
        Assert.Contains(new FfbCreateEffect(200, FfbEffectType.Spring), _sent);

        _sent.Clear();
        session.Poll(); // same sequence: nothing new
        Assert.Empty(_sent);

        _now += LogiBridgeSession.GameTimeoutMs + 1; // game crashed or quit
        session.Poll();
        Assert.False(session.GameActive);
        Assert.Equal([new FfbFreeEffect(200)], _sent);
        Assert.Equal([true, false], changes);

        _sent.Clear();
        GameUpdates(); // game back: forces are applied again
        session.Poll();
        Assert.Contains(new FfbCreateEffect(200, FfbEffectType.Spring), _sent);
    }

    [Fact]
    public void Ignores_a_half_written_force_block()
    {
        var session = NewSession();
        GameUpdates();
        _memory.WriteInt32(LogiBridgeLayout.ForceOffset, 7); // odd: game is writing
        _memory.WriteInt32(LogiBridgeLayout.ForceOffset + (int)LogiForceField.ConstantActive * 4, 1);
        session.Poll();
        Assert.Empty(_sent);
    }

    [Fact]
    public void Shutdown_tells_the_game_the_wheel_is_gone()
    {
        var session = NewSession();
        session.Shutdown();
        Assert.Equal(0, _memory.ReadInt32(LogiBridgeLayout.WheelConnectedOffset));
    }

    /// <summary>Game → bridge → WheelService → force reports on the (simulated) wheel.</summary>
    [Fact]
    public void Soft_stop_of_the_game_reaches_the_wheel()
    {
        var wheel = new WheelServiceTests.SimulatedWheel();
        var bridge = new BridgeController(_memory, () => _now);
        using var service = new WheelService(new AppConfig(), _ => wheel, [bridge]);
        service.Start();
        WheelServiceTests.WaitUntil(() => service.State == WheelConnectionState.Connected, "connect");

        GameWrites((LogiForceField.SoftstopActive, 1), (LogiForceField.SoftstopRange, 50));
        GameUpdates();
        bridge.Poll();

        // Condition with full spring strength, then start on the block the wheel handed out.
        WheelServiceTests.WaitUntil(() => wheel.Written.Contains("030100000010271027102710278813"), "condition");
        WheelServiceTests.WaitUntil(() => wheel.Written.Contains("0A010101"), "play");
    }

    private sealed class BridgeController(ILogiSharedMemory memory, Func<long> clock) : IVirtualController
    {
        private LogiBridgeSession? _session;

        public string Name => "Logitech-SDK-Brücke (Test)";

        public event Action<FfbCommand>? ForceFeedback;

        public event Action<byte, byte>? Rumble { add { } remove { } }

        public void Connect()
        {
            _session = new LogiBridgeSession(memory, () => [], c => ForceFeedback?.Invoke(c), clock);
            _session.Initialize();
        }

        public void Poll() => _session!.Poll();

        public void Update(ControllerState state) => _session?.WriteInput(state);

        public void Dispose() => _session?.Shutdown();
    }
}

public class GameScannerTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ffbwheel-scan").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Reads_the_import_table_of_a_real_dll()
    {
        var dll = Path.Combine(AppContext.BaseDirectory, "../../../Fixtures/tiny-x64.dll");
        Assert.Contains("KERNEL32.dll", GameScanner.ReadImports(dll), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Finds_a_runtime_loaded_logitech_dll()
    {
        // A game that loads the SDK by name (UTF-16 string, like LoadLibraryW).
        File.WriteAllBytes(Path.Combine(_folder, "Game.exe"),
            [.. "MZ junk "u8, .. Encoding.Unicode.GetBytes("LogitechSteeringWheelEnginesWrapper.dll"), .. "\0\0"u8]);

        var result = GameScanner.Scan(_folder);
        Assert.Equal(["LogitechSteeringWheelEnginesWrapper.dll"], result.LogitechDlls);
    }

    [Fact]
    public void Detects_a_built_in_sdk()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "bin"));
        File.WriteAllText(Path.Combine(_folder, "bin", "Game.exe"), "....logisteeringinitialize....DINPUT8.dll");

        var result = GameScanner.Scan(_folder);
        Assert.Empty(result.LogitechDlls);
        Assert.True(result.HasSdkFunctionNames);
        Assert.True(result.UsesDirectInput);
    }
}

public class DirectInputAdapterTests
{
    private readonly ArraySharedMemory _memory = new(new byte[LogiBridgeLayout.Size]);
    private readonly List<FfbCommand> _sent = [];
    private long _now = 1000;

    private LogiBridgeSession NewSession()
    {
        var session = new LogiBridgeSession(_memory, () => [], _sent.Add, () => _now);
        session.Initialize();
        return session;
    }

    private void AdapterReads(int processId = 4242)
    {
        _memory.WriteInt32(LogiBridgeLayout.ProxyProcessIdOffset, processId);
        _memory.WriteInt32(LogiBridgeLayout.ProxyHeartbeatOffset,
            _memory.ReadInt32(LogiBridgeLayout.ProxyHeartbeatOffset) + 1);
    }

    [Fact]
    public void Notices_a_game_reading_through_the_adapter_and_when_it_stops()
    {
        var session = NewSession();
        var changes = new List<bool>();
        session.ProxyActiveChanged += changes.Add;

        session.Poll();
        Assert.False(session.ProxyActive);

        AdapterReads();
        session.Poll();
        Assert.True(session.ProxyActive);
        Assert.Equal(4242, session.ProxyProcessId);

        _now += LogiBridgeSession.GameTimeoutMs + 1;
        session.Poll();
        Assert.False(session.ProxyActive);
        Assert.Null(session.ProxyProcessId);
        Assert.Equal([true, false], changes);
    }

    [Fact]
    public void Adapter_does_not_count_as_a_logitech_sdk_game()
    {
        // Forces through the adapter go to the wheel directly; the SDK force block must stay untouched.
        var session = NewSession();
        AdapterReads();
        session.Poll();

        Assert.True(session.ProxyActive);
        Assert.False(session.GameActive);
        Assert.Empty(_sent);
    }

    [Fact]
    public void Counters_left_from_an_earlier_run_are_no_sign_of_life()
    {
        _memory.WriteInt32(LogiBridgeLayout.ProxyHeartbeatOffset, 77);
        _memory.WriteInt32(LogiBridgeLayout.GameHeartbeatOffset, 55);
        var session = NewSession();
        session.Poll();

        Assert.False(session.ProxyActive);
        Assert.False(session.GameActive);
    }

    [Fact]
    public void C_header_and_csharp_layout_agree()
    {
        var header = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "../../../../../native/logi-bridge/logi_bridge_layout.h"));
        var defines = System.Text.RegularExpressions.Regex.Matches(header, @"#define LB_(\w+) (0x[0-9A-Fa-f]+|\d+)")
            .ToDictionary(m => m.Groups[1].Value, m => Convert.ToInt32(m.Groups[2].Value, m.Groups[2].Value.StartsWith("0x") ? 16 : 10));

        Assert.Equal(LogiBridgeLayout.Size, defines["SIZE"]);
        Assert.Equal(LogiBridgeLayout.Magic, defines["MAGIC"]);
        Assert.Equal(LogiBridgeLayout.Version, defines["VERSION"]);
        Assert.Equal(LogiBridgeLayout.ToolHeartbeatOffset, defines["TOOL_HEARTBEAT_OFFSET"]);
        Assert.Equal(LogiBridgeLayout.WheelConnectedOffset, defines["WHEEL_CONNECTED_OFFSET"]);
        Assert.Equal(LogiBridgeLayout.GameHeartbeatOffset, defines["GAME_HEARTBEAT_OFFSET"]);
        Assert.Equal(LogiBridgeLayout.GameProcessIdOffset, defines["GAME_PID_OFFSET"]);
        Assert.Equal(LogiBridgeLayout.InputSequenceOffset, defines["INPUT_SEQUENCE_OFFSET"]);
        Assert.Equal(LogiBridgeLayout.ProxyHeartbeatOffset, defines["PROXY_HEARTBEAT_OFFSET"]);
        Assert.Equal(LogiBridgeLayout.ProxyProcessIdOffset, defines["PROXY_PID_OFFSET"]);
        Assert.Equal(LogiBridgeLayout.InputOffset, defines["INPUT_OFFSET"]);
        Assert.Equal(LogiBridgeLayout.InputSize, defines["INPUT_SIZE"]);
        Assert.Equal(LogiBridgeLayout.ForceOffset, defines["FORCE_OFFSET"]);
        Assert.Equal(LogiBridgeLayout.ForceFieldCount, defines["FORCE_FIELDS"]);
    }
}

public class ProgramBitnessTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ffbwheel-bits").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Program(ushort machine)
    {
        var bytes = new byte[0x100];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(0x3C), 0x80);
        "PE\0\0"u8.CopyTo(bytes.AsSpan(0x80));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x84), machine);
        var path = Path.Combine(_folder, $"game-{machine:x}.exe");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void Tells_64_from_32_bit_programs()
    {
        Assert.True(GameScanner.Is64Bit(Program(0x8664)));
        Assert.True(GameScanner.Is64Bit(Program(0xAA64)));
        Assert.False(GameScanner.Is64Bit(Program(0x014C)));
        Assert.Null(GameScanner.Is64Bit(Program(0x1234)));
    }

    [Fact]
    public void Reads_a_real_64_bit_dll()
    {
        var dll = Path.Combine(AppContext.BaseDirectory, "../../../Fixtures/tiny-x64.dll");
        Assert.True(GameScanner.Is64Bit(dll));
    }

    [Fact]
    public void Other_files_are_not_programs()
    {
        var text = Path.Combine(_folder, "readme.exe");
        File.WriteAllText(text, "not a program");
        Assert.Null(GameScanner.Is64Bit(text));
        Assert.Null(GameScanner.Is64Bit(Path.Combine(_folder, "missing.exe")));
    }
}
