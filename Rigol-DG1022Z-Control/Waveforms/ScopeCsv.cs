// Rigol DG1022Z Control - ScopeCsv.cs
// Reads CSV files saved by Rigol DS1054Z Control (or similar "Time, CH1, CH2..." files).
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System.Globalization;
using System.IO;

namespace Rigol_DG1022Z_Control;

public sealed class ScopeCapture
{
    public string FileName = "";
    public List<string> ChannelNames = new();   // e.g. "CH1 (V)"
    public List<List<double>> Channels = new(); // volts, one list per channel column
    public double SampleInterval;               // seconds; 0 if unknown
}

public static class ScopeCsv
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>
    /// Expects optional "#" comment lines (one may contain "sample interval (s): 1E-06"),
    /// a header like "Time (s),CH1 (V),CH2 (V)" and then numeric rows. The time column
    /// is used for the sample interval if the comments don't give it.
    /// </summary>
    public static ScopeCapture Load(string path)
    {
        var cap = new ScopeCapture { FileName = Path.GetFileName(path) };
        bool hasTime = false;
        double t0 = double.NaN, t1 = double.NaN;
        int rows = 0;

        foreach (string raw in File.ReadLines(path))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;

            if (line.StartsWith('#'))
            {
                int k = line.IndexOf("sample interval (s):", StringComparison.OrdinalIgnoreCase);
                if (k >= 0 && double.TryParse(line[(k + 20)..].Trim().Split(' ', ',')[0],
                        NumberStyles.Float, Inv, out double si) && si > 0)
                    cap.SampleInterval = si;
                continue;
            }

            string[] parts = line.Split(',');
            if (cap.Channels.Count == 0 && !double.TryParse(parts[0], NumberStyles.Float, Inv, out _))
            {
                // Header row: work out which columns are what.
                hasTime = parts[0].Contains("time", StringComparison.OrdinalIgnoreCase);
                for (int c = hasTime ? 1 : 0; c < parts.Length; c++)
                {
                    cap.ChannelNames.Add(parts[c].Trim().Trim('"'));
                    cap.Channels.Add(new List<double>());
                }
                continue;
            }

            if (cap.Channels.Count == 0)
            {
                // No header: assume time + values if there are two or more columns.
                hasTime = parts.Length >= 2;
                for (int c = hasTime ? 1 : 0; c < parts.Length; c++)
                {
                    cap.ChannelNames.Add($"Column {c + 1}");
                    cap.Channels.Add(new List<double>());
                }
            }

            int first = hasTime ? 1 : 0;
            if (parts.Length < first + cap.Channels.Count) continue; // short row
            bool ok = true;
            var vals = new double[cap.Channels.Count];
            for (int c = 0; c < cap.Channels.Count && ok; c++)
                ok = double.TryParse(parts[first + c], NumberStyles.Float, Inv, out vals[c]) && double.IsFinite(vals[c]);
            if (!ok) continue;
            for (int c = 0; c < vals.Length; c++) cap.Channels[c].Add(vals[c]);

            if (hasTime && rows < 2 && double.TryParse(parts[0], NumberStyles.Float, Inv, out double t))
            {
                if (rows == 0) t0 = t; else t1 = t;
            }
            rows++;
        }

        if (cap.Channels.Count == 0 || cap.Channels[0].Count < ArbWaveform.MinPoints)
            throw new InvalidDataException("No waveform data found in this file.");
        if (cap.SampleInterval <= 0 && double.IsFinite(t0) && double.IsFinite(t1) && t1 > t0)
            cap.SampleInterval = t1 - t0;
        return cap;
    }
}
