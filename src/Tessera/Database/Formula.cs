using System.Globalization;

namespace Tessera.Database;

/// <summary>
/// Small expression language for formula properties: numbers, "text", true/false, prop("Name"),
/// + - * / % ^, comparisons, and/or/not and the functions in <see cref="Call"/>.
/// Values are double, string, bool, DateTime or null.
/// </summary>
public sealed class Formula
{
    readonly string _s;
    readonly Func<string, object?> _prop;
    int _i;

    Formula(string s, Func<string, object?> prop) => (_s, _prop) = (s, prop);

    public static object? Evaluate(string source, Func<string, object?> prop)
    {
        var f = new Formula(source, prop);
        var v = f.Or();
        f.Space();
        return f._i == source.Length ? v : throw new FormatException($"Unexpected \"{source[f._i]}\"");
    }

    void Space() { while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++; }

    bool Take(string token)
    {
        Space();
        if (string.CompareOrdinal(_s, _i, token, 0, token.Length) != 0) return false;
        int end = _i + token.Length;
        if (char.IsLetter(token[0]) && end < _s.Length && char.IsLetterOrDigit(_s[end])) return false;
        _i = end;
        return true;
    }

    void Need(string token) { if (!Take(token)) throw new FormatException($"Expected \"{token}\""); }

    object? Or() { var a = And(); while (Take("or") || Take("||")) { var b = And(); a = Truth(a) || Truth(b); } return a; }
    object? And() { var a = Compare(); while (Take("and") || Take("&&")) { var b = Compare(); a = Truth(a) && Truth(b); } return a; }

    object? Compare()
    {
        var a = Sum();
        foreach (var op in (string[])["==", "!=", "<=", ">=", "<", ">"])
            if (Take(op))
            {
                int c = Order(a, Sum());
                return op switch { "==" => c == 0, "!=" => c != 0, "<=" => c <= 0, ">=" => c >= 0, "<" => c < 0, _ => c > 0 };
            }
        return a;
    }

    object? Sum()
    {
        var a = Product();
        while (true)
        {
            if (Take("+")) { var b = Product(); a = a is string || b is string ? Text(a) + Text(b) : Number(a) + Number(b); }
            else if (Take("-")) a = Number(a) - Number(Product());
            else return a;
        }
    }

    object? Product()
    {
        var a = Unary();
        while (true)
        {
            if (Take("*")) a = Number(a) * Number(Unary());
            else if (Take("/")) a = Number(a) / Number(Unary());
            else if (Take("%")) a = Number(a) % Number(Unary());
            else return a;
        }
    }

    object? Unary()
    {
        if (Take("-")) return -Number(Unary());
        if (Take("not") || (Peek(1) != '=' && Take("!"))) return !Truth(Unary());
        var a = Atom();
        return Take("^") ? Math.Pow(Number(a), Number(Unary())) : a;
    }

    char Peek(int n) { Space(); return _i + n < _s.Length ? _s[_i + n] : '\0'; }

    object? Atom()
    {
        char c = Peek(0);
        if (c == '(') { _i++; var v = Or(); Need(")"); return v; }
        if (c == '"')
        {
            int end = _s.IndexOf('"', _i + 1);
            if (end < 0) throw new FormatException("Text is missing its closing quote");
            var v = _s[(_i + 1)..end];
            _i = end + 1;
            return v;
        }
        int start = _i;
        if (char.IsDigit(c) || c == '.')
        {
            while (_i < _s.Length && (char.IsDigit(_s[_i]) || _s[_i] == '.')) _i++;
            return double.TryParse(_s[start.._i], CultureInfo.InvariantCulture, out var n) ? n : throw new FormatException("Invalid number");
        }
        while (_i < _s.Length && char.IsLetterOrDigit(_s[_i])) _i++;
        string name = _s[start.._i];
        if (name.Length == 0) throw new FormatException(c == '\0' ? "The formula is not finished" : $"Unexpected \"{c}\"");
        if (name == "true") return true;
        if (name == "false") return false;
        Need("(");
        var args = new List<object?>();
        if (!Take(")"))
        {
            do args.Add(Or()); while (Take(","));
            Need(")");
        }
        return Call(name, args);
    }

