// Rigol DG1022Z Control - Stage 1
// Copyright (C) 2026 T. Carter <codeman.tcarter@protonmail.com>
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System.Globalization;

namespace Rigol_DG1022Z_Control;

public enum WaveShape { Sine, Square, Ramp, Pulse, Noise, DC, Arb, Other }

/// <summary>Snapshot of one output channel as reported by the generator.</summary>
public sealed class ChannelState
{
    public WaveShape Shape = WaveShape.Sine;
    public string RawShape = "SIN";
    public double Frequency = 1000;   // Hz
    public double Amplitude = 1;      // Vpp
    public double Offset;             // V
    public double Phase;              // degrees
    public double Duty = 50;          // % (square/pulse) or symmetry % (ramp)
    public bool Output;
    public bool HighZ = true;
    public bool SampleRateMode;       // arbitrary waveforms only: true = sample-rate mode
    public double SampleRate;         // Sa/s (arbitrary, sample-rate mode)
    public string RunMode = "";       // "" (continuous), "AM", "FM"... , "Sweep" or "Burst"
}

/// <summary>DG1000Z-series SCPI commands, on top of the ScpiSession class shared with the scope app.</summary>
public sealed class Dg1022z : IDisposable
{
    private readonly ScpiSession _scpi = new();
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public string Idn { get; private set; } = "";
    public string ResourceName => _scpi.ResourceName;
    public bool IsLan => _scpi.IsLan;
    public bool Has16M { get; private set; }
    public int MaxArbPoints => Has16M ? 16_000_000 : 2_000_000;
    public bool IsConnected => _scpi.IsOpen;

    /// <summary>True while an arbitrary waveform upload is running: don't send anything else.</summary>
    public bool IsBusy { get; private set; }

    /// <summary>Frequency output mode takes at most this many points; more needs sample-rate mode.</summary>
    public const int FreqModeMaxPoints = 8192;

    /// <summary>Points per DAC16 packet. The guide allows 16k, but users report the DG1000Z needs 8k or less.</summary>
    public const int ArbPacketPoints = 8192;

    /// <summary>False if :OUTP:IMP? didn't answer at connect, so polling never waits on it.</summary>
    public bool ImpedanceQuerySupported { get; private set; } = true;

    // ---------------- Connection ----------------

    /// <summary>
    /// DG1000Z generators on USB (Rigol USB ID 0x0642, serial DG1Z...). Other Rigol instruments, and
    /// any generator another bench app has open, are left out so they can't be picked by mistake.
    /// </summary>
    public static List<string> FindUsb() =>
        ScpiSession.FindInstruments()
                   .Where(r => r.StartsWith("USB", StringComparison.OrdinalIgnoreCase) &&
                               r.Contains("0x1AB1", StringComparison.OrdinalIgnoreCase) &&
                               (r.Contains("0x0642", StringComparison.OrdinalIgnoreCase) ||
                                r.Contains("::DG1Z", StringComparison.OrdinalIgnoreCase)) &&
                               BenchRegistry.InUseBy(r) == null)
                   .ToList();

