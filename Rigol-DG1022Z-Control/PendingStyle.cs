// Rigol DG1022Z Control - PendingStyle.cs
// A typed value that hasn't been sent yet shows pale yellow until Enter is pressed.
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System.Windows.Controls;
using System.Windows.Media;

namespace Rigol_DG1022Z_Control;

public static class PendingStyle
{
    private static readonly Brush PendingBack = new SolidColorBrush(Color.FromRgb(0xFF, 0xF4, 0xB0));
    private static readonly Brush NormalBack = new SolidColorBrush(Color.FromRgb(0x11, 0x11, 0x11));

    /// <summary>The box's Tag holds the last value shown or sent; anything different is pending.</summary>
    public static void Update(TextBox tb)
    {
        bool pending = tb.Text != (tb.Tag as string ?? "");
        tb.Background = pending ? PendingBack : NormalBack;
        tb.Foreground = pending ? Brushes.Black : Brushes.White;
        tb.CaretBrush = pending ? Brushes.Black : Brushes.White;
    }

    /// <summary>Shows a value that matches the generator (not pending).</summary>
    public static void Show(TextBox tb, string text)
    {
        tb.Tag = text;
        tb.Text = text;
        Update(tb);
    }

    /// <summary>Hooks a box up so it turns yellow as soon as it's edited.</summary>
    public static void Attach(TextBox tb) => tb.TextChanged += (_, _) => Update(tb);
}
