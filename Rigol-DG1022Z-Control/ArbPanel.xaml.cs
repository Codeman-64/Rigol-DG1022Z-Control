// Rigol DG1022Z Control - ArbPanel.xaml.cs
// Stage 2: build an arbitrary waveform (equation or CSV) and upload it to a channel.
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace Rigol_DG1022Z_Control;

public partial class ArbPanel : UserControl
{
    private static readonly (string Name, string Eq)[] Templates =
    {
        ("Sine + 3rd harmonic", "sin(x) + 0.3*sin(3*x)"),
        ("Damped sine", "exp(-5*t) * sin(10*x)"),
        ("Gaussian pulse", "exp(-((t-0.5)/0.05)^2)"),
        ("Sinc", "sinc(12*(x-pi))"),
        ("8-step staircase", "floor(t*8)/7"),
        ("Exponential rise", "1 - exp(-6*t)"),
        ("Half-wave rectified sine", "max(sin(x), 0)"),
        ("Noisy sine", "sin(x) + 0.1*gauss()"),
        ("Ramp (byte-order test)", "t"),
    };

    public Dg1022z? Gen { get; set; }

    public event Action<string>? Log;
    /// <summary>Raised after a successful upload: channel, normalized (−1…+1) data.</summary>
    public event Action<int, double[]>? Uploaded;
    /// <summary>True while an upload is running, so the rest of the app keeps quiet.</summary>
    public event Action<bool>? BusyChanged;

    private double[]? _csvData;
    private BuilderResult? _builder;
    private double[]? _lastRaw;   // shape before scaling, handed to the builder
    private bool _building;       // stops BuildAndShow re-entering itself when it changes settings
    private bool _applyingPreset; // filling the fields from a preset: don't react to each change
    private double[]? _busClock;  // I2C/SPI clock line (0/1), built alongside the data line
    private double[]? _normClock; // the same, scaled to −1…+1 for upload
    private string _csvName = "";
    private double[]? _norm;      // last previewed shape, −1 … +1
    private string _normNote = "";
    private bool _ready;

    public ArbPanel()
    {
        InitializeComponent();
        TemplateBox.ItemsSource = Templates.Select(t => t.Name).ToList();
        ChannelBox.ItemsSource = new[] { "CH1", "CH2" };
        ChannelBox.SelectedIndex = 0;
        ModeBox.ItemsSource = new[] { "Frequency (repeat rate)", "Sample rate (point by point)" };
        ModeBox.SelectedIndex = 0;
        EqHelp.ToolTip = new TextBlock { Text = Expr.Help, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 };
        EqBox.ToolTip = EqHelp.ToolTip is TextBlock ? "Press Enter to preview. " + Expr.Help : null;
        TemplateBox.SelectedIndex = 0; // fills EqBox

        UartFormatBox.ItemsSource = new[] { "Text", "Hex bytes" };
        UartFormatBox.SelectedIndex = 0;
        UartBitsBox.ItemsSource = new[] { "5", "6", "7", "8" };
        UartBitsBox.SelectedIndex = 3;
        UartParityBox.ItemsSource = Enum.GetNames<UartParity>();
        UartParityBox.SelectedIndex = 0;
        UartStopBox.ItemsSource = new[] { "1", "1.5", "2" };
        UartStopBox.SelectedIndex = 0;
        BusProtoBox.ItemsSource = new[] { "UART (one channel)", "I²C (CH1 = SCL, CH2 = SDA)", "SPI (CH1 = SCK, CH2 = MOSI)" };
        BusProtoBox.SelectedIndex = 0;
        I2cRwBox.ItemsSource = new[] { "Write", "Read" };
        I2cRwBox.SelectedIndex = 0;
        SpiModeBox.ItemsSource = new[] { "Mode 0 (CPOL 0, CPHA 0)", "Mode 1 (CPOL 0, CPHA 1)", "Mode 2 (CPOL 1, CPHA 0)", "Mode 3 (CPOL 1, CPHA 1)" };
        SpiModeBox.SelectedIndex = 0;
        SpiOrderBox.ItemsSource = new[] { "MSB first (usual)", "LSB first" };
        SpiOrderBox.SelectedIndex = 0;
        PresetBox.ItemsSource = new object[] { "(choose a preset)" }.Concat(BusPreset.All).ToList();
        PresetBox.SelectedIndex = 0;
        UpdateBusRows();

        var plt = ShapePlot.Plot;
        plt.FigureBackground.Color = ScottPlot.Color.FromHex("#1E1E1E");
        plt.DataBackground.Color = ScottPlot.Color.FromHex("#111111");
        plt.Axes.Color(ScottPlot.Color.FromHex("#C8C8C8"));
        plt.Grid.MajorLineColor = ScottPlot.Color.FromHex("#333333");
        plt.Title("Waveform shape (one cycle)");
        plt.XLabel("Point");
        plt.YLabel("Level (−1 … +1)");

        _ready = true;
        Loaded += (_, _) => BuildAndShow(quiet: true);
    }

