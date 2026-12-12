// Rigol DG1022Z Control - Expr.cs
// Small math-expression compiler for building arbitrary waveforms from an equation.
// Copyright (C) 2026 T. Carter
// Free software: GNU General Public License v3 or later (GPL-3.0-or-later). See LICENSE.

using System.Globalization;

namespace Rigol_DG1022Z_Control;

/// <summary>Values the equation can use for the current point.</summary>
public sealed class ExprContext
{
    public double X;      // 0 .. 2π over one cycle
    public double T;      // 0 .. 1 over one cycle
    public double N;      // point index
    public double Count;  // number of points
    public Random Rng = new(12345);
}

/// <summary>
/// Compiles text like "sin(x) + 0.3*sin(3*x)" into a fast function.
/// Operators: + - * / % ^, comparisons &lt; &gt; &lt;= &gt;= (give 1 or 0), parentheses.
/// Variables: x, t, n, N, pi, e.  Functions: see the table in <see cref="Fn1"/> etc.
/// </summary>
public static class Expr
{
    public static Func<ExprContext, double> Compile(string text)
    {
        var p = new Parser(text);
        var f = p.ParseComparison();
        p.ExpectEnd();
        return f;
    }

    public const string Help =
        "x = 0→2π over one cycle, t = 0→1, n = point number, N = points.\n" +
        "Operators: + - * / ^ %  and < > (give 1 or 0).\n" +
        "Functions: sin cos tan asin acos atan sinh cosh tanh exp ln log10 sqrt abs sign " +
        "floor ceil round frac square tri saw step sinc, min max pow atan2 mod, clamp(v,lo,hi), " +
        "if(cond,a,b), rand() (−1…1), gauss() (normal).  Constants: pi, e.";

