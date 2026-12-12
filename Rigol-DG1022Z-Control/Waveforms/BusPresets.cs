// Rigol DG1022Z Control - BusPresets.cs
// Ready-made serial bus test messages for the Serial bus source in the Arbitrary tab.
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

namespace Rigol_DG1022Z_Control;

/// <param name="Proto">0 UART, 1 I2C, 2 SPI</param>
public sealed record BusPreset(
    string Name, int Proto, bool Hex, string Data, string Speed, string Gap,
    int UartBits = 8, int Parity = 0, int Stop = 0,
    string Address = "50", bool Read = false, bool Ack = true,
    int SpiMode = 0, bool MsbFirst = true)
{
    public override string ToString() => Name;

    public static readonly BusPreset[] All =
    {
        // UART (text uses \r \n escapes, as typed in the Data box)
        new("UART: Hello (9600 8N1)", 0, false, @"Hello\r\n", "9600", "1 ms"),
        new("UART: UUUU timing pattern, 0x55 (9600 8N1)", 0, false, "UUUU", "9600", "1 ms"),
        new("UART: AT command for ESP32 / modems (115200 8N1)", 0, false, @"AT\r\n", "115200", "1 ms"),
        new("UART: The quick brown fox... (9600 8N1)", 0, false, @"The quick brown fox jumps over the lazy dog\r\n", "9600", "2 ms"),
        new("UART: GPS NMEA sentence (9600 8N1)", 0, false, @"$GPGGA,123519,4807.038,N,01131.000,E,1,08,0.9,545.4,M,46.9,M,,*47\r\n", "9600", "2 ms"),

        // I2C: CH1 = SCL, CH2 = SDA
        new("I²C: EEPROM write \"Hello\" at 0x0010 (24Cxx, address 50)", 1, true, "00 10 48 65 6C 6C 6F", "100k", "100 µs", Address: "50"),
        new("I²C: SSD1306 OLED display on (address 3C, 400 kHz)", 1, true, "00 AF", "400k", "100 µs", Address: "3C"),
        new("I²C: DS3231 clock read, 12:45:30 10 Dec 2026 (address 68)", 1, true, "30 45 12 04 10 12 26", "100k", "100 µs", Address: "68", Read: true),
        new("I²C: Nobody home, no ACK (address 27)", 1, true, "00", "100k", "100 µs", Address: "27", Ack: false),

        // SPI: CH1 = SCK, CH2 = MOSI
        new("SPI: A5 3C 01 (mode 0, 1 MHz)", 2, true, "A5 3C 01", "1M", "100 µs"),
        new("SPI: Flash chip ID command 9F (mode 0, 1 MHz)", 2, true, "9F 00 00 00", "1M", "100 µs"),
        new("SPI: GC9A01 display sleep out + display on (mode 0, 1 MHz)", 2, true, "11 29", "1M", "100 µs"),
        new("SPI: MAX7219 LED driver wake up (mode 0, 1 MHz)", 2, true, "0C 01", "1M", "100 µs"),
        new("SPI: SD card reset, CMD0 (mode 0, 400 kHz)", 2, true, "40 00 00 00 00 95", "400k", "100 µs"),
    };
}
