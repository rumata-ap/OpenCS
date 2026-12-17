namespace OpenCS.Reporting;

public sealed partial class SteelReportProvider
{
    // Одна операция строит обе строки формулы и проверяет подстановку по неокруглённым данным.
    sealed record Expr(string Symbols, string Values, double Value)
    {
        static Expr Join(Expr a, string op, Expr b, double value) =>
            new(a.Symbols + op + b.Symbols, a.Values + op + b.Values, value);

        public static Expr operator *(Expr a, Expr b) => Join(a, @" \cdot ", b, a.Value * b.Value);
        public static Expr operator +(Expr a, Expr b) => Join(a, " + ", b, a.Value + b.Value);
        public static Expr operator -(Expr a, Expr b) => Join(a, " - ", b, a.Value - b.Value);
        public static Expr operator /(Expr a, Expr b) => new(
            @"\frac{" + a.Symbols + "}{" + b.Symbols + "}",
            @"\frac{" + a.Values + "}{" + b.Values + "}", a.Value / b.Value);

        public Expr Group() => new($"({Symbols})", $"({Values})", Value);
        public Expr Abs() => new($"|{Symbols}|", $"|{Values}|", Math.Abs(Value));
        public Expr Root() => new(@"\sqrt{" + Symbols + "}", @"\sqrt{" + Values + "}", Math.Sqrt(Value));
        public Expr Power(Expr exponent) => new(
            "(" + Symbols + ")^{" + exponent.Symbols + "}",
            "(" + Values + ")^{" + exponent.Values + "}", Math.Pow(Value, exponent.Value));
    }

    static Expr? Trace(Check check, Properties? properties)
    {
        if (!check.Applicable || check.Ratio is not double expected || !double.IsFinite(expected))
            return null;

        var vars = check.Variables;
        bool Has(string key) => vars?.GetValueOrDefault(key) != null;
        static Expr Term(string name, double value)
        {
            string number = Number(value);
            int exponent = number.IndexOf('E');
            if (exponent > 0)
                number = number[..exponent] + @" \cdot 10^{" + int.Parse(number[(exponent + 1)..]) + "}";
            return new(name, value < 0 ? $"({number})" : number, value);
        }
        Expr V(string key, string? symbol = null) =>
            Term(symbol ?? (key.Length == 1 ? key : key[0] + "_{" + key[1..] + "}"),
                vars?.GetValueOrDefault(key) ?? double.NaN);
        static Expr C(double value) => Term(Number(value), value);
        static Expr Square(Expr x) => x.Power(C(2));
        bool Matches(Expr? e) => e != null && double.IsFinite(e.Value)
            && Math.Abs(e.Value - expected) <= 1e-10 * Math.Max(1, Math.Abs(expected));

        var n = V("N").Abs();
        var mx = V("Mx").Abs();
        var my = V("My").Abs();
        var gc = V("γc");
        var rg = V("Ry") * gc;
        var rs = V("Rs") * gc;
        var area = V("A");
        var sx = V("σx");
        var sy = V("σy");
        var shear = V("Q").Abs();
        var bending = mx / (V("φb") * V("Wcx") * rg);

        Expr Web()
        {
            var normal = V("σ") / V("σcr");
            if (Has("σloc,cr")) normal += V("σloc") / V("σloc,cr");
            return (Square(normal) + Square(V("τ") / V("τcr"))).Root() / gc;
        }

        // Для симметричных сечений разворачиваем напряжение в расчётной точке.
        // При несовпадении (в том числе из-за Ixy) остаётся сохранённое напряжение.
        if (properties != null && check.Formula is "(106)" or "(43)"
            && Math.Abs(properties.InertiaXY) <= 1e-12 * Math.Sqrt(properties.InertiaX * properties.InertiaY))
        {
            var stress = V("Mx") * V("y") / Term("I_{x}", properties.InertiaX)
                + V("My") * V("x") / Term("I_{y}", properties.InertiaY);
            if (check.Formula == "(106)") stress = V("N") / V("An") + stress;
            var expanded = stress.Abs() / rg;
            if (Matches(expanded)) return expanded;
        }

        Expr? expr = check.Formula switch
        {
            "(5)" => n / (V("An") * V("R") * gc),
            "(7)" => n / (V("φ") * area * rg),
            "(7а)" => n / (V("γres") * V("φ") * area * rg),
            "(41)" => V("M").Abs() / (V("Wn,min") * rg),
            "(42)" => (Has("α (45)") ? V("α (45)", "α") * shear : shear) * V("S")
                / (V("I") * V("t") * rs),
            "(43)" or "(106)" => V(Has("σmax") ? "σmax" : "σ").Abs() / rg,
            "(44)" => C(0.87) * (Square(sx) - sx * sy + Square(sy) + C(3) * Square(V("τxy"))).Root() / rg,
            "(46)" => V("F") / (V("lef") * V("tw") * rg),
            "(50)" => mx / (V("cx") * V("β") * V("Wn,min") * rg),
            "(51)" => mx / (V("cx") * V("β") * V("Wxn,min") * rg)
                + my / (V("cy") * V("Wyn,min") * rg),
            "(54)" => shear / (V("Aw") * rs),
            "(55)" => shear / (C(2) * V("Af") * rs),
            "(69)" => bending,
            "(70)" => bending + my / (V("Wcy").Abs() * rg),
            "(80)" => Web(),
            "(86)" => V("M").Abs() / (rg * Square(V("hef")) * V("tw") * (V("r") * V("αf") + V("α")).Group()),
            "(105)" => (n / (V("An") * rg)).Power(V("n")) + mx / (V("cx") * V("Wxn,min") * rg)
                + my / (V("cy") * V("Wyn,min") * rg),
            "(107)" => V("γu") / (V("Ru") * gc) * (n / V("An") - V("M").Abs() / (V("δ") * V("Wtn"))).Abs(),
            "(109)" => n / (V("φe") * area * rg),
            "(111)" => n / (V("c") * V("φy") * area * rg),
            "(115)" => n / (V(Has("φx") ? "φx" : "φy") * area * rg),
            "(116)" => n / (V("φexy") * area * rg),
            "(120)" => n / (V("φey") * area * rg) + mx / (V("cx") * V("δx") * V("Wx,min") * rg),
            "(121)" => n / (V("φex") * area * rg) + my / (V("cy") * V("δy") * V("Wy,min") * rg),
            "(121а)" => n / (area * rg) * (C(1) / V("φex") + C(1) / V("φey") - C(1)).Group(),
            _ => null
        };
        if (Matches(expr)) return expr;
        if (check.Formula == "(70)")
        {
            expr = bending - my / (V("Wcy").Abs() * rg);
            if (Matches(expr)) return expr;
        }

        // Для табличных ограничений делим фактическое значение на принятое предельное.
        // В частности, при учёте уменьшенной площади это отношение может не совпасть с Кисп.
        if (check.Applied is not double actual || check.Allowable is not double limit || limit <= 0)
            return null;
        string symbol = check.Clause switch
        {
            "10.4.1" => "λ",
            "7.3.8" or "9.4.7" => "λ_{f}",
            "8.5.1" or "8.5.3" or "9.4.2" => "λ_{w}",
            _ => "X"
        };
        var quotient = Term(symbol, actual) / Term(symbol == "X" ? "X_{lim}" : symbol + "^{lim}", limit);
        return Matches(quotient) ? quotient : null;
    }
}
