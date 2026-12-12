// Rigol DG1022Z Control - BuilderWindow.xaml.cs
// Stage 3: waveform builder - segments, mouse drawing, editing tools, undo/redo,
// and importing captures saved by Rigol DS1054Z Control.
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using ScottPlot;

namespace Rigol_DG1022Z_Control;

/// <summary>What the builder hands back to the Arbitrary tab.</summary>
public sealed class BuilderResult
{
    public double[] Data = Array.Empty<double>();
    public double? SampleRate;   // play point by point at this rate, if set
    public bool Volts;           // values are real volts: set amplitude/offset from them
    public string Name = "Waveform builder";
}

public partial class BuilderWindow : Window
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Fastest arbitrary-waveform sample rate the DG1022Z accepts (it clamps anything higher).</summary>
    public const double MaxSampleRate = 60e6;

    private double[] _data;
    private readonly int _maxPoints;
    private readonly List<double[]> _undo = new();
    private readonly List<double[]> _redo = new();
    private readonly List<Segment> _segments = new()
    {
        new Segment { Type = SegmentType.Ramp, Length = 1, P1 = -1, P2 = 1 },
        new Segment { Type = SegmentType.Hold, Length = 1, P1 = 1 },
        new Segment { Type = SegmentType.Exponential, Length = 2, P1 = 1, P2 = -1, P3 = 0.2 },
    };

    private ScottPlot.Plottables.Signal? _sig;
    private ScottPlot.Plottables.HorizontalSpan? _span;
    private int _selA = -1, _selB = -1;

    private bool _dragging;
    private int _lastIdx;
    private double _lastVal;
    private bool _haveAnchor;
    private bool _loadingSeg;
    private string _name = "Waveform builder";
    private string _cursorText = "";

    public BuilderResult? Result { get; private set; }

    public BuilderWindow(double[]? start, int maxPoints, double? sampleRate = null, bool volts = false)
    {
        InitializeComponent();
        _maxPoints = maxPoints;

        var types = Enum.GetValues<SegmentType>();
        AddTypeBox.ItemsSource = types;
        AddTypeBox.SelectedItem = SegmentType.Sine;
        SegTypeBox.ItemsSource = types;
        RefreshSegList(0);

        var plt = WavePlot.Plot;
        plt.FigureBackground.Color = ScottPlot.Color.FromHex("#1E1E1E");
        plt.DataBackground.Color = ScottPlot.Color.FromHex("#111111");
        plt.Axes.Color(ScottPlot.Color.FromHex("#C8C8C8"));
        plt.Grid.MajorLineColor = ScottPlot.Color.FromHex("#333333");
        plt.XLabel("Point");
        plt.YLabel("Value");

        if (sampleRate is > 0) SrateBox.Text = EngNumber.Format(sampleRate.Value, "Sa/s");
        VoltsBox.IsChecked = volts;

        _data = start is { Length: >= ArbWaveform.MinPoints } ? (double[])start.Clone() : Segment.Build(_segments, 8192);
        SetData(_data, fit: true);
        UpdateUndoButtons();
    }

    // ---------------- Data and plot ----------------

    private int N => _data.Length;
    private bool HasSel => _selA >= 0 && _selB > _selA;

    private void SetData(double[] d, bool fit)
    {
        _data = d;
        var plt = WavePlot.Plot;
        plt.Clear();
        _span = null;
        _sig = plt.Add.Signal(_data);
        _sig.Color = ScottPlot.Color.FromHex("#E8C400");
        _sig.LineWidth = 1.5f;
        if (HasSel && _selB < N) ShowSpan(); else { _selA = _selB = -1; }
        if (fit) FitView();
        PointsBox.Text = N.ToString(Inv);
        UpdateScopeText();
        UpdateStatus();
        WavePlot.Refresh();
    }

    private void Changed()
    {
        UpdateStatus();
        WavePlot.Refresh();
    }

    private void FitView()
    {
        double min = _data.Min(), max = _data.Max();
        double pad = (max - min) * 0.08;
        if (pad == 0) pad = Math.Max(1, Math.Abs(max) * 0.1);
        WavePlot.Plot.Axes.SetLimits(0, Math.Max(1, N - 1), min - pad, max + pad);
    }

    private void Fit_Click(object sender, RoutedEventArgs e) { FitView(); WavePlot.Refresh(); }

    private void UpdateStatus()
    {
        string sel = HasSel ? $"   |   Selected: {_selA:N0} – {_selB:N0} ({_selB - _selA + 1:N0} points)" : "";
        StatusText.Text = $"{_name}   |   {N:N0} points   |   min {_data.Min():G5}, max {_data.Max():G5}{sel}{_cursorText}";
    }

    private void UpdateScopeText() =>
        ScopeText.Text = HasSel
            ? $"Tools below work on the selection (points {_selA:N0} – {_selB:N0})."
            : "Nothing selected: tools work on the whole waveform. Use the Select tool to pick a range.";

    // ---------------- Undo / redo ----------------

    private int UndoLimit => (int)Math.Clamp(300_000_000L / Math.Max(1, (long)N * 8), 5, 50);

    private void PushUndo()
    {
        _undo.Add((double[])_data.Clone());
        while (_undo.Count > UndoLimit) _undo.RemoveAt(0);
        _redo.Clear();
        UpdateUndoButtons();
    }

    private void UpdateUndoButtons()
    {
        UndoButton.IsEnabled = _undo.Count > 0;
        RedoButton.IsEnabled = _redo.Count > 0;
        UndoButton.Content = _undo.Count > 0 ? $"Undo ({_undo.Count})" : "Undo";
        RedoButton.Content = _redo.Count > 0 ? $"Redo ({_redo.Count})" : "Redo";
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => Undo();
    private void Redo_Click(object sender, RoutedEventArgs e) => Redo();

    private void Undo()
    {
        if (_undo.Count == 0) return;
        _redo.Add(_data);
        var prev = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        SetData(prev, fit: prev.Length != N);
        UpdateUndoButtons();
    }

    private void Redo()
    {
        if (_redo.Count == 0) return;
        _undo.Add(_data);
        var next = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        SetData(next, fit: next.Length != N);
        UpdateUndoButtons();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return; // let text boxes keep their own Ctrl+Z
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z) { Undo(); e.Handled = true; }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Y) { Redo(); e.Handled = true; }
        else if (e.Key == Key.Escape) { _haveAnchor = false; e.Handled = true; }
    }

    // ---------------- Mouse tools ----------------

    private void Tool_Checked(object sender, RoutedEventArgs e)
    {
        if (WavePlot == null) return; // still loading
        if (ViewTool.IsChecked == true) WavePlot.UserInputProcessor.Enable();
        else WavePlot.UserInputProcessor.Disable();
        _haveAnchor = false;
    }

    private (int idx, double val) MouseToData(MouseEventArgs e)
    {
        var p = e.GetPosition(WavePlot);
        var px = new Pixel((float)(p.X * WavePlot.DisplayScale), (float)(p.Y * WavePlot.DisplayScale));
        Coordinates c = WavePlot.Plot.GetCoordinates(px);
        int idx = (int)Math.Clamp(Math.Round(c.X), 0, N - 1);
        return (idx, c.Y);
    }

    private void DrawLine(int i0, double v0, int i1, double v1)
    {
        if (i0 == i1) { _data[i0] = v1; return; }
        if (i0 > i1) { (i0, i1) = (i1, i0); (v0, v1) = (v1, v0); }
        for (int i = i0; i <= i1; i++)
            _data[i] = v0 + (v1 - v0) * (i - i0) / (i1 - i0);
    }

    private void Plot_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (ViewTool.IsChecked == true) return;
        var (idx, val) = MouseToData(e);

        if (DrawTool.IsChecked == true)
        {
            PushUndo();
            _data[idx] = val;
            _lastIdx = idx; _lastVal = val;
            _dragging = true;
            WavePlot.CaptureMouse();
            Changed();
        }
        else if (LineTool.IsChecked == true)
        {
            PushUndo();
            if (_haveAnchor) DrawLine(_lastIdx, _lastVal, idx, val);
            else _data[idx] = val;
            _lastIdx = idx; _lastVal = val;
            _haveAnchor = true;
            Changed();
        }
        else if (SelectTool.IsChecked == true)
        {
            _selA = _selB = idx;
            _dragging = true;
            WavePlot.CaptureMouse();
            ShowSpan();
        }
        e.Handled = true;
    }

    private void Plot_MouseMove(object sender, MouseEventArgs e)
    {
        if (N == 0) return;
        var (idx, val) = MouseToData(e);
        _cursorText = $"   |   Mouse: point {idx:N0}, value {val:G4}";

        if (_dragging && DrawTool.IsChecked == true)
        {
            DrawLine(_lastIdx, _lastVal, idx, val);
            _lastIdx = idx; _lastVal = val;
            Changed();
        }
        else if (_dragging && SelectTool.IsChecked == true)
        {
            _selB = idx;
            ShowSpan();
        }
        else UpdateStatus();
    }

    private void Plot_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        WavePlot.ReleaseMouseCapture();
        if (SelectTool.IsChecked == true)
        {
            if (_selB < _selA) (_selA, _selB) = (_selB, _selA);
            if (_selB == _selA) { _selA = _selB = -1; }
            ShowSpan();
            UpdateScopeText();
        }
        e.Handled = true;
    }

    private void Plot_RightDown(object sender, MouseButtonEventArgs e)
    {
        if (LineTool.IsChecked == true) { _haveAnchor = false; e.Handled = true; }
    }

    private void ShowSpan()
    {
        if (_span != null) { WavePlot.Plot.Remove(_span); _span = null; }
        if (_selA >= 0 && _selB >= 0 && _selA != _selB)
            _span = WavePlot.Plot.Add.HorizontalSpan(Math.Min(_selA, _selB), Math.Max(_selA, _selB));
        UpdateStatus();
        WavePlot.Refresh();
    }

    private void ClearSel_Click(object sender, RoutedEventArgs e)
    {
        _selA = _selB = -1;
        ShowSpan();
        UpdateScopeText();
    }

    // ---------------- Edit tools ----------------

    private (int a, int b) SelRange => HasSel ? (_selA, Math.Min(_selB, N - 1)) : (0, N - 1);

    private bool Num(TextBox box, out double v)
    {
        if (EngNumber.TryParse(box.Text, out v)) return true;
        MessageBox.Show(this, $"\"{box.Text}\" isn't a number.", "Waveform Builder");
        return false;
    }

    private void ApplyEach(Func<double, double> f)
    {
        PushUndo();
        var (a, b) = SelRange;
        for (int i = a; i <= b; i++) _data[i] = f(_data[i]);
        Changed();
    }

    private void Scale_Click(object sender, RoutedEventArgs e) { if (Num(ScaleBox, out double k)) ApplyEach(v => v * k); }
    private void Offset_Click(object sender, RoutedEventArgs e) { if (Num(OffsetBox, out double k)) ApplyEach(v => v + k); }
    private void Fill_Click(object sender, RoutedEventArgs e) { if (Num(FillBox, out double k)) ApplyEach(_ => k); }

    private void Noise_Click(object sender, RoutedEventArgs e)
    {
        if (!Num(NoiseBox, out double s)) return;
        var r = new Random();
        ApplyEach(v =>
        {
            double u1 = 1.0 - r.NextDouble(), u2 = r.NextDouble();
            return v + s * Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
        });
    }

    private void Invert_Click(object sender, RoutedEventArgs e)
    {
        var (a, b) = SelRange;
        double min = double.MaxValue, max = double.MinValue;
        for (int i = a; i <= b; i++) { min = Math.Min(min, _data[i]); max = Math.Max(max, _data[i]); }
        ApplyEach(v => min + max - v);
    }

    private void Normalize_Click(object sender, RoutedEventArgs e)
    {
        var (a, b) = SelRange;
        double min = double.MaxValue, max = double.MinValue;
        for (int i = a; i <= b; i++) { min = Math.Min(min, _data[i]); max = Math.Max(max, _data[i]); }
        double mid = (max + min) / 2, half = (max - min) / 2;
        ApplyEach(v => half == 0 ? 0 : (v - mid) / half);
    }

    private void Reverse_Click(object sender, RoutedEventArgs e)
    {
        PushUndo();
        var (a, b) = SelRange;
        Array.Reverse(_data, a, b - a + 1);
        Changed();
    }

    private void Smooth_Click(object sender, RoutedEventArgs e)
    {
        if (!Num(SmoothBox, out double w) || w < 2) return;
        int half = (int)Math.Round(w) / 2;
        PushUndo();
        var (a, b) = SelRange;
        var src = (double[])_data.Clone();
        // Running sum over a centered window, clipped at the waveform's ends.
        double sum = 0;
        int lo = Math.Max(0, a - half), hi = Math.Min(N - 1, a + half);
        for (int i = lo; i <= hi; i++) sum += src[i];
        for (int i = a; i <= b; i++)
        {
            int nlo = Math.Max(0, i - half), nhi = Math.Min(N - 1, i + half);
            while (hi < nhi) sum += src[++hi];
            while (lo < nlo) sum -= src[lo++];
            _data[i] = sum / (hi - lo + 1);
        }
        Changed();
    }

    private void Rotate_Click(object sender, RoutedEventArgs e)
    {
        if (!Num(RotateBox, out double pct)) return;
        int k = (int)Math.Round(pct / 100.0 * N) % N;
        if (k < 0) k += N;
        if (k == 0) return;
        PushUndo();
        var d = new double[N];
        for (int i = 0; i < N; i++) d[(i + k) % N] = _data[i];
        SetData(d, fit: false);
    }

    private void Crop_Click(object sender, RoutedEventArgs e)
    {
        if (!HasSel) { MessageBox.Show(this, "Select a range first (Select tool).", "Crop"); return; }
        var (a, b) = SelRange;
        if (b - a + 1 < ArbWaveform.MinPoints) { MessageBox.Show(this, "Select at least 8 points.", "Crop"); return; }
        PushUndo();
        var d = _data[a..(b + 1)];
        _selA = _selB = -1;
        SetData(d, fit: true);
    }

    private void DeleteSel_Click(object sender, RoutedEventArgs e)
    {
        if (!HasSel) { MessageBox.Show(this, "Select a range first (Select tool).", "Delete"); return; }
        var (a, b) = SelRange;
        if (N - (b - a + 1) < ArbWaveform.MinPoints) { MessageBox.Show(this, "That would leave fewer than 8 points.", "Delete"); return; }
        PushUndo();
        var d = _data[..a].Concat(_data[(b + 1)..]).ToArray();
        _selA = _selB = -1;
        SetData(d, fit: true);
    }

    private void Resample_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(PointsBox.Text.Replace(",", ""), out int n) || n < ArbWaveform.MinPoints || n > _maxPoints)
        {
            MessageBox.Show(this, $"Points must be from {ArbWaveform.MinPoints} to {_maxPoints:N0}.", "Resize");
            return;
        }
        if (n == N) return;
        PushUndo();
        int old = N;
        SetData(Resample(_data, n), fit: true);

        // Keep the same playing time if a sample rate is set.
        if (EngNumber.TryParse(SrateBox.Text, out double sr) && sr > 0)
            SrateBox.Text = EngNumber.Format(sr * n / old, "Sa/s");
    }

    private static double[] Resample(double[] src, int n)
    {
        var d = new double[n];
        for (int i = 0; i < n; i++)
        {
            double pos = n == 1 ? 0 : (double)i * (src.Length - 1) / (n - 1);
            int k = (int)pos;
            double f = pos - k;
            d[i] = k + 1 < src.Length ? src[k] * (1 - f) + src[k + 1] * f : src[^1];
        }
        return d;
    }

    // ---------------- Segments ----------------

    private Segment? SelectedSeg => SegList.SelectedIndex >= 0 && SegList.SelectedIndex < _segments.Count
        ? _segments[SegList.SelectedIndex] : null;

    private void RefreshSegList(int select)
    {
        SegList.ItemsSource = null;
        SegList.ItemsSource = _segments.Select(s => s.ToString()).ToList();
        SegList.SelectedIndex = Math.Clamp(select, -1, _segments.Count - 1);
    }

    private void SegList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var s = SelectedSeg;
        SegEditor.IsEnabled = s != null;
        if (s == null) return;

        _loadingSeg = true;
        SegTypeBox.SelectedItem = s.Type;
        SegLenBox.Text = s.Length.ToString("G6", Inv);
        var names = Segment.ParamNames(s.Type);
        var labels = new[] { P1Label, P2Label, P3Label, P4Label };
        var boxes = new[] { P1Box, P2Box, P3Box, P4Box };
        double[] vals = { s.P1, s.P2, s.P3, s.P4 };
        for (int k = 0; k < 4; k++)
        {
            var vis = names[k] == null ? Visibility.Collapsed : Visibility.Visible;
            labels[k].Visibility = boxes[k].Visibility = vis;
            labels[k].Text = names[k] ?? "";
            boxes[k].Text = vals[k].ToString("G6", Inv);
        }
        var eqVis = s.Type == SegmentType.Equation ? Visibility.Visible : Visibility.Collapsed;
        EqLabel.Visibility = EqBox.Visibility = eqVis;
        EqBox.Text = s.Equation;
        _loadingSeg = false;
    }

    private void SegTypeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSeg || SelectedSeg is not { } s || SegTypeBox.SelectedItem is not SegmentType t || t == s.Type) return;
        var fresh = Segment.Default(t);
        fresh.Length = s.Length;
        int i = SegList.SelectedIndex;
        _segments[i] = fresh;
        RefreshSegList(i);
    }

    private void SegField_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; ReadSegFields(); }
    }

    private void SegField_Changed(object sender, KeyboardFocusChangedEventArgs e) => ReadSegFields();

    private void ReadSegFields()
    {
        if (_loadingSeg || SelectedSeg is not { } s) return;
        if (EngNumber.TryParse(SegLenBox.Text, out double len) && len >= 0) s.Length = len;
        if (EngNumber.TryParse(P1Box.Text, out double p1)) s.P1 = p1;
        if (EngNumber.TryParse(P2Box.Text, out double p2)) s.P2 = p2;
        if (EngNumber.TryParse(P3Box.Text, out double p3)) s.P3 = p3;
        if (EngNumber.TryParse(P4Box.Text, out double p4)) s.P4 = p4;
        s.Equation = EqBox.Text;
        int i = SegList.SelectedIndex;
        _loadingSeg = true;
        RefreshSegList(i);
        _loadingSeg = false;
    }

    private void SegAdd_Click(object sender, RoutedEventArgs e)
    {
        var t = AddTypeBox.SelectedItem is SegmentType st ? st : SegmentType.Hold;
        int at = SegList.SelectedIndex >= 0 ? SegList.SelectedIndex + 1 : _segments.Count;
        _segments.Insert(at, Segment.Default(t));
        RefreshSegList(at);
    }

    private void SegCopy_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedSeg is not { } s) return;
        int at = SegList.SelectedIndex + 1;
        _segments.Insert(at, s.Clone());
        RefreshSegList(at);
    }

    private void SegRemove_Click(object sender, RoutedEventArgs e)
    {
        int i = SegList.SelectedIndex;
        if (i < 0) return;
        _segments.RemoveAt(i);
        RefreshSegList(Math.Min(i, _segments.Count - 1));
    }

    private void SegUp_Click(object sender, RoutedEventArgs e) => MoveSeg(-1);
    private void SegDown_Click(object sender, RoutedEventArgs e) => MoveSeg(+1);

    private void MoveSeg(int dir)
    {
        int i = SegList.SelectedIndex, j = i + dir;
        if (i < 0 || j < 0 || j >= _segments.Count) return;
        (_segments[i], _segments[j]) = (_segments[j], _segments[i]);
        RefreshSegList(j);
    }

    private void Build_Click(object sender, RoutedEventArgs e)
    {
        ReadSegFields();
        int n = int.TryParse(PointsBox.Text.Replace(",", ""), out int p) && p >= ArbWaveform.MinPoints && p <= _maxPoints ? p : N;
        try
        {
            var d = Segment.Build(_segments, n);
            PushUndo();
            _name = "Segments";
            _selA = _selB = -1;
            SetData(d, fit: true);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Build from segments"); }
    }

    // ---------------- Files ----------------

    private void New_Click(object sender, RoutedEventArgs e)
    {
        PushUndo();
        _name = "New";
        _selA = _selB = -1;
        SetData(new double[N], fit: true);
    }

    private void OpenCsv_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "Open waveform CSV", Filter = "CSV / text (*.csv;*.txt)|*.csv;*.txt|All files (*.*)|*.*" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var d = ArbWaveform.FromCsv(dlg.FileName);
            if (d.Length > _maxPoints) d = Decimate(d, (int)Math.Ceiling((double)d.Length / _maxPoints));
            PushUndo();
            _name = Path.GetFileName(dlg.FileName);
            _selA = _selB = -1;
            SetData(d, fit: true);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Open CSV"); }
    }

    private void ImportScope_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Import a capture saved by Rigol DS1054Z Control",
            Filter = "Scope CSV (*.csv)|*.csv|All files (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            Cursor = System.Windows.Input.Cursors.Wait;
            var cap = ScopeCsv.Load(dlg.FileName);
            Cursor = null;

            int ch = 0;
            if (cap.Channels.Count > 1)
            {
                int? pick = AskChoice("Which channel?", "This file holds several channels. Which one do you want?", cap.ChannelNames);
                if (pick == null) return;
                ch = pick.Value;
            }

            double[] d = cap.Channels[ch].ToArray();
            double sr = cap.SampleInterval > 0 ? 1.0 / cap.SampleInterval : 0;
            string note = "";

            // Average groups of k points: enough to fit the memory AND to bring the
            // sample rate down to what the generator can play, so it runs at real speed.
            int kMem = (int)Math.Ceiling((double)d.Length / _maxPoints);
            int kRate = sr > MaxSampleRate ? (int)Math.Ceiling(sr / MaxSampleRate) : 1;
            int k = Math.Max(kMem, kRate);
            if (k > 1)
            {
                d = Decimate(d, k);
                sr /= k;
                string why = kRate >= kMem ? $"the generator's {EngNumber.Format(MaxSampleRate, "Sa/s")} limit"
                                           : $"the generator's {_maxPoints:N0}-point memory";
                note = $"\n\nAveraged every {k} points to fit {why}.";
            }

            PushUndo();
            _name = $"{cap.FileName} ({cap.ChannelNames[ch]})";
            _selA = _selB = -1;
            SetData(d, fit: true);
            VoltsBox.IsChecked = true;
            if (sr > 0) SrateBox.Text = EngNumber.Format(sr, "Sa/s");

            string speed = sr > 0
                ? $"It will play at {EngNumber.Format(sr, "Sa/s")}, the same speed it was captured."
                : "The file gives no time scale, so choose a sample rate yourself.";
            string limit = "";
            MessageBox.Show(this, $"Imported {d.Length:N0} points, {d.Min():G4} V to {d.Max():G4} V.\n\n{speed}{limit}{note}",
                            "Import scope capture", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            Cursor = null;
            MessageBox.Show(this, ex.Message, "Import scope capture");
        }
    }

    /// <summary>Averages each group of k points into one.</summary>
    private static double[] Decimate(double[] src, int k)
    {
        int n = src.Length / k;
        var d = new double[n];
        for (int i = 0; i < n; i++)
        {
            double s = 0;
            for (int j = 0; j < k; j++) s += src[i * k + j];
            d[i] = s / k;
        }
        return d;
    }

    private void SaveCsv_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Title = "Save waveform as CSV", Filter = "CSV file (*.csv)|*.csv", FileName = "waveform.csv" };
        if (dlg.ShowDialog(this) != true) return;
        try { ArbWaveform.SaveCsv(dlg.FileName, _data, _name); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Save CSV"); }
    }

    private int? AskChoice(string title, string question, IList<string> options)
    {
        var w = new Window
        {
            Title = title, Owner = this, SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize
        };
        var sp = new StackPanel { Margin = new Thickness(14) };
        sp.Children.Add(new TextBlock { Text = question, Margin = new Thickness(0, 0, 0, 8) });
        var cb = new ComboBox { ItemsSource = options, SelectedIndex = 0, MinWidth = 220 };
        sp.Children.Add(cb);
        var ok = new Button { Content = "OK", IsDefault = true, Padding = new Thickness(18, 3, 18, 3),
                              Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        ok.Click += (_, _) => w.DialogResult = true;
        sp.Children.Add(ok);
        w.Content = sp;
        return w.ShowDialog() == true ? cb.SelectedIndex : null;
    }

    // ---------------- Finish ----------------

    private void Use_Click(object sender, RoutedEventArgs e)
    {
        double? sr = null;
        if (!string.IsNullOrWhiteSpace(SrateBox.Text))
        {
            if (!EngNumber.TryParse(SrateBox.Text, out double v) || v <= 0)
            {
                MessageBox.Show(this, $"\"{SrateBox.Text}\" isn't a sample rate. Clear the box or enter e.g. 1M.", "Waveform Builder");
                return;
            }
            sr = v;
        }
        Result = new BuilderResult { Data = (double[])_data.Clone(), SampleRate = sr, Volts = VoltsBox.IsChecked == true, Name = _name };
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
