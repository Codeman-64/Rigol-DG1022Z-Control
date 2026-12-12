// Rigol DG1022Z Control - Stage 1
// Copyright (C) 2026 T. Carter <codeman.tcarter@protonmail.com>
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Brushes = System.Windows.Media.Brushes;

namespace Rigol_DG1022Z_Control;

public partial class MainWindow : Window
{
    /// <summary>The version set in the .csproj (e.g. 0.5.0).</summary>
    public static readonly string AppVersion =
        System.Reflection.Assembly.GetExecutingAssembly().GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "?";

    private readonly Dg1022z _gen = new();
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromMilliseconds(1500) };

    private string? _lastResource;   // what to reconnect to after a dropout
    private bool _wantConnected;     // user pressed Connect and hasn't pressed Disconnect
    private bool _polling;
    private int _failCount;
    private DateTime _nextReconnect;

    private readonly List<string> _history = new();
    private readonly Dictionary<int, double[]> _arbShapes = new(); // last uploaded shape per channel (−1…+1)
    private int _historyIndex;

    public MainWindow()
    {
        InitializeComponent();
        FitToScreen();

        foreach (var p in new[] { Ch1, Ch2 })
        {
            p.Gen = _gen;
            p.Log += AppendLog;
            p.StateChanged += UpdatePreview;
        }

        Arb.Gen = _gen;
        Arb.Log += AppendLog;
        Arb.BusyChanged += busy =>
        {
            bool ok = !busy && _gen.IsConnected;
            Ch1.IsEnabled = Ch2.IsEnabled = ok && FrontPanelBox.IsChecked != true;
            RefreshButton.IsEnabled = SendButton.IsEnabled = CommandBox.IsEnabled = ok;
        };
        Arb.Uploaded += async (ch, data) =>
        {
            _arbShapes[ch] = data;
            try { await (ch == 1 ? Ch1 : Ch2).RefreshAsync(); }
            catch (Exception ex) { AppendLog($"Read failed: {ex.Message}"); }
            UpdatePreview();
        };

        Mod.Gen = _gen;
        Mod.Log += AppendLog;
        Mod.Applied += async ch =>
        {
            try { await (ch == 1 ? Ch1 : Ch2).RefreshAsync(); }
            catch (Exception ex) { AppendLog($"Read failed: {ex.Message}"); }
        };

        LanBox.Text = _settings.LanAddress;
        LanRadio.IsChecked = _settings.UseLan;
        UsbRadio.IsChecked = !_settings.UseLan;

        _poll.Tick += Poll_Tick;
        SetupPlot();
        SetUi(false);
        Loaded += (_, _) => ScanUsb();
    }

    /// <summary>Shrinks the window if the screen (after Windows scaling) is smaller than the default size.</summary>
    private void FitToScreen()
    {
        var work = SystemParameters.WorkArea;
        Width = Math.Max(MinWidth, Math.Min(Width, work.Width));
        Height = Math.Max(MinHeight, Math.Min(Height, work.Height));
    }

    // ---------------- Connection ----------------

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        ScanUsb();
        await ScanLanAsync();
    }

    /// <summary>
    /// Searches the local network for DG1000Z generators and puts the address of the one found
    /// into the LAN box. Runs only when Scan is pressed, never at start-up, and skips any instrument
    /// another bench app has open, so it never disturbs them (same scan as the scope and DP832 apps).
    /// </summary>
    private async Task ScanLanAsync()
    {
        ScanButton.IsEnabled = false;
        ConnectButton.IsEnabled = false;
        AppendLog("Network scan: searching the local network for DG1000Z generators...");
        try
        {
            var gens = (await ScpiSession.FindLanInstrumentsAsync())
                       .Where(f => f.Idn.Contains("DG10", StringComparison.OrdinalIgnoreCase))
                       .Select(f => BenchRegistry.HostFromResource(f.Resource))
                       .ToList();
            if (gens.Count == 0)
            {
                AppendLog("Network scan: no free DG1000Z generator found (one already open in another app is skipped).");
                return;
            }
            string current = LanBox.Text.Trim();
            string pick = gens.Contains(current) ? current : gens[0];
            LanBox.Text = pick;
            AppendLog(gens.Count == 1
                ? $"Network scan: found a DG1000Z generator at {pick}."
                : $"Network scan: found DG1000Z generators at {string.Join(", ", gens)}; using {pick}.");
            if (UsbBox.Items.Count == 0) LanRadio.IsChecked = true;   // not on USB: connect over the network
        }
        catch (Exception ex)
        {
            AppendLog($"Network scan failed: {ex.Message}");
        }
        finally
        {
            ScanButton.IsEnabled = UsbRadio.IsEnabled;   // not while connected (it would probe our own generator)
            ConnectButton.IsEnabled = true;
        }
    }

    private void ScanUsb()
    {
        var found = Dg1022z.FindUsb().Select(r => new UsbDevice(r)).ToList();
        UsbBox.ItemsSource = found;
        if (found.Count > 0)
        {
            UsbBox.SelectedItem = found.FirstOrDefault(d => d.Resource == _settings.LastUsbResource) ?? found[0];
            AppendLog($"USB scan: found {found.Count} DG1000Z generator(s).");
        }
        else
        {
            AppendLog("USB scan: no free DG1000Z generator found (one already open in another app is not listed).");
        }
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (_wantConnected)
        {
            _wantConnected = false;
            _poll.Stop();
            await _gen.DisconnectAsync();
            AppendLog("Disconnected.");
            SetUi(false);
            return;
        }

        string resource;
        if (LanRadio.IsChecked == true)
        {
            string host = LanBox.Text.Trim();
            if (host.Length == 0) { AppendLog("Enter the generator's IP address first."); return; }
            resource = $"TCPIP0::{host}::INSTR";
        }
        else
        {
            resource = (UsbBox.SelectedItem as UsbDevice)?.Resource ?? "";
            if (resource.Length == 0) { AppendLog("No USB generator selected - press Scan USB + LAN."); return; }
        }

        ConnectButton.IsEnabled = false;
        SetStatus("Connecting...", Brushes.Orange);
        try
        {
            await _gen.ConnectAsync(resource);
            _lastResource = resource;
            _wantConnected = true;
            _failCount = 0;

            _settings.UseLan = LanRadio.IsChecked == true;
            if (_settings.UseLan) _settings.LanAddress = LanBox.Text.Trim();
            else _settings.LastUsbResource = resource;
            _settings.Save();

            AppendLog($"Connected: {_gen.Idn}");
            SetUi(true);
            await RefreshAllAsync();
            await Mod.ReadAsync();
            _poll.Start();
        }
        catch (Exception ex)
        {
            AppendLog($"Connect failed: {ex.Message}");
            SetUi(false);
        }
        finally
        {
            ConnectButton.IsEnabled = true;
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAllAsync();

    private async void FrontPanelBox_Changed(object sender, RoutedEventArgs e)
    {
        bool paused = FrontPanelBox.IsChecked == true;
        Ch1.IsEnabled = Ch2.IsEnabled = !paused && _gen.IsConnected;
        if (paused)
        {
            AppendLog("Polling paused. Press Help on the generator to unlock its front panel.");
        }
        else
        {
            AppendLog("Polling resumed - reading the generator's settings.");
            await RefreshAllAsync();
        }
    }

    private async Task RefreshAllAsync()
    {
        try
        {
            await Ch1.RefreshAsync();
            await Ch2.RefreshAsync();
        }
        catch (Exception ex)
        {
            AppendLog($"Read failed: {ex.Message}");
        }
    }

    /// <summary>Keeps the panels in step with the front panel, detects dropouts and reconnects.</summary>
    private async void Poll_Tick(object? sender, EventArgs e)
    {
        if (_polling) return;
        _polling = true;
        try
        {
            if (_gen.IsConnected && _gen.IsBusy)
            {
                // Arbitrary waveform upload in progress: nothing else may be sent.
            }
            else if (_gen.IsConnected && FrontPanelBox.IsChecked == true)
            {
                // Paused: any command would put the generator back into remote mode.
            }
            else if (_gen.IsConnected)
            {
                try
                {
                    await Ch1.RefreshAsync();
                    await Ch2.RefreshAsync();
                    _failCount = 0;
                }
                catch (Exception ex)
                {
                    // One miss can be a busy instrument; two in a row is a dropout.
                    if (++_failCount >= 2)
                    {
                        await _gen.DisconnectAsync();
                        AppendLog($"Connection lost ({ex.Message}). Will keep trying to reconnect...");
                        SetUi(false, keepWanted: true);
                        _nextReconnect = DateTime.Now;
                    }
                }
            }
            else if (_wantConnected && _lastResource != null && DateTime.Now >= _nextReconnect)
            {
                _nextReconnect = DateTime.Now.AddSeconds(3);
                SetStatus("Reconnecting...", Brushes.Orange);
                try
                {
                    await _gen.ConnectAsync(_lastResource);
                    _failCount = 0;
                    AppendLog("Reconnected.");
                    SetUi(true);
                    await RefreshAllAsync();
                }
                catch
                {
                    SetStatus("Connection lost - retrying", Brushes.Red);
                }
            }
        }
        finally { _polling = false; }
    }

    private void SetUi(bool connected, bool keepWanted = false)
    {
        bool paused = FrontPanelBox.IsChecked == true;
        Ch1.IsEnabled = connected && !paused;
        Ch2.IsEnabled = connected && !paused;
        RefreshButton.IsEnabled = connected;
        SendButton.IsEnabled = connected;
        CommandBox.IsEnabled = connected;

        bool busy = connected || keepWanted;
        ConnectButton.Content = busy ? "Disconnect" : "Connect";
        UsbRadio.IsEnabled = LanRadio.IsEnabled = UsbBox.IsEnabled = LanBox.IsEnabled = ScanButton.IsEnabled = !busy;

        if (connected)
        {
            SetStatus($"Connected ({(_gen.IsLan ? "LAN" : "USB")})", Brushes.LimeGreen);
            string mem = _gen.Has16M ? "16 Mpts (option installed)" : "2 Mpts (standard)";
            string[] idn = _gen.Idn.Split(',');
            string model = idn.Length > 1 ? $"Rigol {idn[1].Trim()}" : _gen.Idn;
            string serial = idn.Length > 2 ? idn[2].Trim() : "?";
            string fw = idn.Length > 3 ? idn[3].Trim() : "?";
            string link = _gen.IsLan ? $"LAN {LanBox.Text.Trim()}" : "USB";
            InfoText.Text = $"{model}     Serial: {serial}     Firmware: {fw}     Arb memory: {mem}     Connection: {link}";
        }
        else if (keepWanted)
        {
            SetStatus("Connection lost - retrying", Brushes.Red);
        }
        else
        {
            SetStatus("Disconnected", Brushes.Gray);
            InfoText.Text = "";
        }
    }

    private void SetStatus(string text, System.Windows.Media.Brush lamp)
    {
        StatusText.Text = text;
        StatusLamp.Fill = lamp;
    }

    // ---------------- Console ----------------

    private async void Send_Click(object sender, RoutedEventArgs e) => await SendCommandAsync();

    private async void CommandBox_KeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                await SendCommandAsync();
                break;
            case Key.Up when _history.Count > 0:
                _historyIndex = Math.Max(0, _historyIndex - 1);
                CommandBox.Text = _history[_historyIndex];
                CommandBox.CaretIndex = CommandBox.Text.Length;
                e.Handled = true;
                break;
            case Key.Down when _history.Count > 0:
                _historyIndex = Math.Min(_history.Count, _historyIndex + 1);
                CommandBox.Text = _historyIndex < _history.Count ? _history[_historyIndex] : "";
                CommandBox.CaretIndex = CommandBox.Text.Length;
                e.Handled = true;
                break;
        }
    }

    private async Task SendCommandAsync()
    {
        string cmd = CommandBox.Text.Trim();
        if (cmd.Length == 0 || !_gen.IsConnected) return;

        if (_history.Count == 0 || _history[^1] != cmd) _history.Add(cmd);
        _historyIndex = _history.Count;
        CommandBox.Clear();

        AppendLog("> " + cmd);
        try
        {
            if (cmd.Contains('?'))
                AppendLog("< " + await _gen.QueryAsync(cmd));
            else
                await _gen.WriteAsync(cmd);
        }
        catch (TimeoutException)
        {
            AppendLog("< (timeout - no reply. Check :SYST:ERR?)");
        }
        catch (Exception ex)
        {
            AppendLog("! " + ex.Message);
        }
        await RefreshAllAsync(); // the command may have changed settings
    }

    private void ClearLog_Click(object sender, RoutedEventArgs e) => LogBox.Clear();

    private void SaveLog_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Save log",
            Filter = "Text file (*.txt)|*.txt",
            FileName = $"DG1022Z-log-{DateTime.Now:yyyy-MM-dd_HHmm}.txt"
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            System.IO.File.WriteAllText(dlg.FileName, LogBox.Text);
            AppendLog($"Log saved to {dlg.FileName}");
        }
        catch (Exception ex) { AppendLog("Could not save the log: " + ex.Message); }
    }

    private void AppendLog(string msg)
    {
        LogBox.AppendText($"{DateTime.Now:HH:mm:ss}  {msg}{Environment.NewLine}");
        LogBox.ScrollToEnd();
    }

    // ---------------- Preview plot ----------------

    private void SetupPlot()
    {
        var plt = Preview.Plot;
        plt.FigureBackground.Color = ScottPlot.Color.FromHex("#1E1E1E");
        plt.DataBackground.Color = ScottPlot.Color.FromHex("#111111");
        plt.Axes.Color(ScottPlot.Color.FromHex("#C8C8C8"));
        plt.Grid.MajorLineColor = ScottPlot.Color.FromHex("#333333");
        plt.Legend.BackgroundColor = ScottPlot.Color.FromHex("#222222");
        plt.Legend.FontColor = ScottPlot.Color.FromHex("#DDDDDD");
        plt.Legend.OutlineColor = ScottPlot.Color.FromHex("#555555");
        plt.Title("Output preview (from generator settings)");
        plt.YLabel("Volts");
        Preview.Refresh();
    }

    private void UpdatePreview()
    {
        var plt = Preview.Plot;
        plt.Clear();

        var s1 = Ch1.State;
        var s2 = Ch2.State;

        // Time window: two cycles of the slower channel, unless the other one is so much
        // faster (> 50x) that it would be an unreadable smear - then follow the faster one.
        _arbShapes.TryGetValue(1, out var arb1);
        _arbShapes.TryGetValue(2, out var arb2);
        double f1 = EffectiveFrequency(s1, arb1), f2 = EffectiveFrequency(s2, arb2);

        double slow = double.MaxValue, fast = 0;
        foreach (var (s, f) in new[] { (s1, f1), (s2, f2) })
        {
            if (!IsPeriodic(s.Shape) || f <= 0) continue;
            slow = Math.Min(slow, f);
            fast = Math.Max(fast, f);
        }
        double window;
        if (fast == 0) window = 1e-3;
        else if (fast / slow > 50) window = 2.0 / fast;
        else window = 2.0 / slow;

        (double scale, string unit) = window < 1e-3 ? (1e6, "µs") : window < 1 ? (1e3, "ms") : (1.0, "s");

        // At least ~50 points per cycle of the fastest channel.
        int n = (int)Math.Clamp(Math.Ceiling(window * fast * 50), 2000, 200_000);
        double dt = window / n;

        AddTrace(plt, s1, f1, arb1, "CH1", ChannelPanel.Ch1Color, n, dt, scale);
        AddTrace(plt, s2, f2, arb2, "CH2", ChannelPanel.Ch2Color, n, dt, scale);

        plt.XLabel($"Time ({unit})");
        plt.ShowLegend();
        plt.Axes.AutoScale();
        Preview.Refresh();
    }

    private static bool IsPeriodic(WaveShape w) =>
        w is WaveShape.Sine or WaveShape.Square or WaveShape.Ramp or WaveShape.Pulse or WaveShape.Arb;

    /// <summary>Repeat rate. In sample-rate mode an arbitrary waveform repeats every (points / sample rate).</summary>
    private static double EffectiveFrequency(ChannelState s, double[]? arb)
    {
        if (s.Shape == WaveShape.Arb && s.SampleRateMode)
            return arb is { Length: > 0 } && s.SampleRate > 0 ? s.SampleRate / arb.Length : 0;
        return s.Frequency;
    }

    private static void AddTrace(ScottPlot.Plot plt, ChannelState s, double freq, double[]? arb, string name,
                                 System.Windows.Media.Color c, int n, double dt, double scale)
    {
        if (s.Shape == WaveShape.Other) return;                  // built-in shapes we can't draw
        if (s.Shape == WaveShape.Arb && arb == null) return;     // uploaded before this session

        var ys = new double[n];
        var rng = new Random(name.GetHashCode());
        double half = s.Amplitude / 2;
        double duty = Math.Clamp(s.Duty / 100.0, 0, 1);

        for (int i = 0; i < n; i++)
        {
            double t = i * dt;
            double p = freq * t + (s.SampleRateMode ? 0 : s.Phase / 360.0);
            p -= Math.Floor(p); // position within the cycle, 0..1

            ys[i] = s.Shape switch
            {
                WaveShape.Sine => s.Offset + half * Math.Sin(2 * Math.PI * p),
                WaveShape.Square or WaveShape.Pulse => s.Offset + (p < duty ? half : -half),
                WaveShape.Ramp => s.Offset + half * Ramp(p, duty),
                WaveShape.Noise => s.Offset + half * Math.Clamp(Gaussian(rng) / 3.0, -1, 1),
                WaveShape.DC => s.Offset,
                WaveShape.Arb => s.Offset + half * arb![Math.Min(arb!.Length - 1, (int)(p * arb!.Length))],
                _ => 0
            };
        }

        var sig = plt.Add.Signal(ys, dt * scale);
        // Output off: same color, faded. (Dashed lines turn into stripes on dense waveforms.)
        sig.Color = new ScottPlot.Color(c.R, c.G, c.B, s.Output ? (byte)255 : (byte)110);
        sig.LineWidth = s.Output ? 2 : 1.5f;
        string mode = s.RunMode.Length > 0 ? $", {s.RunMode} not drawn" : "";
        sig.LegendText = (s.Output ? $"{name} (ON" : $"{name} (off") + mode + ")";
    }

    /// <summary>Ramp from -1 up to +1 over the symmetry fraction, then back down.</summary>
    private static double Ramp(double p, double sym)
    {
        if (sym <= 0) return 1 - 2 * p;
        if (sym >= 1) return -1 + 2 * p;
        return p < sym ? -1 + 2 * p / sym : 1 - 2 * (p - sym) / (1 - sym);
    }

    private static double Gaussian(Random r)
    {
        double u1 = 1.0 - r.NextDouble(), u2 = r.NextDouble();
        return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }

    // ---------------- Menu / shutdown ----------------

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private void About_Click(object sender, RoutedEventArgs e) =>
        new AboutWindow(_gen) { Owner = this }.ShowDialog();

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _poll.Stop();
        _settings.Save();
        _gen.Dispose(); // outputs are left as they are on purpose
    }
}

/// <summary>A USB instrument as shown in the list: "DG1000Z generator - DG1ZAxxxxxxxxx".</summary>
public sealed class UsbDevice
{
    public string Resource { get; }
    public UsbDevice(string resource) { Resource = resource; }

    public override string ToString()
    {
        // USB0::0x1AB1::0x0642::DG1ZAxxxxxxxxx::INSTR
        string[] p = Resource.Split("::");
        string serial = p.Length > 3 ? p[3] : Resource;
        string kind = serial.ToUpperInvariant() switch
        {
            var s when s.StartsWith("DG1Z") => "DG1000Z generator",
            var s when s.StartsWith("DS1Z") => "DS1000Z scope",
            var s when s.StartsWith("DP8") => "DP800 power supply",
            _ => "Rigol instrument"
        };
        return $"{kind} - {serial}";
    }
}