    // ---------------- Shape ----------------

    private void Source_Changed(object sender, RoutedEventArgs e)
    {
        if (EqGroup == null || CsvGroup == null || BuilderGroup == null || UartGroup == null) return; // still loading
        UartGroup.Visibility = UartRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        UpdateBusRows();
        EqGroup.Visibility = EqRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        CsvGroup.Visibility = CsvRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        BuilderGroup.Visibility = BuilderRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (_ready) BuildAndShow(quiet: true);
    }

    private void TemplateBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TemplateBox.SelectedIndex < 0) return;
        EqBox.Text = Templates[TemplateBox.SelectedIndex].Eq;
        if (_ready) BuildAndShow(quiet: true);
    }

    private void EqBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; BuildAndShow(quiet: false); }
    }

    private void Uart_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; BuildAndShow(quiet: false); }
    }

    private int Proto => Math.Max(0, BusProtoBox.SelectedIndex); // 0 UART, 1 I2C, 2 SPI

    /// <summary>Shows only the settings that apply to the chosen protocol.</summary>
    private void UpdateBusRows()
    {
        void Vis(bool on, params FrameworkElement[] els)
        {
            foreach (var el in els) el.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }
        Vis(Proto == 0, UartBitsLabel, UartBitsBox, UartParityLabel, UartParityBox, UartStopLabel, UartStopBox,
            UartInvertBox, UartMsbBox);
        Vis(Proto == 1, I2cAddrLabel, I2cAddrBox, I2cRwLabel, I2cRwBox, I2cAckBox);
        Vis(Proto == 2, SpiModeLabel, SpiModeBox, SpiOrderLabel, SpiOrderBox);
        SpeedLabel.Text = Proto == 0 ? "Baud rate" : "Clock";
        // ChannelBox may not exist yet while the panel is still being built.
        if (ChannelBox != null)
            ChannelBox.IsEnabled = !(UartRadio.IsChecked == true && Proto != 0); // I2C/SPI always use both channels
    }

    private void Preset_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || PresetBox.SelectedItem is not BusPreset p) return;
        _applyingPreset = true;
        try
        {
            BusProtoBox.SelectedIndex = p.Proto;
            UartFormatBox.SelectedIndex = p.Hex ? 1 : 0;
            UartDataBox.Text = p.Data;
            UartBaudBox.Text = p.Speed;
            UartGapBox.Text = p.Gap;
            UartBitsBox.SelectedIndex = p.UartBits - 5;
            UartParityBox.SelectedIndex = p.Parity;
            UartStopBox.SelectedIndex = p.Stop;
            I2cAddrBox.Text = p.Address;
            I2cRwBox.SelectedIndex = p.Read ? 1 : 0;
            I2cAckBox.IsChecked = p.Ack;
            SpiModeBox.SelectedIndex = p.SpiMode;
            SpiOrderBox.SelectedIndex = p.MsbFirst ? 0 : 1;
        }
        finally { _applyingPreset = false; }
        UpdateBusRows();
        BuildAndShow(quiet: false);
        Log?.Invoke($"Preset: {p.Name}");
    }

    private void Uart_Changed(object sender, RoutedEventArgs e)
    {
        if (SpeedLabel == null || _applyingPreset) return; // still loading, or a preset is filling the fields
        if (sender == BusProtoBox && _ready)
        {
            // Sensible starting speed and data for each protocol.
            UartBaudBox.Text = Proto == 0 ? "9600" : Proto == 1 ? "100k" : "1M";
            UartGapBox.Text = Proto == 0 ? "1 ms" : "100 µs";
            if (Proto != 0 && UartFormatBox.SelectedIndex == 0 && UartDataBox.Text == "Hello\\r\\n")
            { UartFormatBox.SelectedIndex = 1; UartDataBox.Text = "A5 3C 01"; }
        }
        UpdateBusRows();
        if (_ready && UartRadio.IsChecked == true) BuildAndShow(quiet: true);
    }

    /// <summary>Builds the UART waveform and sets mode, sample rate, amplitude and offset to match.</summary>
    private double[] BuildUart()
    {
        byte[] bytes = UartFormatBox.SelectedIndex == 1 ? Uart.ParseHex(UartDataBox.Text) : Uart.ParseText(UartDataBox.Text);
        if (bytes.Length == 0) throw new FormatException("Type some data to send.");
        if (!EngNumber.TryParse(UartBaudBox.Text, out double baud) || baud < 1)
            throw new FormatException($"\"{UartBaudBox.Text}\" isn't a baud rate.");
        if (!EngNumber.TryParse(UartLowBox.Text, out double low) || !EngNumber.TryParse(UartHighBox.Text, out double high) || high <= low)
            throw new FormatException("High level must be a voltage above Low level.");
        if (!EngNumber.TryParse(UartGapBox.Text, out double gap) || gap < 0)
            throw new FormatException($"\"{UartGapBox.Text}\" isn't a time.");

        // Up to 20 points per bit for clean edges, fewer if the generator's 60 MSa/s can't keep up.
        int spb = (int)Math.Min(20, Math.Floor(BuilderWindow.MaxSampleRate / baud));
        if (spb < 4)
            throw new FormatException($"{EngNumber.Format(baud, "Bd")} is too fast; the most is about {EngNumber.Format(BuilderWindow.MaxSampleRate / 4, "Bd")}.");

        int dataBits = UartBitsBox.SelectedIndex + 5;
        var parity = (UartParity)UartParityBox.SelectedIndex;
        double stop = UartStopBox.SelectedIndex switch { 1 => 1.5, 2 => 2.0, _ => 1.0 };
        double idleBits = Math.Max(2, gap * baud);

        double[] wave = Uart.Encode(bytes, dataBits, parity, stop, UartMsbBox.IsChecked == true,
                                    UartInvertBox.IsChecked == true, spb, idleBits);
        int max = Gen?.MaxArbPoints ?? 2_000_000;
        if (wave.Length > max)
            throw new FormatException($"That needs {wave.Length:N0} points; the generator holds {max:N0}. Send less data or a shorter gap.");

        // Play point by point, at exactly the baud rate, between the chosen voltages.
        double rate = baud * spb;
        ZeroCenterBox.IsChecked = false;
        ModeBox.SelectedIndex = 1;
        RateBox.Text = EngNumber.Format(rate, "Sa/s");
        AmpBox.Text = EngNumber.Format(high - low, "Vpp");
        OffsBox.Text = EngNumber.Format((high + low) / 2, "V");

        double total = wave.Length / rate;
        UartInfo.Text = $"{bytes.Length} byte(s): {BitConverter.ToString(bytes).Replace('-', ' ')}\n" +
                        $"Bit time {EngNumber.Format(1 / baud, "s")}, repeats every {EngNumber.Format(total, "s")}, " +
                        $"{wave.Length:N0} points at {EngNumber.Format(rate, "Sa/s")}.";
        _normNote = $"UART {EngNumber.Format(baud, "Bd")} {dataBits}{parity.ToString()[0]}{stop}";
        return wave;
    }

    /// <summary>Builds an I2C or SPI message: returns the data line and puts the clock line in _busClock.</summary>
    private double[] BuildTwoWire()
    {
        byte[] bytes = UartFormatBox.SelectedIndex == 1 ? Uart.ParseHex(UartDataBox.Text) : Uart.ParseText(UartDataBox.Text);
        if (bytes.Length == 0 && Proto == 2) throw new FormatException("Type some data to send.");
        if (!EngNumber.TryParse(UartBaudBox.Text, out double clock) || clock < 1)
            throw new FormatException($"\"{UartBaudBox.Text}\" isn't a clock frequency.");
        if (!EngNumber.TryParse(UartLowBox.Text, out double low) || !EngNumber.TryParse(UartHighBox.Text, out double high) || high <= low)
            throw new FormatException("High level must be a voltage above Low level.");
        if (!EngNumber.TryParse(UartGapBox.Text, out double gap) || gap < 0)
            throw new FormatException($"\"{UartGapBox.Text}\" isn't a time.");

        // Points per clock period: up to 40, a multiple of the steps per period (4 for I2C, 2 for SPI).
        int steps = Proto == 1 ? 4 : 2;
        int spp = (int)Math.Min(40, Math.Floor(BuilderWindow.MaxSampleRate / clock));
        spp -= spp % steps;
        if (spp < 2 * steps)
            throw new FormatException($"{EngNumber.Format(clock, "Hz")} is too fast; the most is about " +
                                      $"{EngNumber.Format(BuilderWindow.MaxSampleRate / (2 * steps), "Hz")}.");

        double[] clk, dat;
        string desc;
        if (Proto == 1)
        {
            if (!int.TryParse(I2cAddrBox.Text.Trim().Replace("0x", "", StringComparison.OrdinalIgnoreCase),
                    System.Globalization.NumberStyles.HexNumber, null, out int addr) || addr is < 0 or > 0x7F)
                throw new FormatException("Address must be hex from 00 to 7F.");
            bool read = I2cRwBox.SelectedIndex == 1;
            (clk, dat) = TwoWireBus.I2c(addr, read, bytes, I2cAckBox.IsChecked == true, spp / 4, gap * clock * 4);
            desc = $"I²C {(read ? "read from" : "write to")} 0x{addr:X2}";
        }
        else
        {
            int mode = SpiModeBox.SelectedIndex;
            (clk, dat) = TwoWireBus.Spi(bytes, mode, SpiOrderBox.SelectedIndex == 0, spp / 2, gap * clock * 2);
            desc = $"SPI mode {mode}";
        }

        int max = Gen?.MaxArbPoints ?? 2_000_000;
        if (dat.Length > max)
            throw new FormatException($"That needs {dat.Length:N0} points; the generator holds {max:N0}. Send less data or a shorter gap.");

        double rate = clock * spp;
        ZeroCenterBox.IsChecked = false;
        ModeBox.SelectedIndex = 1;
        RateBox.Text = EngNumber.Format(rate, "Sa/s");
        AmpBox.Text = EngNumber.Format(high - low, "Vpp");
        OffsBox.Text = EngNumber.Format((high + low) / 2, "V");

        _busClock = clk;
        double total = dat.Length / rate;
        UartInfo.Text = $"{desc}, {bytes.Length} byte(s): {BitConverter.ToString(bytes).Replace('-', ' ')}\n" +
                        $"Clock {EngNumber.Format(clock, "Hz")}, repeats every {EngNumber.Format(total, "s")}, " +
                        $"{dat.Length:N0} points at {EngNumber.Format(rate, "Sa/s")}. Upload sends CH1 = clock, CH2 = data.";
        _normNote = desc;
        return dat;
    }

    private void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (_ready) BuildAndShow(quiet: true);
    }

    private void Preview_Click(object sender, RoutedEventArgs e) => BuildAndShow(quiet: false);

    private void LoadCsv_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Load waveform CSV",
            Filter = "CSV / text files (*.csv;*.txt)|*.csv;*.txt|All files (*.*)|*.*"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            _csvData = ArbWaveform.FromCsv(dlg.FileName);
            _csvName = Path.GetFileName(dlg.FileName);
            CsvInfo.Text = $"{_csvName}: {_csvData.Length:N0} points, " +
                           $"min {_csvData.Min():G4}, max {_csvData.Max():G4}";
            BuildAndShow(quiet: false);
        }
        catch (Exception ex)
        {
            CsvInfo.Text = "Could not read the file: " + ex.Message;
            Log?.Invoke("CSV: " + ex.Message);
        }
    }

    private void SaveCsv_Click(object sender, RoutedEventArgs e)
    {
        if (!BuildAndShow(quiet: false) || _norm == null) return;
        var dlg = new SaveFileDialog
        {
            Title = "Save waveform as CSV",
            Filter = "CSV file (*.csv)|*.csv",
            FileName = "waveform.csv"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            ArbWaveform.SaveCsv(dlg.FileName, _norm, _normNote);
            Log?.Invoke($"Saved {_norm.Length:N0} points to {dlg.FileName}");
        }
        catch (Exception ex) { Log?.Invoke("Save failed: " + ex.Message); }
    }

    /// <summary>Builds the shape from the current source and plots it. Returns false on error.</summary>
    private bool BuildAndShow(bool quiet)
    {
        if (_building) return _norm != null;
        _building = true;
        try
        {
            double[] raw;
            _busClock = null;
            _normClock = null;
            if (EqRadio.IsChecked == true)
            {
                int max = Gen?.MaxArbPoints ?? 2_000_000;
                if (!int.TryParse(PointsBox.Text.Replace(",", "").Trim(), out int pts) ||
                    pts < ArbWaveform.MinPoints || pts > max)
                    throw new FormatException($"Points must be a whole number from {ArbWaveform.MinPoints} to {max:N0}.");
                raw = ArbWaveform.FromEquation(EqBox.Text, pts);
                _normNote = "equation: " + EqBox.Text;
            }
            else if (UartRadio.IsChecked == true)
            {
                raw = Proto == 0 ? BuildUart() : BuildTwoWire();
            }
            else if (CsvRadio.IsChecked == true)
            {
                if (_csvData == null) throw new InvalidOperationException("Load a CSV file first.");
                raw = _csvData;
                _normNote = "from " + _csvName;
            }
            else
            {
                if (_builder == null) throw new InvalidOperationException("Open the waveform builder first.");
                raw = _builder.Data;
                _normNote = _builder.Name;
            }
            _lastRaw = raw;

            if (UartRadio.IsChecked == true)
            {
                // Logic levels: 0 -> bottom, 1 -> top, even if a line never changes.
                _norm = raw.Select(v => v * 2 - 1).ToArray();
                _normClock = _busClock?.Select(v => v * 2 - 1).ToArray();
            }
            else _norm = ArbWaveform.Normalize(raw, ZeroCenterBox.IsChecked == true);
            PlotShape(_norm, _normClock);
            StatusText.Text = $"{_norm.Length:N0} points ready. Data range {raw.Min():G4} … {raw.Max():G4}.";
            return true;
        }
        catch (Exception ex)
        {
            _norm = null;
            ShapePlot.Plot.Clear();   // don't leave an old shape on screen
            ShapePlot.Refresh();
            StatusText.Text = ex.Message;
            if (!quiet) Log?.Invoke("Waveform: " + ex.Message);
            return false;
        }
        finally { _building = false; }
    }

    private void PlotShape(double[] data, double[]? clock = null)
    {
        var plt = ShapePlot.Plot;
        plt.Clear();
        if (clock == null)
        {
            var sig = plt.Add.Signal(data);
            sig.Color = ScottPlot.Color.FromHex("#E8C400");
            sig.LineWidth = 1.5f;
            plt.Axes.SetLimitsY(-1.1, 1.1);
        }
        else
        {
            // Logic-analyzer style: clock on top (CH1 yellow), data below (CH2 blue).
            var c = plt.Add.Signal(clock.Select(v => 0.55 + v * 0.4).ToArray());
            c.Color = ScottPlot.Color.FromHex("#E8C400");
            c.LegendText = "CH1 clock";
            var d = plt.Add.Signal(data.Select(v => -0.55 + v * 0.4).ToArray());
            d.Color = ScottPlot.Color.FromHex("#2FB5E8");
            d.LegendText = "CH2 data";
            plt.ShowLegend();
            plt.Axes.SetLimitsY(-1.1, 1.1);
        }
        plt.Axes.SetLimitsX(0, Math.Max(1, data.Length - 1));
        ShapePlot.Refresh();
    }

    /// <summary>I2C / SPI: clock to CH1, data to CH2, same rate and levels, then line the two up.</summary>
    private async Task UploadBusAsync(double rate, double amp, double offs)
    {
        if (Gen == null || _norm == null || _normClock == null) return;
        var lines = new[] { (ch: 1, data: _normClock), (ch: 2, data: _norm) };

        UploadButton.IsEnabled = false;
        UploadProgress.Value = 0;
        UploadProgress.Visibility = Visibility.Visible;
        BusyChanged?.Invoke(true);
        var sw = Stopwatch.StartNew();
        try
        {
            for (int k = 0; k < 2; k++)
            {
                var (ch, data) = lines[k];
                int part = k;
                Log?.Invoke($"CH{ch}: uploading {(ch == 1 ? "clock" : "data")}, {data.Length:N0} points...");
                var progress = new Progress<double>(p =>
                {
                    UploadProgress.Value = (part + p) / 2;
                    StatusText.Text = $"Uploading CH{ch}... {(part + p) / 2:P0}";
                });
                await Gen.UploadArbAsync(ch, ArbWaveform.ToDac(data), progress);
                await Gen.SetArbSampleRateAsync(ch, rate);
                await Gen.SetAmplitudeAsync(ch, amp);
                await Gen.SetOffsetAsync(ch, offs);
            }

            // Start both channels together so clock and data line up.
            await Gen.WriteAsync(":SOUR1:PHAS:INIT");

            string? err;
            while ((err = await Gen.GetErrorAsync()) != null)
                Log?.Invoke($"generator reported {err}");

            StatusText.Text = $"Uploaded {_norm.Length:N0} points to CH1 and CH2 in {sw.Elapsed.TotalSeconds:0.0} s, phases aligned.";
            Log?.Invoke($"Bus upload done ({sw.Elapsed.TotalSeconds:0.0} s): CH1 = clock, CH2 = data, phases aligned. Output states unchanged.");
            Uploaded?.Invoke(1, _normClock);
            Uploaded?.Invoke(2, _norm);
        }
        catch (Exception ex)
        {
            StatusText.Text = "Upload failed: " + ex.Message;
            Log?.Invoke("Bus upload failed - " + ex.Message);
        }
        finally
        {
            UploadButton.IsEnabled = true;
            UploadProgress.Visibility = Visibility.Collapsed;
            BusyChanged?.Invoke(false);
        }
    }

    // ---------------- Builder ----------------

    private void OpenBuilder_Click(object sender, RoutedEventArgs e)
    {
        BuildAndShow(quiet: true); // start from whatever shape is showing
        double? sr = _builder?.SampleRate;
        var w = new BuilderWindow(_lastRaw, Gen?.MaxArbPoints ?? 2_000_000, sr, _builder?.Volts ?? false)
        {
            Owner = Window.GetWindow(this)
        };
        if (w.ShowDialog() != true || w.Result == null) return;

        _builder = w.Result;
        var d = _builder.Data;
        BuilderInfo.Text = $"{_builder.Name}: {d.Length:N0} points, {d.Min():G4} … {d.Max():G4}";
        BuilderRadio.IsChecked = true;   // also rebuilds the preview

        if (_builder.Volts)
        {
            // Reproduce the real voltages: stretch min..max to the amplitude, center on the offset.
            ZeroCenterBox.IsChecked = false;
            double amp = d.Max() - d.Min();
            if (amp > 0)
            {
                AmpBox.Text = EngNumber.Format(amp, "Vpp");
                OffsBox.Text = EngNumber.Format((d.Max() + d.Min()) / 2, "V");
            }
        }
        if (_builder.SampleRate is > 0)
        {
            ModeBox.SelectedIndex = 1;
            RateBox.Text = EngNumber.Format(_builder.SampleRate.Value, "Sa/s");
        }
        BuildAndShow(quiet: false);
        Log?.Invoke($"Builder: {BuilderInfo.Text}");
    }

    // ---------------- Upload ----------------

    private void ModeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RateLabel == null) return;
        bool sr = ModeBox.SelectedIndex == 1;
        RateLabel.Text = sr ? "Sample rate" : "Frequency";
        RateBox.Text = sr ? "1 MSa/s" : "1 kHz";
    }

    private async void Upload_Click(object sender, RoutedEventArgs e)
    {
        if (Gen is not { IsConnected: true }) { Log?.Invoke("Connect to the generator first."); return; }
        if (!BuildAndShow(quiet: false) || _norm == null) return;

        if (!EngNumber.TryParse(RateBox.Text, out double rate) || rate <= 0)
        { Log?.Invoke($"Can't read \"{RateBox.Text}\" as a {RateLabel.Text.ToLower()}."); return; }
        if (!EngNumber.TryParse(AmpBox.Text, out double amp) || amp <= 0)
        { Log?.Invoke($"Can't read \"{AmpBox.Text}\" as an amplitude."); return; }
        if (!EngNumber.TryParse(OffsBox.Text, out double offs))
        { Log?.Invoke($"Can't read \"{OffsBox.Text}\" as an offset."); return; }

        int ch = ChannelBox.SelectedIndex + 1;
        if (_normClock != null) { await UploadBusAsync(rate, amp, offs); return; }
        int n = _norm.Length;
        if (n > Gen.MaxArbPoints)
        { Log?.Invoke($"{n:N0} points is more than the generator's {Gen.MaxArbPoints:N0}."); return; }

        bool srMode = ModeBox.SelectedIndex == 1;
        double sampleRate = rate;
        if (!srMode && n > Dg1022z.FreqModeMaxPoints)
        {
            // Frequency mode only works up to 8192 points; play the same repeat rate in sample-rate mode.
            sampleRate = rate * n;
            srMode = true;
            Log?.Invoke($"CH{ch}: {n:N0} points is too many for frequency mode - using sample rate " +
                        $"{EngNumber.Format(sampleRate, "Sa/s")} to repeat at {EngNumber.Format(rate, "Hz")}.");
        }

        ushort[] dac = ArbWaveform.ToDac(_norm);
        var data = _norm;

        UploadButton.IsEnabled = false;
        UploadProgress.Value = 0;
        UploadProgress.Visibility = Visibility.Visible;
        BusyChanged?.Invoke(true);
        var sw = Stopwatch.StartNew();
        try
        {
            Log?.Invoke($"CH{ch}: uploading {n:N0} points...");
            var progress = new Progress<double>(p =>
            {
                UploadProgress.Value = p;
                StatusText.Text = $"Uploading... {p:P0}";
            });
            await Gen.UploadArbAsync(ch, dac, progress);

            if (srMode) await Gen.SetArbSampleRateAsync(ch, sampleRate);
            else await Gen.SetArbFrequencyAsync(ch, rate);
            await Gen.SetAmplitudeAsync(ch, amp);
            await Gen.SetOffsetAsync(ch, offs);

            string? err;
            while ((err = await Gen.GetErrorAsync()) != null)
                Log?.Invoke($"CH{ch}: generator reported {err}");

            // The generator clamps an out-of-range rate without an error: check what it accepted.
            string q = srMode ? $":SOUR{ch}:FUNC:ARB:SRAT?" : $":SOUR{ch}:FREQ?";
            double asked = srMode ? sampleRate : rate;
            if (double.TryParse(await Gen.QueryAsync(q), System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture, out double got)
                && Math.Abs(got - asked) > Math.Abs(asked) * 1e-6)
            {
                string repeat = srMode ? $" - it repeats at {EngNumber.Format(got / n, "Hz")}" : "";
                Log?.Invoke(srMode
                    ? $"CH{ch}: generator limited sample rate to {EngNumber.Format(got, "Sa/s")}{repeat}"
                    : $"CH{ch}: generator limited frequency to {EngNumber.Format(got, "Hz")}");
            }

            StatusText.Text = $"Uploaded {n:N0} points to CH{ch} in {sw.Elapsed.TotalSeconds:0.0} s.";
            Log?.Invoke($"CH{ch}: upload done ({sw.Elapsed.TotalSeconds:0.0} s). Output state unchanged.");
            Uploaded?.Invoke(ch, data);
        }
        catch (Exception ex)
        {
            StatusText.Text = "Upload failed: " + ex.Message;
            Log?.Invoke($"CH{ch}: upload failed - {ex.Message}");
        }
        finally
        {
            UploadButton.IsEnabled = true;
            UploadProgress.Visibility = Visibility.Collapsed;
            BusyChanged?.Invoke(false);
        }
    }
}
