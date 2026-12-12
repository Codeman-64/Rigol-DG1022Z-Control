// Rigol DG1022Z Control - Stage 1
// Copyright (C) 2026 T. Carter <codeman.tcarter@protonmail.com>
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Rigol_DG1022Z_Control;

public partial class ChannelPanel : UserControl
{
    private static readonly string[] ShapeNames =
        { "Sine", "Square", "Ramp", "Pulse", "Noise", "DC", "Arbitrary (uploaded)", "Other built-in (front panel)" };

    public static readonly Color Ch1Color = Color.FromRgb(0xE8, 0xC4, 0x00); // Rigol CH1 yellow
    public static readonly Color Ch2Color = Color.FromRgb(0x2F, 0xB5, 0xE8); // Rigol CH2 blue

    public int Channel { get; set; } = 1;
    public Dg1022z? Gen { get; set; }
    public ChannelState State { get; private set; } = new();

    /// <summary>Raised after the channel state has been read back from the generator.</summary>
    public event Action? StateChanged;
    /// <summary>Messages for the console log.</summary>
    public event Action<string>? Log;

    private bool _updating;
    private TextBox? _forceBox; // box just committed: show the read-back even though it has focus

    public ChannelPanel()
    {
        InitializeComponent();
        _updating = true;
        ShapeBox.ItemsSource = ShapeNames;
        LoadBox.ItemsSource = new[] { "High-Z", "50 Ω" };
        ShapeBox.SelectedIndex = 0;
        LoadBox.SelectedIndex = 0;
        _updating = false;
        foreach (var tb in new[] { FreqBox, AmpBox, OffsBox, PhaseBox, DutyBox, SrateBox })
            PendingStyle.Attach(tb);
        UpdateFieldVisibility();
    }

    private void UserControl_Loaded(object sender, RoutedEventArgs e)
    {
        HeaderText.Text = $"CH{Channel}";
        HeaderBorder.Background = new SolidColorBrush(Channel == 1 ? Ch1Color : Ch2Color);
    }

    // ---------------- Read back ----------------

    /// <summary>Reads the channel from the generator and updates the controls. Throws on I/O failure.</summary>
    public async Task RefreshAsync()
    {
        if (Gen is not { IsConnected: true }) return;
        State = await Gen.ReadChannelAsync(Channel);
        ShowState();
        StateChanged?.Invoke();
    }

    private void ShowState()
    {
        _updating = true;
        try
        {
            HeaderText.Text = State.RunMode.Length == 0 ? $"CH{Channel}" : $"CH{Channel}    ·    {State.RunMode}";
            ShapeBox.SelectedIndex = (int)State.Shape;
            LoadBox.SelectedIndex = State.HighZ ? 0 : 1;

            SetText(FreqBox, EngNumber.Format(State.Frequency, "Hz"));
            SetText(AmpBox, EngNumber.Format(State.Amplitude, "Vpp"));
            SetText(OffsBox, EngNumber.Format(State.Offset, "V"));
            SetText(PhaseBox, EngNumber.Plain(State.Phase, "°"));
            SetText(DutyBox, EngNumber.Plain(State.Duty, "%"));
            SetText(SrateBox, EngNumber.Format(State.SampleRate, "Sa/s"));

            OutputButton.Content = State.Output ? $"CH{Channel} OUTPUT ON" : $"CH{Channel} OUTPUT OFF";
            OutputButton.Background = State.Output
                ? new SolidColorBrush(Channel == 1 ? Ch1Color : Ch2Color)
                : new SolidColorBrush(Color.FromRgb(0x44, 0x44, 0x44));
            OutputButton.Foreground = State.Output ? Brushes.Black : Brushes.White;

            UpdateFieldVisibility();
        }
        finally { _updating = false; }
    }

    /// <summary>Don't overwrite a box the user is typing in.</summary>
    private void SetText(TextBox tb, string text)
    {
        if (tb.IsKeyboardFocusWithin && tb != _forceBox) return;
        PendingStyle.Show(tb, text);
    }

    private void UpdateFieldVisibility()
    {
        var shape = (WaveShape)Math.Max(0, ShapeBox.SelectedIndex);

        bool srMode = shape == WaveShape.Arb && State.SampleRateMode;
        bool freq = shape is not (WaveShape.Noise or WaveShape.DC) && !srMode;
        bool amp = shape is not WaveShape.DC;
        bool phase = shape is WaveShape.Sine or WaveShape.Square or WaveShape.Ramp or WaveShape.Pulse
                     || (shape == WaveShape.Arb && !srMode);
        bool duty = shape is WaveShape.Square or WaveShape.Ramp or WaveShape.Pulse;

        Show(FreqLabel, FreqBox, freq);
        Show(AmpLabel, AmpBox, amp);
        Show(OffsLabel, OffsBox, true);
        Show(PhaseLabel, PhaseBox, phase);
        Show(DutyLabel, DutyBox, duty);
        Show(SrateLabel, SrateBox, srMode);
        DutyLabel.Text = shape == WaveShape.Ramp ? "Symmetry" : "Duty cycle";
    }

