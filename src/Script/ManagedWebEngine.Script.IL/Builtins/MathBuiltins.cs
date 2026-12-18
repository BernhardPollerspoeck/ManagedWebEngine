using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>The Math object (ECMAScript 2025, 21.3).</summary>
internal sealed partial class Realm
{
    private void SetUpMath()
    {
        var m = new JsObject(ObjectPrototype);
        GlobalObject.DefineOwn("Math", new PropertySlot(m, PropertyFlags.Writable | PropertyFlags.Configurable));
        foreach (var (name, value) in new[]
        {
            ("E", Math.E), ("LN10", Math.Log(10)), ("LN2", Math.Log(2)), ("LOG10E", Math.Log10(Math.E)), ("LOG2E", Math.Log2(Math.E)),
            ("PI", Math.PI), ("SQRT1_2", Math.Sqrt(0.5)), ("SQRT2", Math.Sqrt(2)),
        })
        {
            m.DefineOwn(name, new PropertySlot(value, PropertyFlags.None));
        }

        void Unary(string name, Func<double, double> f) => Method(m, name, 1, (_, a) => f(ToNumber(A(a, 0))));
        Unary("abs", Math.Abs);
        Unary("acos", Math.Acos);
        Unary("acosh", Math.Acosh);
        Unary("asin", Math.Asin);
        Unary("asinh", d => d == 0 ? d : Math.Asinh(d));
        Unary("atan", Math.Atan);
        Unary("atanh", d => d == 0 ? d : Math.Atanh(d));
        Unary("cbrt", d =>
        {
            var root = Math.Cbrt(d);
            var rounded = Math.Round(root);
            return rounded * rounded * rounded == d ? rounded : root;
        });
        Unary("ceil", Math.Ceiling);
        Unary("clz32", d => System.Numerics.BitOperations.LeadingZeroCount(ToUint32(d)));
        Unary("cos", Math.Cos);
        Unary("cosh", Math.Cosh);
        Unary("exp", Math.Exp);
        Unary("expm1", d =>
        {
            // Kahan's correction: exact to about an ulp near 0, where Math.Exp(d) - 1 loses the digits.
            var u = Math.Exp(d);
            return u == 1 ? d : u - 1 == -1 ? -1 : double.IsInfinity(u) ? u : (u - 1) * d / Math.Log(u);
        });
        Unary("floor", Math.Floor);
        Unary("fround", d => (double)(float)d);
        Unary("f16round", d => (double)(Half)d);
        Unary("log", Math.Log);
        Unary("log1p", d =>
        {
            // Kahan's correction of log(1 + d) for small d.
            var u = 1 + d;
            return u == 1 ? d : double.IsInfinity(u) ? Math.Log(u) : Math.Log(u) * d / (u - 1);
        });
        Unary("log10", Math.Log10);
        Unary("log2", Math.Log2);
        Unary("round", d =>
        {
            if (!double.IsFinite(d) || d == 0)
            {
                return d;
            }

            if (d < 0 && d >= -0.5)
            {
                return -0.0;
            }

            var floor = Math.Floor(d);
            return d - floor >= 0.5 ? floor + 1 : floor;
        });
        Unary("sign", d => double.IsNaN(d) || d == 0 ? d : Math.Sign(d));
        Unary("sin", Math.Sin);
        Unary("sinh", d => d == 0 ? d : Math.Sinh(d));
        Unary("sqrt", Math.Sqrt);
        Unary("tan", Math.Tan);
        Unary("tanh", d => d == 0 ? d : Math.Tanh(d));
        Unary("trunc", Math.Truncate);
        Method(m, "atan2", 2, (_, a) =>
        {
            var y = ToNumber(A(a, 0));
            return Math.Atan2(y, ToNumber(A(a, 1)));
        });
        Method(m, "pow", 2, (_, a) =>
        {
            var x = ToNumber(A(a, 0));
            return Power(x, ToNumber(A(a, 1)));
        });
        Method(m, "imul", 2, (_, a) =>
        {
            var x = ToInt32(A(a, 0));
            return (double)unchecked(x * ToInt32(A(a, 1)));
        });
        Method(m, "random", 0, (_, _) => Random.Shared.NextDouble());
        Method(m, "hypot", 2, (_, a) =>
        {
            var values = a.Select(ToNumber).ToList();
            if (values.Any(double.IsInfinity))
            {
                return double.PositiveInfinity;
            }

            if (values.Any(double.IsNaN))
            {
                return double.NaN;
            }

            var largest = values.Count == 0 ? 0 : values.Max(Math.Abs);
            if (largest == 0)
            {
                return 0.0;
            }

            var sum = values.Sum(v => (v / largest) * (v / largest));
            return largest * Math.Sqrt(sum);
        });
        Method(m, "max", 2, (_, a) =>
        {
            var result = double.NegativeInfinity;
            foreach (var value in a.Select(ToNumber).ToList())
            {
                result = double.IsNaN(value) || double.IsNaN(result) ? double.NaN : value > result || (value == 0 && result == 0 && !double.IsNegative(value)) ? value : result;
            }

            return result;
        });
        Method(m, "min", 2, (_, a) =>
        {
            var result = double.PositiveInfinity;
            foreach (var value in a.Select(ToNumber).ToList())
            {
                result = double.IsNaN(value) || double.IsNaN(result) ? double.NaN : value < result || (value == 0 && result == 0 && double.IsNegative(value)) ? value : result;
            }

            return result;
        });
    }
}
