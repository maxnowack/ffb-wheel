using FfbWheel.Ffb;

namespace FfbWheel.Core.Tests;

/// <summary>
/// A car whose tires push back on the steering, a game that reports this force late and in steps, and
/// a wheel with a motor. The numbers are typical values, not measured in a game or on the real wheel.
/// </summary>
internal static class SimulatedCar
{
    /// <param name="Error">Difference to the force of a game without delay and steps, 0 .. 1.</param>
    /// <param name="Roughness">Average change of the force per millisecond, times 1000.</param>
    /// <param name="Swing">Largest angle of the released wheel at the end.</param>
    public sealed record Result(double Error, double Roughness, double Swing, double DelayFound);

    public static Result Drive(
        Func<double, double, double, double> force, bool handsOn, double gameStepMs = 33, double delayMs = 60,
        double speed = 35, Func<double>? delayFound = null, Action<double, double>? moved = null, double turn = 1,
        bool dropouts = false)
    {
        const double mass = 1450, inertia = 2300, front = 1.2, rear = 1.4, grip = 9.5, ratio = 14;
        double side = 0, yaw = 0, degrees = handsOn ? 0 : 60, wheelSpeed = 0;
        double sent = 0, nextGame = 0, last = 0, error = 0, rough = 0, swing = 0;
        var count = 0;
        var random = new Random(5);
        double nextDrop = 700, dropEnd = 0;
        var late = new Queue<double>();
        var pending = new Queue<(double Due, double Force)>();
        const double dt = 0.001;

        // Grip rises with the slip angle, peaks and falls off a little.
        double Tire(double slip) => Math.Sin(1.4 * Math.Atan(9 * slip)) * grip * mass / 2;

        for (var t = 0.0; t < 16000; t++)
        {
            var road = degrees / ratio * Math.PI / 180;
            var frontSlip = road - Math.Atan2(side + front * yaw, speed);
            var rearSlip = -Math.Atan2(side - rear * yaw, speed);
            var frontForce = Tire(frontSlip);
            var rearForce = Tire(rearSlip);
            side += ((frontForce + rearForce) / mass - speed * yaw) * dt;
            yaw += (front * frontForce - rear * rearForce) / inertia * dt;

            // The lever shrinks as the tire starts to slide: the steering gets light before the car does.
            var trail = Math.Max(1 - Math.Abs(frontSlip) / 0.25, 0.1);
            var ideal = Math.Clamp(-frontForce / (grip * mass / 2) * trail * 1.4, -1, 1);
            if (t >= nextGame)
            {
                nextGame += gameStepMs;
                pending.Enqueue((t + delayMs - gameStepMs / 2, Math.Round(ideal, 2))); // whole percent
            }

            while (pending.TryPeek(out var p) && p.Due <= t)
            {
                sent = pending.Dequeue().Force;
            }

            if (t >= nextDrop)
            {
                dropEnd = t + random.Next(20, 200); // as Payback does, see the recording of 0.5.0
                nextDrop = t + random.Next(400, 1300);
            }

            var game = dropouts && t < dropEnd ? 0 : sent;

            if (t % 4 == 0)
            {
                moved?.Invoke(degrees, t);
            }

            var played = force(degrees, game, t);
            if (handsOn)
            {
                degrees = turn * (70 * Math.Sin(t * 0.0021) + 35 * Math.Sin(t * 0.0067) + 12 * Math.Sin(t * 0.017));
            }
            else
            {
                // Measured: 13300 °/s² at full force, 2700 °/s² of friction, 600 °/s at most, 10 ms late.
                late.Enqueue(played);
                var push = (late.Count > 10 ? late.Dequeue() : 0) * 13300 - wheelSpeed * 17.7;
                wheelSpeed = Math.Abs(wheelSpeed) < 3 && Math.Abs(push) < 2700
                    ? 0
                    : wheelSpeed + (push - Math.Sign(wheelSpeed) * 2700) * dt;
                degrees = Math.Clamp(degrees + wheelSpeed * dt, -270, 270);
            }

            if (t > 8000)
            {
                error += (played - ideal) * (played - ideal);
                rough += Math.Abs(played - last) * 1000;
                swing = t > 12000 ? Math.Max(swing, Math.Abs(degrees)) : swing;
                count++;
            }

            last = played;
        }

        return new Result(Math.Sqrt(error / count), rough / count, swing, delayFound?.Invoke() ?? 0);
    }
}
