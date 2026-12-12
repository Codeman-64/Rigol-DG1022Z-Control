// Rigol DG1022Z Control - Stage 1
// Copyright (C) 2026 T. Carter <codeman.tcarter@protonmail.com>
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System.IO;
using System.Text.Json;

namespace Rigol_DG1022Z_Control;

/// <summary>Small settings file in %AppData%\Rigol-DG1022Z-Control\settings.json.</summary>
public sealed class AppSettings
{
    public string LanAddress { get; set; } = "";
    public bool UseLan { get; set; }
    public string LastUsbResource { get; set; } = "";

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Rigol-DG1022Z-Control", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new();
        }
        catch { /* fall back to defaults */ }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* not fatal */ }
    }
}
