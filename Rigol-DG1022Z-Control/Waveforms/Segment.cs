// Rigol DG1022Z Control - Segment.cs
// One piece of a segment-built waveform (hold, ramp, sine, ...), chained end to end.
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System.Globalization;

namespace Rigol_DG1022Z_Control;

public enum SegmentType { Hold, Ramp, Sine, Exponential, PulseTrain, Noise, Equation }

public sealed class Segment
{
    public SegmentType Type { get; set; } = SegmentType.Hold;

    /// <summary>Relative length. Segments share the total points in proportion to this.</summary>
    public double Length { get; set; } = 1;

    public double P1 { get; set; }
    public double P2 { get; set; }
    public double P3 { get; set; }
    public double P4 { get; set; }
    public string Equation { get; set; } = "sin(x)";

    /// <summary>Labels for P1..P4 for each type (null = not used).</summary>
    public static string?[] ParamNames(SegmentType t) => t switch
    {
        SegmentType.Hold => new[] { "Level", null, null, null },
        SegmentType.Ramp => new[] { "Start", "End", null, null },
        SegmentType.Sine => new[] { "Cycles", "Amplitude", "Center", "Phase °" },
        SegmentType.Exponential => new[] { "Start", "End", "Time const", null },
        SegmentType.PulseTrain => new[] { "Pulses", "Low", "High", "Duty %" },
        SegmentType.Noise => new[] { "Center", "Std. dev.", null, null },
        _ => new string?[] { null, null, null, null },
    };

    public static Segment Default(SegmentType t) => t switch
    {
        SegmentType.Hold => new Segment { Type = t, P1 = 0 },
        SegmentType.Ramp => new Segment { Type = t, P1 = -1, P2 = 1 },
        SegmentType.Sine => new Segment { Type = t, P1 = 1, P2 = 1, P3 = 0, P4 = 0 },
        SegmentType.Exponential => new Segment { Type = t, P1 = -1, P2 = 1, P3 = 0.2 },
        SegmentType.PulseTrain => new Segment { Type = t, P1 = 4, P2 = -1, P3 = 1, P4 = 50 },
        SegmentType.Noise => new Segment { Type = t, P1 = 0, P2 = 0.2 },
        _ => new Segment { Type = t, Equation = "sin(x)" },
    };

    public Segment Clone() => (Segment)MemberwiseClone();

    public override string ToString()
    {
        var c = CultureInfo.InvariantCulture;
        string p = Type switch
        {
            SegmentType.Hold => $"level {P1.ToString("G4", c)}",
            SegmentType.Ramp => $"{P1.ToString("G4", c)} → {P2.ToString("G4", c)}",
            SegmentType.Sine => $"{P1.ToString("G4", c)} cyc, amp {P2.ToString("G4", c)}, ctr {P3.ToString("G4", c)}",
            SegmentType.Exponential => $"{P1.ToString("G4", c)} → {P2.ToString("G4", c)}, τ {P3.ToString("G3", c)}",
            SegmentType.PulseTrain => $"{P1.ToString("G4", c)} pulses {P2.ToString("G4", c)}/{P3.ToString("G4", c)}, {P4.ToString("G3", c)}%",
            SegmentType.Noise => $"ctr {P1.ToString("G4", c)}, σ {P2.ToString("G4", c)}",
            _ => Equation,
        };
        return $"{Type,-11} ×{Length.ToString("G4", c)}   {p}";
    }

    /// <summary>Fills <paramref name="dest"/>[start .. start+count) with this segment.</summary>
    public void Render(double[] dest, int start, int count, Random rng)
    {
        Func<ExprContext, double>? f = Type == SegmentType.Equation ? Expr.Compile(Equation) : null;
        var ctx = new ExprContext { Count = count, Rng = rng };

        for (int i = 0; i < count; i++)
        {
            double u = count > 1 ? (double)i / count : 0; // 0 .. <1 within the segment
            double v = Type switch
            {
                SegmentType.Hold => P1,
                SegmentType.Ramp => P1 + (P2 - P1) * (count > 1 ? (double)i / (count - 1) : 0),
                SegmentType.Sine => P3 + P2 * Math.Sin(2 * Math.PI * (P1 * u + P4 / 360.0)),
                SegmentType.Exponential => P1 + (P2 - P1) * (1 - Math.Exp(-u / Math.Max(1e-6, P3))),
                SegmentType.PulseTrain => ((P1 * u) % 1.0) < Math.Clamp(P4 / 100.0, 0, 1) ? P3 : P2,
                SegmentType.Noise => P1 + P2 * Gauss(rng),
                _ => EvalEq(f!, ctx, i, u),
            };
            if (double.IsNaN(v) || double.IsInfinity(v))
                throw new ArithmeticException($"Segment '{Type}' gives an invalid value at its point {i}.");
            dest[start + i] = v;
        }
    }

    private static double EvalEq(Func<ExprContext, double> f, ExprContext ctx, int i, double u)
    {
        ctx.N = i;
        ctx.T = u;
        ctx.X = 2 * Math.PI * u;
        return f(ctx);
    }

    private static double Gauss(Random r)
    {
        double u1 = 1.0 - r.NextDouble(), u2 = r.NextDouble();
        return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }

    /// <summary>Builds a whole waveform of <paramref name="points"/> points from the segments.</summary>
    public static double[] Build(IList<Segment> segments, int points)
    {
        if (segments.Count == 0) throw new InvalidOperationException("Add at least one segment.");
        double total = segments.Sum(s => Math.Max(0, s.Length));
        if (total <= 0) throw new InvalidOperationException("Segment lengths must add up to more than 0.");

        var data = new double[points];
        var rng = new Random(12345);
        int pos = 0;
        double acc = 0;
        for (int k = 0; k < segments.Count; k++)
        {
            acc += Math.Max(0, segments[k].Length);
            int end = k == segments.Count - 1 ? points : (int)Math.Round(points * acc / total);
            int count = end - pos;
            if (count > 0) segments[k].Render(data, pos, count, rng);
            pos = end;
        }
        return data;
    }
}
