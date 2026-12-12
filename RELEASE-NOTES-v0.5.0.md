**Rigol DG1022Z Control v0.5.0 (pre-release).** Windows software for the Rigol DG1000Z function / arbitrary waveform generator family, tested on a DG1022Z.

**What it does**
- Controls both channels over USB or LAN: waveform, frequency, amplitude, offset, phase, duty cycle, load and outputs. Every setting is read back from the generator, so silently clamped values show correctly.
- **Arbitrary waveforms:** equation, CSV file or the **Waveform Builder** (segments, freehand and line drawing, edit tools, undo and redo). Frequency and sample-rate modes, 2 Mpts.
- **Scope link:** the Builder imports waveforms saved by Rigol DS1054Z Control and plays them back at the real speed and voltage.
- **Serial bus source:** UART, I²C and SPI test messages with 14 presets. I²C and SPI use both channels, phase-aligned.
- **Modulation, sweep and burst:** AM, FM, PM, ASK, FSK, PSK, PWM; sweep; burst; manual trigger.
- Live output preview, SCPI console, log with Save, automatic reconnect, and a Front panel option for using the generator's own knobs.

**Tested** on a DG1022Z (firmware 00.01.12) over LAN. UART, I²C and SPI test signals were decoded correctly by a Rigol DS1054Z.

**Known limitations**
- The generator's 160 built-in arbitrary waveforms, pulse width and edge times, harmonics, channel coupling, the frequency counter and save/recall are not included.
- Uploads are paced slowly on purpose, for reliability (about 15 seconds for 1.4 million points over LAN).

**License:** GNU General Public License v3.0 or later, with an additional permission for VISA libraries (see the README).

**Download:** `Rigol-DG1022Z-Control-v0.5.0.zip` below. Unzip it and run `Rigol-DG1022Z-Control.exe`. You need a VISA library (NI-VISA or R&S VISA) installed first. The **User Manual (PDF)** is attached below as well.
