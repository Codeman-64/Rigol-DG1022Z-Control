# Rigol DG1022Z Control

Windows software for the **Rigol DG1000Z** function / arbitrary waveform generator family (tested on the DG1022Z).
It controls both channels over **USB or LAN**, builds and uploads arbitrary waveforms, generates serial bus test signals (UART, I²C, SPI), and sets up modulation, sweep and burst.

![Main window](docs/screenshots/main-window.png)

> **Status: v0.5.0 pre-release.** Everything listed below has been tested on a real DG1022Z
> (firmware 00.01.12, 2 Mpts arbitrary memory) over LAN, with the output checked on a Rigol DS1054Z.
> UART, I²C and SPI test signals were all decoded correctly by the scope.

## Features

- **Connect over USB or LAN.** Scan finds the generator on USB and on your local network. The last address is remembered, and the app reconnects after a dropped connection.
- **Both channels.** Waveform (sine, square, ramp, pulse, noise, DC, arbitrary), frequency, amplitude, offset, phase, duty cycle / ramp symmetry, load (High-Z or 50 Ω) and output on/off.
- **Settings read back from the generator** after every change, so values the generator clamps are shown correctly and logged. Front-panel changes show up in the app.
- **Live preview** of both outputs.
- **Arbitrary waveforms.** Type an equation, load a CSV file, or draw in the Waveform Builder, then upload to either channel. Frequency and sample-rate modes, up to 2 Mpts (16 Mpts with the memory option).
- **Waveform Builder.** Build from segments (hold, ramp, sine, exponential, pulse train, noise, equation), draw freehand or with lines, select and edit (scale, offset, smooth, noise, rotate, invert, reverse, normalize, crop), undo and redo. It can import a capture saved by [Rigol DS1054Z Control](https://github.com/Codeman-64/Rigol-DS1054Z-Control), so the generator plays back what the scope saw, at the real speed and voltage.
- **Serial bus source.** UART, I²C and SPI test messages with 14 ready-made presets (UART text and GPS sentences, an I²C EEPROM write, OLED and clock chips, SPI flash ID and SD-card reset, and more). I²C and SPI use both channels, aligned in phase.
- **Modulation, sweep and burst.** AM, FM, PM, ASK, FSK, PSK and PWM; linear, logarithmic and stepped sweep; N-cycle, infinite and gated burst; manual trigger.
- **SCPI console** with command history, and a log you can save.

| Serial bus source | Decoded by the scope (I²C) |
|---|---|
| ![Serial bus](docs/screenshots/serial-bus.png) | ![I2C decode](docs/screenshots/i2c-decode.png) |

| Waveform Builder | SPI decoded by the scope |
|---|---|
| ![Builder](docs/screenshots/builder.png) | ![SPI decode](docs/screenshots/spi-decode.png) |

## Requirements

- Windows 10 or 11, 64-bit.
- A **VISA library**, installed separately. Use one of:
  - [NI-VISA](https://www.ni.com/en/support/downloads/drivers/download.ni-visa.html). Tested. Tick ".NET Runtime" when installing.
  - R&S VISA. Smaller, and should also work.
- A Rigol DG1000Z-series generator, connected by USB or Ethernet.

The release download is **self-contained**: .NET does not need to be installed.

## Installing

1. Install a VISA library (see above) and restart Windows.
2. Download the ZIP from [Releases](../../releases) and unzip it anywhere.
3. Run `Rigol-DG1022Z-Control.exe`.
4. Click **Scan USB + LAN**, pick the generator, and click **Connect**.

Over LAN, the address looks like `TCPIP0::192.168.x.x::INSTR`. You can also select **LAN** and type the generator's IP address.

The full **[User Manual (PDF)](docs/Rigol-DG1022Z-Control-User-Manual.pdf)** covers every panel.

## Notes on this generator's firmware

These were found while testing on firmware 00.01.12, and the app works around them:

- Out-of-range values are **clamped silently** with no error (for example 30 MHz becomes 25 MHz). The app reads the value back and logs "generator limited ...".
- Arbitrary data is sent as 14-bit values, least significant byte first, at most 8192 points per packet. Frequency mode holds up to 8192 points; larger waveforms use sample-rate mode (up to 60 MSa/s), which the app selects for you.
- In remote mode the front panel is locked. Tick **Front panel** in the app (or press **Help** on the generator) to use the knobs.
- A manual trigger is rejected unless the trigger source is Manual.
- Align Phase, which lines up CH1 and CH2 for I²C and SPI, is unavailable while either channel is in modulation mode.

## Building from source

- Visual Studio 2026 with the **.NET desktop development** workload (.NET 10 SDK).
- Open `Rigol-DG1022Z-Control.slnx`. NuGet restores `IviFoundation.Visa` and `ScottPlot.WPF` automatically.
- For normal use and testing, run with **Ctrl+F5** (Start Without Debugging). Under the debugger, Visual Studio pauses on timeouts the app already handles.
- Self-contained single-file build:

  ```
  dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
  ```

  The output is in `bin\Release\net10.0-windows\win-x64\publish\`.

## Files the program writes

| What | Where |
|---|---|
| Settings | `%AppData%\Rigol-DG1022Z-Control\settings.json` |
| Saved logs and waveform CSV files | `Documents\Rigol-DG1022Z` |

## License and credits

Rigol DG1022Z Control is © 2026 T. Carter. It is **free and open-source software**, released under the
[GNU General Public License v3.0 or later](LICENSE) (GPL-3.0-or-later). You may use it for any purpose,
including commercial use, and study, share and change it. If you distribute it or a changed version,
you must do so under the same license and make the source code available.

**Additional permission (GPL-3.0 section 7):** as the copyright holder, T. Carter gives permission to
combine this program with the IVI VISA.NET library (IviFoundation.Visa) and with any vendor VISA
library (such as NI-VISA or R&S VISA), and to distribute the result, even though those libraries are
not under the GPL. The GPL applies to this program's own code in all other respects.

It uses ScottPlot and IVI VISA.NET; see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

This project is not affiliated with or endorsed by RIGOL Technologies. "Rigol" and "DG1022Z" are trademarks of their owner.

This software is provided "as is", without warranty of any kind (see sections 15 and 16 of the [LICENSE](LICENSE)). You use it at your own risk.

Contact: T. Carter, codeman.tcarter@protonmail.com