    private static readonly Dictionary<string, Func<double, double>> Fn1 = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sin"] = Math.Sin, ["cos"] = Math.Cos, ["tan"] = Math.Tan,
        ["asin"] = Math.Asin, ["acos"] = Math.Acos, ["atan"] = Math.Atan,
        ["sinh"] = Math.Sinh, ["cosh"] = Math.Cosh, ["tanh"] = Math.Tanh,
        ["exp"] = Math.Exp, ["ln"] = Math.Log, ["log"] = Math.Log, ["log10"] = Math.Log10,
        ["sqrt"] = Math.Sqrt, ["abs"] = Math.Abs, ["sign"] = v => Math.Sign(v),
        ["floor"] = Math.Floor, ["ceil"] = Math.Ceiling, ["round"] = Math.Round,
        ["frac"] = v => v - Math.Floor(v),
        // Periodic shapes with period 2π, like sin(): all swing −1 … +1.
        ["square"] = v => Wrap(v) < Math.PI ? 1 : -1,
        ["tri"] = v => { double p = Wrap(v) / (2 * Math.PI); return p < 0.25 ? 4 * p : p < 0.75 ? 2 - 4 * p : 4 * p - 4; },
        ["saw"] = v => Wrap(v) / Math.PI - 1,
        ["step"] = v => v >= 0 ? 1 : 0,
        ["sinc"] = v => Math.Abs(v) < 1e-12 ? 1 : Math.Sin(v) / v,
    };

    private static readonly Dictionary<string, Func<double, double, double>> Fn2 = new(StringComparer.OrdinalIgnoreCase)
    {
        ["min"] = Math.Min, ["max"] = Math.Max, ["pow"] = Math.Pow,
        ["atan2"] = Math.Atan2, ["mod"] = (a, b) => a - b * Math.Floor(a / b),
    };

    private static double Wrap(double v)
    {
        double w = v % (2 * Math.PI);
        return w < 0 ? w + 2 * Math.PI : w;
    }

    private static double Gauss(Random r)
    {
        double u1 = 1.0 - r.NextDouble(), u2 = r.NextDouble();
        return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }

    private sealed class Parser
    {
        private readonly string _s;
        private int _i;

        public Parser(string s) { _s = s ?? ""; }

        private void SkipWs() { while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++; }
        private char Peek() { SkipWs(); return _i < _s.Length ? _s[_i] : '\0'; }
        private bool Eat(char c) { if (Peek() == c) { _i++; return true; } return false; }

        private Exception Error(string msg) => new FormatException($"{msg} (at character {_i + 1})");

        public void ExpectEnd()
        {
            if (Peek() != '\0') throw Error($"Unexpected '{_s[_i]}'");
        }

        public Func<ExprContext, double> ParseComparison()
        {
            var a = ParseAdditive();
            char c = Peek();
            if (c is '<' or '>')
            {
                _i++;
                bool eq = Eat('=');
                var b = ParseAdditive();
                return (c, eq) switch
                {
                    ('<', false) => ctx => a(ctx) < b(ctx) ? 1 : 0,
                    ('<', true) => ctx => a(ctx) <= b(ctx) ? 1 : 0,
                    ('>', false) => ctx => a(ctx) > b(ctx) ? 1 : 0,
                    _ => ctx => a(ctx) >= b(ctx) ? 1 : 0,
                };
            }
            return a;
        }

        private Func<ExprContext, double> ParseAdditive()
        {
            var left = ParseTerm();
            while (true)
            {
                if (Eat('+')) { var l = left; var r = ParseTerm(); left = c => l(c) + r(c); }
                else if (Eat('-')) { var l = left; var r = ParseTerm(); left = c => l(c) - r(c); }
                else return left;
            }
        }

        private Func<ExprContext, double> ParseTerm()
        {
            var left = ParseUnary();
            while (true)
            {
                if (Eat('*')) { var l = left; var r = ParseUnary(); left = c => l(c) * r(c); }
                else if (Eat('/')) { var l = left; var r = ParseUnary(); left = c => l(c) / r(c); }
                else if (Eat('%')) { var l = left; var r = ParseUnary(); left = c => { double b = r(c); double a = l(c); return a - b * Math.Floor(a / b); }; }
                else return left;
            }
        }

        private Func<ExprContext, double> ParseUnary()
        {
            if (Eat('-')) { var v = ParseUnary(); return c => -v(c); }
            if (Eat('+')) return ParseUnary();
            return ParsePower();
        }

        private Func<ExprContext, double> ParsePower()
        {
            var b = ParsePrimary();
            if (Eat('^'))
            {
                var e = ParseUnary(); // right-associative: 2^3^2 = 2^(3^2)
                return c => Math.Pow(b(c), e(c));
            }
            return b;
        }

        private Func<ExprContext, double> ParsePrimary()
        {
            char ch = Peek();
            if (ch == '(')
            {
                _i++;
                var inner = ParseComparison();
                if (!Eat(')')) throw Error("Missing ')'");
                return inner;
            }
            if (char.IsDigit(ch) || ch == '.') return ParseNumber();
            if (char.IsLetter(ch) || ch == '_') return ParseName();
            throw Error(ch == '\0' ? "The equation ends too soon" : $"Unexpected '{ch}'");
        }

        private Func<ExprContext, double> ParseNumber()
        {
            int start = _i;
            while (_i < _s.Length && (char.IsDigit(_s[_i]) || _s[_i] == '.')) _i++;
            if (_i < _s.Length && (_s[_i] == 'e' || _s[_i] == 'E'))
            {
                int save = _i;
                _i++;
                if (_i < _s.Length && (_s[_i] == '+' || _s[_i] == '-')) _i++;
                if (_i < _s.Length && char.IsDigit(_s[_i]))
                    while (_i < _s.Length && char.IsDigit(_s[_i])) _i++;
                else _i = save; // it was the constant e, e.g. "2e" is not a number
            }
            string text = _s[start.._i];
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                throw Error($"Bad number '{text}'");
            return _ => v;
        }

        private Func<ExprContext, double> ParseName()
        {
            int start = _i;
            while (_i < _s.Length && (char.IsLetterOrDigit(_s[_i]) || _s[_i] == '_')) _i++;
            string name = _s[start.._i];

            if (Peek() == '(')
            {
                _i++;
                var args = new List<Func<ExprContext, double>>();
                if (!Eat(')'))
                {
                    do args.Add(ParseComparison()); while (Eat(','));
                    if (!Eat(')')) throw Error($"Missing ')' after {name}(...");
                }
                return MakeCall(name, args);
            }

            // Variables are case-sensitive for n / N; the rest are not.
            return name switch
            {
                "x" or "X" => c => c.X,
                "t" or "T" => c => c.T,
                "n" => c => c.N,
                "N" => c => c.Count,
                _ when name.Equals("pi", StringComparison.OrdinalIgnoreCase) => _ => Math.PI,
                "e" => _ => Math.E,
                _ => throw Error($"Unknown name '{name}'")
            };
        }

        private Func<ExprContext, double> MakeCall(string name, List<Func<ExprContext, double>> a)
        {
            string lower = name.ToLowerInvariant();
            if (a.Count == 0 && lower == "rand") return c => c.Rng.NextDouble() * 2 - 1;
            if (a.Count == 0 && lower == "gauss") return c => Gauss(c.Rng);
            if (a.Count == 1 && Fn1.TryGetValue(name, out var f1)) { var x = a[0]; return c => f1(x(c)); }
            if (a.Count == 2 && Fn2.TryGetValue(name, out var f2)) { var x = a[0]; var y = a[1]; return c => f2(x(c), y(c)); }
            if (a.Count == 3 && lower == "clamp") { var v = a[0]; var lo = a[1]; var hi = a[2]; return c => Math.Clamp(v(c), lo(c), hi(c)); }
            if (a.Count == 3 && lower == "if") { var k = a[0]; var t = a[1]; var f = a[2]; return c => k(c) != 0 ? t(c) : f(c); }

            bool known = Fn1.ContainsKey(name) || Fn2.ContainsKey(name) || lower is "rand" or "gauss" or "clamp" or "if";
            throw Error(known ? $"Wrong number of values for {name}()" : $"Unknown function '{name}'");
        }
    }
}