    private static void Show(UIElement label, UIElement box, bool visible)
    {
        var v = visible ? Visibility.Visible : Visibility.Collapsed;
        label.Visibility = v;
        box.Visibility = v;
    }

    // ---------------- User edits ----------------

    private async void ShapeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || Gen is not { IsConnected: true }) { UpdateFieldVisibility(); return; }

        var shape = (WaveShape)ShapeBox.SelectedIndex;
        if (shape == WaveShape.Other)
        {
            Log?.Invoke("Other built-in waveforms (Sinc, Gauss...) are picked on the generator's front panel for now.");
            ShowState(); // put the combo back
            return;
        }
        await RunAsync($"waveform {shape}", () => Gen.SetShapeAsync(Channel, shape));
    }

    private async void LoadBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || Gen is not { IsConnected: true }) return;
        bool highZ = LoadBox.SelectedIndex == 0;
        await RunAsync(highZ ? "load High-Z" : "load 50 Ω", () => Gen.SetHighZAsync(Channel, highZ));
    }

    private async void OutputButton_Click(object sender, RoutedEventArgs e)
    {
        if (Gen is not { IsConnected: true }) return;
        bool on = !State.Output;
        await RunAsync(on ? "output ON" : "output OFF", () => Gen.SetOutputAsync(Channel, on));
    }

    private async void Field_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox tb) return;
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await CommitAsync(tb);
            tb.SelectAll();
        }
        else if (e.Key == Key.Escape)
        {
            tb.Text = tb.Tag as string ?? "";
            PendingStyle.Update(tb);
            e.Handled = true;
        }
    }

    private async void Field_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox tb && tb.Text != (tb.Tag as string))
            await CommitAsync(tb);
    }

    private async Task CommitAsync(TextBox tb)
    {
        if (Gen is not { IsConnected: true }) return;
        if (tb.Text == (tb.Tag as string)) return; // nothing changed

        if (!EngNumber.TryParse(tb.Text, out double v))
        {
            Log?.Invoke($"CH{Channel}: can't read \"{tb.Text}\" as a number.");
            tb.Text = tb.Tag as string ?? "";
            return;
        }

        tb.Tag = tb.Text; // mark as committed so LostFocus doesn't send it twice
        PendingStyle.Update(tb);
        _forceBox = tb;
        var shape = State.Shape;
        if (tb == FreqBox) await RunAsync($"frequency {EngNumber.Format(v, "Hz")}", () => Gen.SetFrequencyAsync(Channel, v));
        else if (tb == AmpBox) await RunAsync($"amplitude {EngNumber.Format(v, "Vpp")}", () => Gen.SetAmplitudeAsync(Channel, v));
        else if (tb == OffsBox) await RunAsync($"offset {EngNumber.Format(v, "V")}", () => Gen.SetOffsetAsync(Channel, v));
        else if (tb == PhaseBox) await RunAsync($"phase {v}°", () => Gen.SetPhaseAsync(Channel, v));
        else if (tb == DutyBox) await RunAsync($"duty/symmetry {v}%", () => Gen.SetDutyAsync(Channel, shape, v));
        else if (tb == SrateBox) await RunAsync($"sample rate {EngNumber.Format(v, "Sa/s")}", () => Gen.SetSampleRateAsync(Channel, v));
        _forceBox = null;

        // The DG1022Z clamps out-of-range values without raising an error, so say so here.
        (double got, string name, string text)? check =
            tb == FreqBox  ? (State.Frequency, "frequency", EngNumber.Format(State.Frequency, "Hz")) :
            tb == AmpBox   ? (State.Amplitude, "amplitude", EngNumber.Format(State.Amplitude, "Vpp")) :
            tb == OffsBox  ? (State.Offset, "offset", EngNumber.Format(State.Offset, "V")) :
            tb == PhaseBox ? (State.Phase, "phase", EngNumber.Plain(State.Phase, "°")) :
            tb == DutyBox  ? (State.Duty, "duty/symmetry", EngNumber.Plain(State.Duty, "%")) :
            tb == SrateBox ? (State.SampleRate, "sample rate", EngNumber.Format(State.SampleRate, "Sa/s")) : null;
        if (check is { } c && Math.Abs(c.got - v) > Math.Max(1e-9, Math.Abs(v) * 1e-6))
            Log?.Invoke($"CH{Channel}: generator limited {c.name} to {c.text}");
    }

    /// <summary>Send a setting, check the error queue, then read the channel back
    /// (the generator clamps out-of-range values, so the read-back is the truth).</summary>
    private async Task RunAsync(string what, Func<Task> action)
    {
        if (Gen == null) return;
        try
        {
            Log?.Invoke($"CH{Channel}: {what}");
            await action();
            string? err = await Gen.GetErrorAsync();
            if (err != null) Log?.Invoke($"CH{Channel}: generator reported {err}");

            await RefreshAsync();
        }
        catch (Exception ex)
        {
            Log?.Invoke($"CH{Channel}: {what} failed - {ex.Message}");
        }
    }
}
