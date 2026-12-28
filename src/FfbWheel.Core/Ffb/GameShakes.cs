using FfbWheel.Logi;

namespace FfbWheel.Ffb;

/// <summary>
/// Plays vibrations and collisions of a game as part of the steering force. As effects of the wheel they
/// need memory that it does not always have, and it plays weak ones far too strongly: a light touch of
/// the guardrail became a blow that blocked the wheel.
/// </summary>
public sealed class GameShakes
{
    private const double ShortestPeriodMs = 24; // the wheel gets a new force every 4 ms
    private const double CrashPeriodMs = 50, CrashFadeMs = 60, CrashMs = 300;
    private const double Most = 0.5;

    private sealed class Shake
    {
        public double Size, PeriodMs = 50, StartMs = double.NaN;
        public bool Playing;
    }

    private readonly Dictionary<int, Shake> _shakes = [];

    /// <summary>When the last collision happened.</summary>
    public double CrashedMs { get; private set; } = double.NegativeInfinity;

    private static bool IsCrash(int id) => id is LogiForceTranslator.SideCollisionId or LogiForceTranslator.FrontalCollisionId;

    /// <summary>Takes commands for vibrations and collisions; false for anything else.</summary>
    public bool Handle(FfbCommand command, double nowMs)
    {
        switch (command)
        {
            case FfbCreateEffect c when Takes(c.EffectId):
                _shakes[c.EffectId] = new Shake();
                return true;
            case FfbSetPeriodic c when Takes(c.EffectId):
                var shake = Get(c.EffectId);
                shake.Size = c.Magnitude / 10000.0;
                shake.PeriodMs = Math.Max(c.PeriodMs, ShortestPeriodMs);
                return true;
            case FfbSetConstant c when Takes(c.EffectId):
                Get(c.EffectId).Size = c.Magnitude / 10000.0;
                return true;
            case FfbOperate c when Takes(c.EffectId):
                var started = Get(c.EffectId);
                started.Playing = c.Operation != FfbEffectOperation.Stop;
                started.StartMs = nowMs;
                if (started.Playing && IsCrash(c.EffectId))
                {
                    CrashedMs = nowMs;
                }

                return true;
            case FfbSetEffect c when Takes(c.EffectId):
                return true;
            case FfbFreeEffect c when Takes(c.EffectId):
                _shakes.Remove(c.EffectId);
                return true;
            default:
                return false;
        }
    }

    public double Force(double nowMs)
    {
        double sum = 0;
        foreach (var (id, s) in _shakes)
        {
            var age = nowMs - s.StartMs;
            if (!s.Playing || s.Size == 0 || (IsCrash(id) && age > CrashMs))
            {
                continue;
            }

            sum += IsCrash(id)
                // A thud that ends by itself: noticeable even when light, never a blow.
                ? Math.Sign(s.Size) * (0.25 + 0.45 * Math.Min(Math.Abs(s.Size), 1))
                    * Math.Sin(2 * Math.PI * age / CrashPeriodMs) * Math.Exp(-age / CrashFadeMs)
                : s.Size * Math.Sin(2 * Math.PI * age / s.PeriodMs);
        }

        return Math.Clamp(sum, -Most, Most);
    }

    public void Reset() => _shakes.Clear();

    private static bool Takes(int id) =>
        id >= LogiForceTranslator.FirstEffectId
        && id is not (LogiForceTranslator.SpringId or LogiForceTranslator.ConstantId or LogiForceTranslator.DamperId
            or LogiForceTranslator.SoftstopId);

    private Shake Get(int id) => _shakes.TryGetValue(id, out var s) ? s : _shakes[id] = new Shake();
}