    object? Call(string name, List<object?> a)
    {
        object? Arg(int n) => n < a.Count ? a[n] : throw new FormatException($"{name}() needs more values");
        double N(int n) => Number(Arg(n));
        string S(int n) => Text(Arg(n));
        DateTime? D(int n) => Arg(n) is DateTime d ? d : null;
        return name switch
        {
            "prop" => _prop(S(0)),
            "if" => Truth(Arg(0)) ? Arg(1) : Arg(2),
            "concat" => string.Concat(a.Select(Text)),
            "length" => (double)S(0).Length,
            "lower" => S(0).ToLower(CultureInfo.CurrentCulture),
            "upper" => S(0).ToUpper(CultureInfo.CurrentCulture),
            "contains" => S(0).Contains(S(1), StringComparison.CurrentCultureIgnoreCase),
            "replace" => S(1).Length == 0 ? S(0) : S(0).Replace(S(1), S(2)),
            "empty" => Text(Arg(0)).Length == 0,
            "toNumber" => N(0),
            "format" => S(0),
            "round" => Math.Round(N(0), a.Count > 1 ? Math.Clamp((int)N(1), 0, 15) : 0, MidpointRounding.AwayFromZero),
            "floor" => Math.Floor(N(0)),
            "ceil" => Math.Ceiling(N(0)),
            "abs" => Math.Abs(N(0)),
            "sqrt" => Math.Sqrt(N(0)),
            "min" => a.Min(Number),
            "max" => a.Max(Number),
            "sum" => a.Sum(Number),
            "now" => DateTime.Now,
            "today" => DateTime.Today,
            "year" => D(0)?.Year is { } y ? (double)y : null,
            "month" => D(0)?.Month is { } m ? (double)m : null,
            "day" => D(0)?.Day is { } d ? (double)d : null,
            "dateAdd" => D(0) is { } from ? Add(from, N(1), S(2)) : null,
            "dateBetween" => D(0) is { } x && D(1) is { } z ? Between(x, z, S(2)) : null,
            "formatDate" => D(0)?.ToString(S(1), CultureInfo.CurrentCulture),
            _ => throw new FormatException($"Unknown function {name}()"),
        };
    }

    static DateTime Add(DateTime d, double n, string unit) => unit switch
    {
        "years" => d.AddYears((int)n), "months" => d.AddMonths((int)n), "weeks" => d.AddDays(7 * n), "days" => d.AddDays(n),
        "hours" => d.AddHours(n), "minutes" => d.AddMinutes(n), _ => throw new FormatException($"Unknown unit \"{unit}\""),
    };

    static double Between(DateTime a, DateTime b, string unit) => unit switch
    {
        "years" => Months(a, b) / 12, "months" => Months(a, b), "weeks" => Math.Truncate((a - b).TotalDays / 7), "days" => Math.Truncate((a - b).TotalDays),
        "hours" => Math.Truncate((a - b).TotalHours), "minutes" => Math.Truncate((a - b).TotalMinutes), _ => throw new FormatException($"Unknown unit \"{unit}\""),
    };

    static int Months(DateTime a, DateTime b)
    {
        if (a < b) return -Months(b, a);
        int m = (a.Year - b.Year) * 12 + a.Month - b.Month;
        return b.AddMonths(m) > a ? m - 1 : m;
    }

    public static bool Truth(object? v) => v switch { null => false, bool b => b, double d => d != 0, string s => s.Length > 0, _ => true };

    public static double Number(object? v) => v switch
    {
        double d => d, bool b => b ? 1 : 0, null => 0,
        string s => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0,
        _ => throw new FormatException("A date cannot be used as a number"),
    };

    public static string Text(object? v) => v switch
    {
        null => "", string s => s, bool b => b ? "true" : "false",
        double d => d.ToString("0.##########", CultureInfo.InvariantCulture),
        DateTime t => t.ToString(t.TimeOfDay == default ? "d MMM yyyy" : "d MMM yyyy HH:mm", CultureInfo.CurrentCulture),
        _ => v.ToString() ?? "",
    };

    /// <summary>Order of two values; empty values come last.</summary>
    public static int Order(object? a, object? b)
    {
        if (a is null or "" || b is null or "") return (a is null or "" ? 1 : 0) - (b is null or "" ? 1 : 0);
        if (a is DateTime x && b is DateTime y) return x.CompareTo(y);
        if (a is double or bool && b is double or bool) return Number(a).CompareTo(Number(b));
        return string.Compare(Text(a), Text(b), StringComparison.CurrentCultureIgnoreCase);
    }
}
