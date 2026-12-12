// Rigol DG1022Z Control - AboutWindow.xaml.cs
// Version, author, connected instrument, system details and credits (same layout as the scope app).
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Navigation;

namespace Rigol_DG1022Z_Control;

public partial class AboutWindow : Window
{
    private readonly string _details;

    public AboutWindow(Dg1022z gen)
    {
        InitializeComponent();

        VersionText.Text = $"Version {MainWindow.AppVersion}";

        if (!gen.IsConnected || gen.Idn.Length == 0)
        {
            InstrumentText.Text = "Not connected";
        }
        else
        {
            // *IDN?: Rigol Technologies,DG1022Z,DG1ZAxxxxxxxxx,00.01.12
            string[] p = gen.Idn.Split(',');
            string maker = p.Length > 0 ? p[0].Trim().ToUpperInvariant() : "";
            string model = p.Length > 1 ? p[1].Trim() : "?";
            string serial = p.Length > 2 ? p[2].Trim() : "?";
            string fw = p.Length > 3 ? p[3].Trim() : "?";
            string mem = gen.Has16M ? "16 Mpts (option installed)" : "2 Mpts (standard)";
            InstrumentText.Text =
                $"{maker} {model}\n" +
                $"Serial {serial}, firmware {fw}\n" +
                $"Arbitrary memory {mem}, 2 channels\n" +
                $"Connection: {(gen.IsLan ? "LAN" : "USB")} ({gen.ResourceName})";
        }

        SystemText.Text =
            $"{RuntimeInformation.OSDescription.Trim()} ({RuntimeInformation.OSArchitecture})\n" +
            $"{RuntimeInformation.FrameworkDescription}";

        var sb = new StringBuilder();
        sb.AppendLine($"Rigol DG1022Z Control {VersionText.Text}");
        sb.AppendLine("Instrument:");
        sb.AppendLine(InstrumentText.Text);
        sb.AppendLine("System:");
        sb.AppendLine(SystemText.Text);
        _details = sb.ToString();
    }

    private void Link_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
        catch { /* no browser or mail program set up */ }
        e.Handled = true;
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_details);
            MessageBox.Show(this, "Details copied to the clipboard.", "About", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch { /* clipboard busy */ }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
