// Rigol DG1022Z Control - ModPanel.xaml.cs
// Stage 4: modulation (AM, FM, PM, ASK, FSK, PSK, PWM), frequency sweep and burst.
// Each setting is described once in a table; the panel builds its controls from that,
// and uses the same table to send settings and read them back.
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace Rigol_DG1022Z_Control;

public enum FieldKind { Number, Integer, Choice, Toggle }

/// <summary>One setting: label, SCPI path under :SOURn:, and how to show it.</summary>
public sealed class FieldDef
{
    public string Label = "";
    public string Path = "";          // e.g. "AM:DEPT" -> ":SOUR1:AM:DEPT 50" / ":SOUR1:AM:DEPT?"
    public FieldKind Kind;
    public string Unit = "";
    public (string Text, string Code)[] Choices = Array.Empty<(string, string)>();
    public string Tip = "";
}

public partial class ModPanel : UserControl
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // ---------------- The settings table ----------------

    private static FieldDef Num(string label, string path, string unit, string tip = "") =>
        new() { Label = label, Path = path, Kind = FieldKind.Number, Unit = unit, Tip = tip };
    private static FieldDef Int(string label, string path, string tip = "") =>
        new() { Label = label, Path = path, Kind = FieldKind.Integer, Tip = tip };
    private static FieldDef Pick(string label, string path, string tip, params (string, string)[] choices) =>
        new() { Label = label, Path = path, Kind = FieldKind.Choice, Choices = choices, Tip = tip };
    private static FieldDef Tog(string label, string path, string tip = "") =>
        new() { Label = label, Path = path, Kind = FieldKind.Toggle, Tip = tip };

    private static readonly (string, string)[] Sources = { ("Internal", "INT"), ("External (rear input)", "EXT") };
    private static readonly (string, string)[] Shapes =
        { ("Sine", "SIN"), ("Square", "SQU"), ("Triangle", "TRI"), ("Ramp up", "RAMP"), ("Ramp down", "NRAM"), ("Noise", "NOIS"), ("Arbitrary", "USER") };
    private static readonly (string, string)[] Polarities = { ("Positive", "POS"), ("Negative", "NEG") };
    private static readonly (string, string)[] TriggerChoices = { ("Internal", "INT"), ("External (rear input)", "EXT"), ("Manual (button)", "MAN") };

    private const string SrcTip = "Internal: the generator makes the modulating signal. External: it comes in at the rear Mod/Trig/FSK/Sync connector.";

    private static readonly string[] ModTypes = { "AM", "FM", "PM", "ASK", "FSK", "PSK", "PWM" };

    private static readonly Dictionary<string, FieldDef[]> ModFields = new()
    {
        ["AM"] = new[]
        {
            Pick("Source", "AM:SOUR", SrcTip, Sources),
            Pick("Modulating shape", "AM:INT:FUNC", "", Shapes),
            Num("Modulating freq.", "AM:INT:FREQ", "Hz", "2 mHz to 1 MHz"),
            Num("Depth", "AM:DEPT", "%", "0 to 120 %"),
            Tog("Suppress carrier (DSB-SC)", "AM:DSSC"),
        },
        ["FM"] = new[]
        {
            Pick("Source", "FM:SOUR", SrcTip, Sources),
            Pick("Modulating shape", "FM:INT:FUNC", "", Shapes),
            Num("Modulating freq.", "FM:INT:FREQ", "Hz", "2 mHz to 1 MHz"),
            Num("Deviation", "FM:DEV", "Hz", "How far the frequency swings each way. Limited by the carrier frequency."),
        },
        ["PM"] = new[]
        {
            Pick("Source", "PM:SOUR", SrcTip, Sources),
            Pick("Modulating shape", "PM:INT:FUNC", "", Shapes),
            Num("Modulating freq.", "PM:INT:FREQ", "Hz", "2 mHz to 1 MHz"),
            Num("Deviation", "PM:DEV", "°", "0 to 360°"),
        },
        ["ASK"] = new[]
        {
            Pick("Source", "ASK:SOUR", SrcTip, Sources),
            Num("Key rate", "ASK:INT:RATE", "Hz", "How often it switches, 2 mHz to 1 MHz"),
            Num("Keyed amplitude", "ASK:AMPL", "Vpp", "The second amplitude it switches to"),
            Pick("Polarity", "ASK:POL", "", Polarities),
        },
        ["FSK"] = new[]
        {
            Pick("Source", "FSK:SOUR", SrcTip, Sources),
            Num("Key rate", "FSK:INT:RATE", "Hz", "How often it switches, 2 mHz to 1 MHz"),
            Num("Hop frequency", "FSK:FREQ", "Hz", "The second frequency it switches to"),
            Pick("Polarity", "FSK:POL", "", Polarities),
        },
        ["PSK"] = new[]
        {
            Pick("Source", "PSK:SOUR", SrcTip, Sources),
            Num("Key rate", "PSK:INT:RATE", "Hz", "How often it switches, 2 mHz to 1 MHz"),
            Num("Phase", "PSK:PHAS", "°", "The phase it jumps to, 0 to 360°"),
            Pick("Polarity", "PSK:POL", "", Polarities),
        },
        ["PWM"] = new[]
        {
            Pick("Source", "PWM:SOUR", SrcTip, Sources),
            Pick("Modulating shape", "PWM:INT:FUNC", "", Shapes),
            Num("Modulating freq.", "PWM:INT:FREQ", "Hz", "2 mHz to 1 MHz"),
            Num("Duty deviation", "PWM:DEV:DCYC", "%", "How far the duty cycle swings each way"),
        },
    };

    private static readonly FieldDef[] SweepFields =
    {
        Num("Start frequency", "FREQ:STAR", "Hz"),
        Num("Stop frequency", "FREQ:STOP", "Hz", "Lower than Start sweeps downwards"),
        Num("Sweep time", "SWE:TIME", "s", "1 ms to 500 s"),
        Pick("Sweep type", "SWE:SPAC", "", ("Linear", "LIN"), ("Logarithmic", "LOG"), ("Steps", "STE")),
        Int("Steps", "SWE:STEP", "Only used when Sweep type is Steps: 2 to 1024"),
        Num("Hold at start", "SWE:HTIM:STAR", "s", "Stays at the start frequency this long, 0 to 500 s"),
        Num("Hold at stop", "SWE:HTIM", "s", "Stays at the stop frequency this long, 0 to 500 s"),
        Num("Return time", "SWE:RTIM", "s", "Time to glide back from stop to start, 0 to 500 s"),
        Pick("Trigger", "SWE:TRIG:SOUR", "Internal: sweeps over and over. Manual: one sweep each time you press Trigger now.", TriggerChoices),
    };

    private static readonly FieldDef[] BurstFields =
    {
        Pick("Burst type", "BURS:MODE", "N cycles: a set number of cycles each time. Infinite: runs on from the trigger. Gated: on while the rear input says so.",
             ("N cycles", "TRIG"), ("Infinite", "INF"), ("Gated", "GAT")),
        Int("Cycles", "BURS:NCYC", "Cycles in each burst (N cycles type)"),
        Num("Burst period", "BURS:INT:PER", "s", "Time from one burst to the next, with Internal trigger. The generator lengthens it if the cycles don't fit."),
        Num("Start phase", "BURS:PHAS", "°", "Where in the cycle each burst starts, 0 to 360°"),
        Num("Delay", "BURS:TDEL", "s", "Wait after the trigger before the burst starts"),
        Pick("Trigger", "BURS:TRIG:SOUR", "Internal only works with N cycles. Gated needs External.", TriggerChoices),
        Pick("Gate polarity", "BURS:GATE:POL", "Gated type only", ("Normal (on when high)", "NORM"), ("Inverted (on when low)", "INV")),
    };

    // ---------------- State ----------------

    public Dg1022z? Gen { get; set; }
    public event Action<string>? Log;
    /// <summary>Raised after settings were applied, so the channel panel can refresh.</summary>
    public event Action<int>? Applied;

    private FieldDef[] _fields = Array.Empty<FieldDef>();
    private readonly Dictionary<FieldDef, FrameworkElement> _controls = new();
    private bool _loading;

    private int Ch => ChannelBox.SelectedIndex + 1;

    private string Mode => ModRadio.IsChecked == true ? "MOD" : SweepRadio.IsChecked == true ? "SWEEP"
                         : BurstRadio.IsChecked == true ? "BURST" : "OFF";

    public ModPanel()
    {
        InitializeComponent();
        _loading = true;
        ChannelBox.ItemsSource = new[] { "CH1", "CH2" };
        ChannelBox.SelectedIndex = 0;
        ModTypeBox.ItemsSource = ModTypes;
        ModTypeBox.SelectedIndex = 0;
        _loading = false;
        ShowFields();
    }

    // ---------------- Building the field list ----------------

    private void ShowFields()
    {
        TypeRow.Visibility = Mode == "MOD" ? Visibility.Visible : Visibility.Collapsed;
        TriggerButton.IsEnabled = Mode is "SWEEP" or "BURST";

        _fields = Mode switch
        {
            "MOD" => ModFields[ModTypes[Math.Max(0, ModTypeBox.SelectedIndex)]],
            "SWEEP" => SweepFields,
            "BURST" => BurstFields,
            _ => Array.Empty<FieldDef>()
        };

        HintText.Text = Mode switch
        {
            "OFF" => "The channel plays its waveform continuously, as set in its panel on the left. Apply turns modulation, sweep and burst off.",
            "MOD" when ModTypeBox.SelectedItem as string == "PWM" => "PWM works only with a Pulse waveform on this channel.",
            "MOD" => "The channel's waveform (sine, square, ramp or arbitrary) is the carrier.",
            "SWEEP" => "Sweeps the channel's waveform (sine, square, ramp or arbitrary) from Start to Stop frequency.",
            _ => "Plays the channel's waveform in bursts. Works with sine, square, ramp, pulse and arbitrary; Gated also with noise.",
        };

        FieldGrid.Children.Clear();
        FieldGrid.RowDefinitions.Clear();
        _controls.Clear();

        for (int r = 0; r < _fields.Length; r++)
        {
            var f = _fields[r];
            FieldGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            FrameworkElement ctl = f.Kind switch
            {
                FieldKind.Choice => new ComboBox
                {
                    ItemsSource = f.Choices.Select(c => c.Text).ToList(),
                    SelectedIndex = 0,
                    Margin = new Thickness(0, 3, 0, 3)
                },
                FieldKind.Toggle => new CheckBox
                {
                    Content = f.Label, Foreground = System.Windows.Media.Brushes.White,
                    Margin = new Thickness(0, 5, 0, 5)
                },
                _ => MakeTextBox(f),
            };
            if (f.Tip.Length > 0) ctl.ToolTip = f.Tip;
            Grid.SetRow(ctl, r);
            Grid.SetColumn(ctl, 1);
            FieldGrid.Children.Add(ctl);
            _controls[f] = ctl;

            if (f.Kind != FieldKind.Toggle)
            {
                var lbl = new TextBlock { Text = f.Label, Style = (Style)Resources["Lbl"] };
                if (f.Tip.Length > 0) lbl.ToolTip = f.Tip;
                Grid.SetRow(lbl, r);
                FieldGrid.Children.Add(lbl);
            }
        }
    }

    private TextBox MakeTextBox(FieldDef f)
    {
        var tb = new TextBox
        {
            Margin = new Thickness(0, 3, 0, 3), Padding = new Thickness(4, 2, 4, 2),
            FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 13,
            BorderBrush = System.Windows.Media.Brushes.Gray
        };
        PendingStyle.Attach(tb);
        PendingStyle.Update(tb);
        tb.KeyDown += async (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; await SendOneAsync(f, tb); }
            else if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; tb.Text = tb.Tag as string ?? ""; }
        };
        return tb;
    }

    /// <summary>Enter in a box: send just that setting, then show what the generator kept.</summary>
    private async Task SendOneAsync(FieldDef f, TextBox tb)
    {
        if (!EngNumber.TryParse(tb.Text, out double v))
        {
            StatusText.Text = $"\"{tb.Text}\" in {f.Label} isn't a number.";
            return;
        }
        if (f.Kind == FieldKind.Integer) v = Math.Round(v);
        if (!Ready) { StatusText.Text = "Not connected - the value will be sent when you press Apply."; return; }
        int ch = Ch;
        try
        {
            await Gen!.WriteAsync($":SOUR{ch}:{f.Path} {v.ToString("G10", Inv)}");
            string? err;
            while ((err = await Gen.GetErrorAsync()) != null)
                Log?.Invoke($"CH{ch}: generator reported {err}");
            string r = (await Gen.QueryAsync($":SOUR{ch}:{f.Path}?")).Trim();
            if (double.TryParse(r, NumberStyles.Float, Inv, out double got)
                && Math.Abs(got - v) > Math.Max(1e-12, Math.Abs(v) * 1e-6))
                Log?.Invoke($"CH{ch}: generator limited {f.Label.ToLower()} to {Show(got, f.Unit)}");
            SetControl(f, r);
            StatusText.Text = $"CH{ch}: {f.Label} set to {tb.Text}.";
        }
        catch (Exception ex) { StatusText.Text = $"Couldn't set {f.Label}: {ex.Message}"; }
    }

    // ---------------- Events ----------------

    private async void ChannelBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        await ReadAsync();
    }

    private async void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || FieldGrid == null) return;
        ShowFields();
        await LoadFieldsAsync(); // show what the generator has for this mode (nothing is changed yet)
    }

    private async void ModTypeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || FieldGrid == null) return;
        ShowFields();
        await LoadFieldsAsync();
    }

    private async void Read_Click(object sender, RoutedEventArgs e) => await ReadAsync();

    // ---------------- Reading ----------------

    private bool Ready => Gen is { IsConnected: true, IsBusy: false };

    private static bool IsOn(string reply) => reply.Trim().ToUpperInvariant() is "ON" or "1";

    /// <summary>Finds which mode the channel is in, then loads that mode's settings.</summary>
    public async Task ReadAsync()
    {
        if (!Ready) return;
        try
        {
            int ch = Ch;
            bool mod = IsOn(await Gen!.QueryAsync($":SOUR{ch}:MOD?"));
            bool swp = !mod && IsOn(await Gen.QueryAsync($":SOUR{ch}:SWE:STAT?"));
            bool bst = !mod && !swp && IsOn(await Gen.QueryAsync($":SOUR{ch}:BURS:STAT?"));

            _loading = true;
            if (mod)
            {
                string t = (await Gen.QueryAsync($":SOUR{ch}:MOD:TYP?")).Trim().ToUpperInvariant();
                int i = Array.FindIndex(ModTypes, m => t.StartsWith(m));
                ModTypeBox.SelectedIndex = Math.Max(0, i);
                ModRadio.IsChecked = true;
            }
            else if (swp) SweepRadio.IsChecked = true;
            else if (bst) BurstRadio.IsChecked = true;
            else OffRadio.IsChecked = true;
            _loading = false;

            ShowFields();
            await LoadFieldsAsync();
            StatusText.Text = $"CH{ch} is in {Describe()} mode on the generator.";
        }
        catch (Exception ex)
        {
            _loading = false;
            StatusText.Text = "Read failed: " + ex.Message;
        }
    }

    private string Describe() => Mode switch
    {
        "MOD" => $"{ModTypeBox.SelectedItem} modulation",
        "SWEEP" => "sweep",
        "BURST" => "burst",
        _ => "normal (continuous)"
    };

    /// <summary>Fills the controls with the generator's current values for the fields shown.</summary>
    private async Task LoadFieldsAsync()
    {
        if (!Ready) return;
        int ch = Ch;
        foreach (var f in _fields)
        {
            try
            {
                string r = (await Gen!.QueryAsync($":SOUR{ch}:{f.Path}?")).Trim().Trim('"');
                SetControl(f, r);
            }
            catch (Exception ex)
            {
                Log?.Invoke($"CH{ch}: couldn't read {f.Label} ({ex.Message})");
            }
        }
    }

    private void SetControl(FieldDef f, string reply)
    {
        var ctl = _controls[f];
        string up = reply.ToUpperInvariant();
        switch (f.Kind)
        {
            case FieldKind.Choice:
                int i = Array.FindIndex(f.Choices, c => up.StartsWith(c.Code) || c.Code.StartsWith(up));
                if (i >= 0) ((ComboBox)ctl).SelectedIndex = i;
                break;
            case FieldKind.Toggle:
                ((CheckBox)ctl).IsChecked = IsOn(reply);
                break;
            case FieldKind.Integer:
                PendingStyle.Show((TextBox)ctl, double.TryParse(reply, NumberStyles.Float, Inv, out double n) ? ((long)n).ToString(Inv) : reply);
                break;
            default:
                PendingStyle.Show((TextBox)ctl, double.TryParse(reply, NumberStyles.Float, Inv, out double v) ? Show(v, f.Unit) : reply);
                break;
        }
    }

    private static string Show(double v, string unit) =>
        unit is "%" or "°" ? EngNumber.Plain(v, unit) : EngNumber.Format(v, unit);

    // ---------------- Applying ----------------

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (Gen is not { IsConnected: true }) { Log?.Invoke("Connect to the generator first."); return; }
        if (Gen.IsBusy) return;
        int ch = Ch;

        // Read and check every box before sending anything.
        var values = new List<(FieldDef f, string scpi, double? num)>();
        foreach (var f in _fields)
        {
            var ctl = _controls[f];
            switch (f.Kind)
            {
                case FieldKind.Choice:
                    values.Add((f, f.Choices[Math.Max(0, ((ComboBox)ctl).SelectedIndex)].Code, null));
                    break;
                case FieldKind.Toggle:
                    values.Add((f, ((CheckBox)ctl).IsChecked == true ? "ON" : "OFF", null));
                    break;
                default:
                    string text = ((TextBox)ctl).Text;
                    if (!EngNumber.TryParse(text, out double v))
                    {
                        StatusText.Text = $"\"{text}\" in {f.Label} isn't a number.";
                        return;
                    }
                    if (f.Kind == FieldKind.Integer) v = Math.Round(v);
                    values.Add((f, v.ToString("G10", Inv), v));
                    break;
            }
        }

        ApplyButton.IsEnabled = false;
        try
        {
            Log?.Invoke($"CH{ch}: applying {Describe()}...");
            switch (Mode)
            {
                case "OFF":
                    await Gen.WriteAsync($":SOUR{ch}:MOD OFF");
                    await Gen.WriteAsync($":SOUR{ch}:SWE:STAT OFF");
                    await Gen.WriteAsync($":SOUR{ch}:BURS:STAT OFF");
                    break;
                case "MOD":
                    await Gen.WriteAsync($":SOUR{ch}:MOD:TYP {ModTypeBox.SelectedItem}");
                    await Gen.WriteAsync($":SOUR{ch}:MOD ON");
                    break;
                case "SWEEP":
                    await Gen.WriteAsync($":SOUR{ch}:SWE:STAT ON");
                    break;
                case "BURST":
                    await Gen.WriteAsync($":SOUR{ch}:BURS:STAT ON");
                    break;
            }

            foreach (var (f, scpi, _) in values)
                await Gen.WriteAsync($":SOUR{ch}:{f.Path} {scpi}");

            string? err;
            while ((err = await Gen.GetErrorAsync()) != null)
                Log?.Invoke($"CH{ch}: generator reported {err}");

            // The generator clamps out-of-range numbers without an error: compare with what it kept.
            foreach (var (f, _, num) in values)
            {
                string r = (await Gen.QueryAsync($":SOUR{ch}:{f.Path}?")).Trim();
                if (num is double asked && double.TryParse(r, NumberStyles.Float, Inv, out double got)
                    && Math.Abs(got - asked) > Math.Max(1e-12, Math.Abs(asked) * 1e-6))
                    Log?.Invoke($"CH{ch}: generator limited {f.Label.ToLower()} to {Show(got, f.Unit)}");
                SetControl(f, r);
            }

            StatusText.Text = $"CH{ch}: {Describe()} applied.";
            Log?.Invoke($"CH{ch}: {Describe()} applied.");
            Applied?.Invoke(ch);
        }
        catch (Exception ex)
        {
            StatusText.Text = "Apply failed: " + ex.Message;
            Log?.Invoke($"CH{ch}: apply failed - {ex.Message}");
        }
        finally { ApplyButton.IsEnabled = true; }
    }

    private async void Trigger_Click(object sender, RoutedEventArgs e)
    {
        if (!Ready) return;
        int ch = Ch;
        string what = Mode == "SWEEP" ? "sweep" : "burst";
        string node = Mode == "SWEEP" ? "SWE" : "BURS";
        try
        {
            // Ask the generator rather than trusting the screen: the setting may not be applied yet.
            bool modeOn = IsOn(await Gen!.QueryAsync(Mode == "SWEEP" ? $":SOUR{ch}:SWE:STAT?" : $":SOUR{ch}:BURS:STAT?"));
            string src = (await Gen.QueryAsync($":SOUR{ch}:{node}:TRIG:SOUR?")).Trim().ToUpperInvariant();
            if (!modeOn || !src.StartsWith("MAN"))
            {
                StatusText.Text = !modeOn
                    ? $"CH{ch} isn't in {what} mode yet. Press Apply first."
                    : $"Trigger now only works when CH{ch}'s {what} Trigger is Manual. Set it to Manual and press Apply.";
                return;
            }
            if (!IsOn(await Gen.QueryAsync($":OUTP{ch}?")))
            {
                StatusText.Text = $"CH{ch}'s output is off - turn it on first, then press Trigger now.";
                return;
            }

            await Gen.WriteAsync($":SOUR{ch}:{node}:TRIG");
            string? err;
            bool bad = false;
            while ((err = await Gen.GetErrorAsync()) != null) { bad = true; Log?.Invoke($"CH{ch}: generator reported {err}"); }
            StatusText.Text = bad ? "The generator didn't accept the trigger - see the log." : $"CH{ch}: one {what} triggered.";
            if (!bad) Log?.Invoke($"CH{ch}: manual {what} trigger sent.");
        }
        catch (Exception ex) { Log?.Invoke($"CH{ch}: trigger failed - {ex.Message}"); }
    }
}