    public async Task ConnectAsync(string resource)
    {
        await _scpi.OpenAsync(resource);
        try
        {
            Idn = (await QueryAsync("*IDN?")).Trim();
            if (!Idn.Contains("DG10", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Not a DG1000Z-series generator: {Idn}");
            // Mark the generator as in use, so the other bench apps leave it alone.
            await _scpi.ClaimAsync(Idn, ":SYSTem:COMMunicate:LAN:IPADdress?");

            string opt = (await QueryAsync("*OPT?")).Trim();
            Has16M = opt.Length > 0 && !opt.Contains("UNINSTALL", StringComparison.OrdinalIgnoreCase);

            try
            {
                await _scpi.QueryAsync(":OUTP1:IMP?", 1500);
                ImpedanceQuerySupported = true;
            }
            catch (TimeoutException)
            {
                ImpedanceQuerySupported = false;
            }

            await _scpi.DrainErrorsAsync();
            for (int ch = 1; ch <= 2; ch++)
                await WriteAsync($":SOUR{ch}:VOLT:UNIT VPP"); // amplitudes are always Vpp in this app
        }
        catch
        {
            await _scpi.CloseAsync();
            throw;
        }
    }

    public Task DisconnectAsync() => _scpi.CloseAsync();

    public void Dispose() => _scpi.Dispose();

    // ---------------- Raw I/O ----------------

    public Task WriteAsync(string cmd) => _scpi.WriteAsync(cmd);
    public Task<string> QueryAsync(string cmd) => _scpi.QueryAsync(cmd);

    /// <summary>Returns the next error from the queue, or null if there is none.</summary>
    public async Task<string?> GetErrorAsync()
    {
        string e = (await QueryAsync(":SYST:ERR?")).Trim();
        return e.StartsWith("0,") || e.StartsWith("+0,") ? null : e;
    }

    // ---------------- Channel read ----------------

    public async Task<ChannelState> ReadChannelAsync(int ch)
    {
        var st = new ChannelState();

        // e.g. "SIN,1.000000E+03,5.000000E+00,0.000000E+00,0.000000E+00"
        // Fields: shape, freq, amp, offset, phase.  "DEF" means not applicable.
        string appl = (await QueryAsync($":SOUR{ch}:APPL?")).Trim().Trim('"');
        string[] f = appl.Split(',');
        st.RawShape = f.Length > 0 ? f[0].Trim().ToUpperInvariant() : "";
        st.Shape = st.RawShape switch
        {
            var s when s.StartsWith("SIN") => WaveShape.Sine,
            var s when s.StartsWith("SQU") => WaveShape.Square,
            var s when s.StartsWith("RAMP") => WaveShape.Ramp,
            var s when s.StartsWith("PULS") => WaveShape.Pulse,
            var s when s.StartsWith("NOIS") => WaveShape.Noise,
            "DC" => WaveShape.DC,
            "USER" => WaveShape.Arb,
            _ => WaveShape.Other
        };
        if (f.Length > 1 && TryNum(f[1], out double fr)) st.Frequency = fr;
        if (f.Length > 2 && TryNum(f[2], out double am)) st.Amplitude = am;
        if (f.Length > 3 && TryNum(f[3], out double of)) st.Offset = of;
        if (f.Length > 4 && TryNum(f[4], out double ph)) st.Phase = ph;

        string? dutyQuery = st.Shape switch
        {
            WaveShape.Square => $":SOUR{ch}:FUNC:SQU:DCYC?",
            WaveShape.Ramp => $":SOUR{ch}:FUNC:RAMP:SYMM?",
            WaveShape.Pulse => $":SOUR{ch}:PULS:DCYC?",
            _ => null
        };
        if (dutyQuery != null && TryNum(await QueryAsync(dutyQuery), out double d)) st.Duty = d;

        if (st.Shape == WaveShape.Arb)
        {
            string mode = (await QueryAsync($":SOUR{ch}:FUNC:ARB:MODE?")).Trim().ToUpperInvariant();
            st.SampleRateMode = mode.StartsWith("SR");
            if (TryNum(await QueryAsync($":SOUR{ch}:FUNC:ARB:SRAT?"), out double sr)) st.SampleRate = sr;
        }

        // Modulation, sweep or burst? (Only one can be on at a time.)
        if (IsOn(await QueryAsync($":SOUR{ch}:MOD?")))
            st.RunMode = (await QueryAsync($":SOUR{ch}:MOD:TYP?")).Trim().ToUpperInvariant();
        else if (IsOn(await QueryAsync($":SOUR{ch}:SWE:STAT?"))) st.RunMode = "Sweep";
        else if (IsOn(await QueryAsync($":SOUR{ch}:BURS:STAT?"))) st.RunMode = "Burst";

        st.Output = (await QueryAsync($":OUTP{ch}?")).Trim().ToUpperInvariant() is "ON" or "1";

        if (ImpedanceQuerySupported)
        {
            string imp = (await QueryAsync($":OUTP{ch}:IMP?")).Trim().ToUpperInvariant();
            st.HighZ = imp.Contains("INF") || (TryNum(imp, out double z) && z > 1e4);
        }

        return st;
    }

    // ---------------- Channel set ----------------

    public Task SetShapeAsync(int ch, WaveShape w) => WriteAsync($":SOUR{ch}:FUNC {ShapeToScpi(w)}");
    public Task SetFrequencyAsync(int ch, double hz) => WriteAsync($":SOUR{ch}:FREQ {Num(hz)}");
    public Task SetAmplitudeAsync(int ch, double vpp) => WriteAsync($":SOUR{ch}:VOLT {Num(vpp)}");
    public Task SetOffsetAsync(int ch, double v) => WriteAsync($":SOUR{ch}:VOLT:OFFS {Num(v)}");
    public Task SetPhaseAsync(int ch, double deg) => WriteAsync($":SOUR{ch}:PHAS {Num(deg)}");
    public Task SetOutputAsync(int ch, bool on) => WriteAsync($":OUTP{ch} {(on ? "ON" : "OFF")}");
    public Task SetHighZAsync(int ch, bool highZ) => WriteAsync($":OUTP{ch}:IMP {(highZ ? "INF" : "50")}");

    public Task SetDutyAsync(int ch, WaveShape shape, double pct) => shape switch
    {
        WaveShape.Square => WriteAsync($":SOUR{ch}:FUNC:SQU:DCYC {Num(pct)}"),
        WaveShape.Ramp => WriteAsync($":SOUR{ch}:FUNC:RAMP:SYMM {Num(pct)}"),
        WaveShape.Pulse => WriteAsync($":SOUR{ch}:PULS:DCYC {Num(pct)}"),
        _ => Task.CompletedTask
    };

    // ---------------- Arbitrary waveforms ----------------

    /// <summary>
    /// Sends DAC codes (0..16383) to the channel's volatile memory in packets with
    /// :TRAC:DATA:DAC16 VOLATILE,CON|END. The generator switches the channel to the
    /// arbitrary waveform when the END packet arrives.
    /// </summary>
    public async Task UploadArbAsync(int ch, ushort[] dac, IProgress<double>? progress = null)
    {
        if (dac.Length < 8) throw new ArgumentException("At least 8 points are needed.");
        IsBusy = true;
        try
        {
            int sent = 0;
            while (sent < dac.Length)
            {
                int remaining = dac.Length - sent;
                int count = Math.Min(ArbPacketPoints, remaining);
                if (remaining - count is > 0 and < 8) count -= 8; // keep the last packet at least 8 points
                bool last = sent + count >= dac.Length;

                var bytes = new byte[count * 2];
                for (int i = 0; i < count; i++)
                {
                    ushort v = dac[sent + i];
                    bytes[2 * i] = (byte)(v & 0xFF);   // little-endian: low byte first
                    bytes[2 * i + 1] = (byte)(v >> 8);
                }
                await _scpi.WriteBinaryBlockAsync($":SOUR{ch}:TRAC:DATA:DAC16 VOLATILE,{(last ? "END" : "CON")},", bytes);
                sent += count;
                progress?.Report((double)sent / dac.Length);
            }
            await _scpi.QueryAsync("*OPC?", 30000); // wait until the generator has taken it all in
        }
        finally { IsBusy = false; }
    }

    public async Task SetArbFrequencyAsync(int ch, double hz)
    {
        await WriteAsync($":SOUR{ch}:FUNC:ARB:MODE FREQ");
        await WriteAsync($":SOUR{ch}:FREQ {Num(hz)}");
    }

    public async Task SetArbSampleRateAsync(int ch, double saPerSec)
    {
        await WriteAsync($":SOUR{ch}:FUNC:ARB:MODE SRAT");
        await WriteAsync($":SOUR{ch}:FUNC:ARB:SRAT {Num(saPerSec)}");
    }

    public Task SetSampleRateAsync(int ch, double saPerSec) => WriteAsync($":SOUR{ch}:FUNC:ARB:SRAT {Num(saPerSec)}");

    // ---------------- Helpers ----------------

    private static string ShapeToScpi(WaveShape w) => w switch
    {
        WaveShape.Sine => "SIN",
        WaveShape.Square => "SQU",
        WaveShape.Ramp => "RAMP",
        WaveShape.Pulse => "PULS",
        WaveShape.Noise => "NOIS",
        WaveShape.DC => "DC",
        WaveShape.Arb => "USER",
        _ => throw new ArgumentException("Cannot set this waveform from Stage 1.")
    };

    private static bool IsOn(string reply) => reply.Trim().ToUpperInvariant() is "ON" or "1";

    private static string Num(double v) => v.ToString("G10", Inv);

    private static bool TryNum(string s, out double v) =>
        double.TryParse(s.Trim().Trim('"'), NumberStyles.Float, Inv, out v);
}
