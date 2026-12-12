// Rigol DG1022Z Control - ArbWaveform.cs
// Builds arbitrary waveforms from an equation or a CSV file, normalizes them and converts
// them to the generator's 14-bit DAC codes.
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System.Globalization;
using System.IO;
using System.Text;

namespace Rigol_DG1022Z_Control;

public static class ArbWaveform
{
    public const int MinPoints = 8;
    public const int DacMax = 16383; // 14 bits: 0x0000 .. 0x3FFF

    /// <summary>Evaluates an equation over one cycle of <paramref name="points"/> points.</summary>
    public static double[] FromEquation(string equation, int points)
    {
        var f = Expr.Compile(equation);
        var ctx = new ExprContext { Count = points };
        var data = new double[points];
        for (int i = 0; i < points; i++)
        {
            ctx.N = i;
            ctx.T = (double)i / points;
            ctx.X = 2 * Math.PI * ctx.T;
            double v = f(ctx);
            if (double.IsNaN(v) || double.IsInfinity(v))
                throw new ArithmeticException(
                    $"The equation gives {(double.IsNaN(v) ? "no number" : "infinity")} at point {i} (t = {ctx.T:0.####}).");
            data[i] = v;
        }
        return data;
    }

    /// <summary>
    /// Reads one value per line. Lines that hold several numbers (e.g. "time,volts") use the last one;
    /// lines with no number (headers, comments) are skipped.
    /// </summary>
    public static double[] FromCsv(string path)
    {
        var values = new List<double>();
        char[] seps = { ',', ';', '\t', ' ' };
        foreach (string line in File.ReadLines(path))
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith("//")) continue;

            // A data line holds only numbers. Anything with words in it (a header such as
            // "time,volts" or "Rigol ... 100000 points") is skipped, so its numbers aren't used.
            string[] parts = trimmed.Split(seps, StringSplitOptions.RemoveEmptyEntries);
            double last = double.NaN;
            bool allNumbers = parts.Length > 0;
            foreach (string part in parts)
            {
                if (double.TryParse(part.Trim('"'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
                    && !double.IsNaN(v) && !double.IsInfinity(v))
                    last = v;
                else { allNumbers = false; break; }
            }
            if (allNumbers) values.Add(last); // with several columns (e.g. time,volts) use the last one
        }
        if (values.Count < MinPoints)
            throw new InvalidDataException($"Found only {values.Count} numbers in the file; at least {MinPoints} are needed.");
        return values.ToArray();
    }

    /// <summary>
    /// Scales data to −1 … +1, which the generator maps to its full amplitude.
    /// zeroCentered: scale by the largest |value| so 0 stays at the center (the waveform
    /// may then not use the full amplitude); otherwise stretch min..max to fill it.
    /// </summary>
    public static double[] Normalize(double[] raw, bool zeroCentered)
    {
        double min = raw.Min(), max = raw.Max();
        var outp = new double[raw.Length];
        if (zeroCentered)
        {
            double s = Math.Max(Math.Abs(min), Math.Abs(max));
            if (s == 0) return outp;
            for (int i = 0; i < raw.Length; i++) outp[i] = raw[i] / s;
        }
        else
        {
            double mid = (max + min) / 2, half = (max - min) / 2;
            if (half == 0) return outp; // flat line
            for (int i = 0; i < raw.Length; i++) outp[i] = (raw[i] - mid) / half;
        }
        return outp;
    }

    public static ushort[] ToDac(double[] normalized)
    {
        var dac = new ushort[normalized.Length];
        for (int i = 0; i < dac.Length; i++)
            dac[i] = (ushort)Math.Clamp((int)Math.Round((normalized[i] + 1) / 2 * DacMax), 0, DacMax);
        return dac;
    }

    public static void SaveCsv(string path, double[] data, string note)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Rigol DG1022Z Control waveform - {data.Length} points - {note}");
        foreach (double v in data) sb.AppendLine(v.ToString("G9", CultureInfo.InvariantCulture));
        File.WriteAllText(path, sb.ToString());
    }
}
