// Rigol DG1022Z Control - Stage 1
// Copyright (C) 2026 T. Carter <codeman.tcarter@protonmail.com>
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System.Globalization;

namespace Rigol_DG1022Z_Control;

/// <summary>
/// Parses and formats numbers with engineering prefixes.
/// Accepts things like "1k", "2.5 MHz", "100mV", "3.3", "50%", "90 deg".
/// Note: capital M = mega, small m = milli.
/// </summary>
public static class EngNumber
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly string[] Units = { "sa/s", "vpp", "hz", "deg", "°", "%", "v", "s" };

    public static bool TryParse(string text, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string s = text.Trim().Replace(" ", "");

        foreach (var u in Units)
        {
            if (s.EndsWith(u, StringComparison.OrdinalIgnoreCase))
            {
                s = s[..^u.Length];
                break;
            }
        }
        if (s.Length == 0) return false;

        double mult = s[^1] switch
        {
            'p' => 1e-12,
            'n' => 1e-9,
            'u' or 'µ' => 1e-6,
            'm' => 1e-3,
            'k' or 'K' => 1e3,
            'M' => 1e6,
            'G' => 1e9,
            _ => 0
        };
        if (mult != 0) s = s[..^1]; else mult = 1;

        if (!double.TryParse(s, NumberStyles.Float, Inv, out double v)) return false;
        value = v * mult;
        return true;
    }

    public static string Format(double value, string unit, int digits = 7)
    {
        if (value == 0) return "0 " + unit;
        double a = Math.Abs(value);
        (double m, string p)[] prefixes =
            { (1e9, "G"), (1e6, "M"), (1e3, "k"), (1, ""), (1e-3, "m"), (1e-6, "µ"), (1e-9, "n") };
        foreach (var (m, p) in prefixes)
            if (a >= m * 0.9999999)
                return (value / m).ToString("G" + digits, Inv) + " " + p + unit;
        return value.ToString("G" + digits, Inv) + " " + unit;
    }

    public static string Plain(double value, string unit) =>
        value.ToString("0.###", Inv) + " " + unit;
}
