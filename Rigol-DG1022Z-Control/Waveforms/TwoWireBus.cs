// Rigol DG1022Z Control - TwoWireBus.cs
// Stage 5: I2C and SPI waveforms. CH1 carries the clock (SCL / SCK), CH2 the data (SDA / MOSI).
// Levels are 0 (low) and 1 (high). Both lines always come out the same length.
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

namespace Rigol_DG1022Z_Control;

public static class TwoWireBus
{
    private sealed class Lines
    {
        public readonly List<double> Clk = new(), Dat = new();
        private double _pos;          // fractional sample position, so odd idle lengths stay exact
        private readonly int _unit;   // samples per step
        public Lines(int unit) { _unit = unit; }

        public void Step(int clk, int dat, double steps = 1)
        {
            double end = _pos + steps * _unit;
            int from = (int)Math.Round(_pos), to = (int)Math.Round(end);
            for (int i = from; i < to; i++) { Clk.Add(clk); Dat.Add(dat); }
            _pos = end;
        }
    }

    /// <summary>
    /// One I2C transaction: START, address + R/W, data bytes, STOP.
    /// Each clock period is 4 steps of <paramref name="samplesPerQuarter"/> points: SCL low (SDA changes), low, high, high.
    /// </summary>
    public static (double[] scl, double[] sda) I2c(int address7, bool read, byte[] data, bool slaveAcks,
                                                    int samplesPerQuarter, double idleQuarters)
    {
        var L = new Lines(samplesPerQuarter);
        int sda = 1;
        double half = Math.Max(2, idleQuarters / 2);

        L.Step(1, 1, half);          // idle: both high
        L.Step(1, 0, 2); sda = 0;    // START: SDA falls while SCL is high

        void Bit(int b)
        {
            L.Step(0, sda);          // SCL falls first...
            sda = b;
            L.Step(0, sda);          // ...then SDA changes while SCL is low
            L.Step(1, sda, 2);       // SCL high: the bit is read here
        }
        void Byte(int value, bool ack)
        {
            for (int k = 7; k >= 0; k--) Bit((value >> k) & 1);
            Bit(ack ? 0 : 1);        // 9th clock: ACK (low) or NACK (high)
        }

        Byte(((address7 & 0x7F) << 1) | (read ? 1 : 0), slaveAcks);
        for (int i = 0; i < data.Length; i++)
        {
            // When reading, the master acknowledges each byte except the last one.
            bool ack = read ? i < data.Length - 1 : slaveAcks;
            Byte(data[i], ack);
        }

        // STOP: SDA low while SCL rises, then SDA rises while SCL is high.
        L.Step(0, sda);
        sda = 0;
        L.Step(0, 0);
        L.Step(1, 0, 2);
        L.Step(1, 1, half);
        return (L.Clk.ToArray(), L.Dat.ToArray());
    }

    /// <summary>
    /// SPI bytes in mode 0..3 (CPOL = mode bit 1, CPHA = mode bit 0). Each clock period is two halves
    /// of <paramref name="samplesPerHalf"/> points. MOSI rests low between messages.
    /// </summary>
    public static (double[] sck, double[] mosi) Spi(byte[] data, int mode, bool msbFirst,
                                                     int samplesPerHalf, double idleHalves)
    {
        var L = new Lines(samplesPerHalf);
        int idle = (mode >> 1) & 1, active = 1 - idle;
        bool cpha = (mode & 1) == 1;
        double half = Math.Max(2, idleHalves / 2);

        L.Step(idle, 0, half);
        foreach (byte b in data)
        {
            for (int k = 0; k < 8; k++)
            {
                int bit = (b >> (msbFirst ? 7 - k : k)) & 1;
                if (!cpha) { L.Step(idle, bit); L.Step(active, bit); }  // data ready before the leading edge
                else { L.Step(active, bit); L.Step(idle, bit); }        // data changes on the leading edge
            }
        }
        L.Step(idle, 0, half);
        return (L.Clk.ToArray(), L.Dat.ToArray());
    }
}
