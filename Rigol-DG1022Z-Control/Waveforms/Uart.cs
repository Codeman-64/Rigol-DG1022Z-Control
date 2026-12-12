// Rigol DG1022Z Control - Uart.cs
// Stage 5: turns bytes into a UART (serial) waveform for the arbitrary generator.
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System.Globalization;
using System.Text;

namespace Rigol_DG1022Z_Control;

public enum UartParity { None, Even, Odd, Mark, Space }

public static class Uart
{
    /// <summary>
    /// Text with escapes: \n \r \t \\ \0 and \xHH. Everything else is sent as its UTF-8 bytes.
    /// </summary>
    public static byte[] ParseText(string text)
    {
        var bytes = new List<byte>();
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\\' && i + 1 < text.Length)
            {
                char n = text[++i];
                switch (n)
                {
                    case 'n': bytes.Add(10); continue;
                    case 'r': bytes.Add(13); continue;
                    case 't': bytes.Add(9); continue;
                    case '0': bytes.Add(0); continue;
                    case '\\': bytes.Add((byte)'\\'); continue;
                    case 'x' when i + 2 < text.Length &&
                                  byte.TryParse(text.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte hb):
                        bytes.Add(hb); i += 2; continue;
                    default: i--; break; // not an escape: send the backslash itself
                }
            }
            bytes.AddRange(Encoding.UTF8.GetBytes(c.ToString()));
        }
        return bytes.ToArray();
    }

    /// <summary>Hex bytes separated by spaces or commas, e.g. "48 65 6C 6C 6F" or "0x55,0xAA".</summary>
    public static byte[] ParseHex(string text)
    {
        var bytes = new List<byte>();
        foreach (string raw in text.Split(new[] { ' ', ',', ';', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string t = raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? raw[2..] : raw;
            if (t.Length is < 1 or > 2 || !byte.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
                throw new FormatException($"\"{raw}\" isn't a hex byte (00 to FF).");
            bytes.Add(b);
        }
        return bytes.ToArray();
    }

    /// <summary>
    /// Builds the waveform as levels 0 (low) and 1 (high), <paramref name="samplesPerBit"/> points per bit.
    /// Idle is high; start bit low; data least-significant bit first (unless msbFirst); then parity and stop bits.
    /// The waveform starts and ends with idle time, so when it repeats there's a clear gap between messages.
    /// </summary>
    public static double[] Encode(byte[] data, int dataBits, UartParity parity, double stopBits,
                                  bool msbFirst, bool invert, int samplesPerBit, double idleBits)
    {
        var bits = new List<(int level, double length)>();
        double leadIdle = Math.Max(1, idleBits / 2);
        bits.Add((1, leadIdle));
        foreach (byte b in data)
        {
            bits.Add((0, 1)); // start bit
            int ones = 0;
            for (int k = 0; k < dataBits; k++)
            {
                int bitIndex = msbFirst ? dataBits - 1 - k : k;
                int v = (b >> bitIndex) & 1;
                ones += v;
                bits.Add((v, 1));
            }
            switch (parity)
            {
                case UartParity.Even: bits.Add((ones % 2, 1)); break;
                case UartParity.Odd: bits.Add((1 - ones % 2, 1)); break;
                case UartParity.Mark: bits.Add((1, 1)); break;
                case UartParity.Space: bits.Add((0, 1)); break;
            }
            bits.Add((1, stopBits));
        }
        bits.Add((1, Math.Max(1, idleBits - leadIdle)));

        var outp = new List<double>();
        double pos = 0; // in samples, kept fractional so 1.5 stop bits stay exact over many bytes
        foreach (var (level, length) in bits)
        {
            double end = pos + length * samplesPerBit;
            int from = (int)Math.Round(pos), to = (int)Math.Round(end);
            double v = invert ? 1 - level : level;
            for (int i = from; i < to; i++) outp.Add(v);
            pos = end;
        }
        return outp.ToArray();
    }
}
