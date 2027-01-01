using System.Globalization;

namespace OneVOne;

/// <summary>The config writes amounts as maths, like "round((floor(({0}+5)/3)*210-180)*0.7)", where {0} is the player's rank level.</summary>
ref struct Formula
{
    ReadOnlySpan<char> _rest;

    public static int Evaluate(string formula, params object[] values)
    {
        var parser = new Formula { _rest = string.Format(CultureInfo.InvariantCulture, formula, values).Replace(" ", "") };
        var result = parser.Sum();
        if (!parser._rest.IsEmpty) throw new FormatException($"Can't read the formula '{formula}'");
        return (int)result;
    }

    bool Take(string text)
    {
        if (!_rest.StartsWith(text)) return false;
        _rest = _rest[text.Length..];
        return true;
    }

    double Sum()
    {
        var value = Product();
        while (true)
        {
            if (Take("+")) value += Product();
            else if (Take("-")) value -= Product();
            else return value;
        }
    }

    double Product()
    {
        var value = Power();
        while (true)
        {
            if (Take("*")) value *= Power();
            else if (Take("/")) value /= Power();
            else return value;
        }
    }

    double Power()
    {
        var value = Atom();
        return Take("^") ? Math.Pow(value, Power()) : value;
    }

    double Atom()
    {
        if (Take("-")) return -Atom();
        if (Take("round(")) return Math.Round(Inside());
        if (Take("floor(")) return Math.Floor(Inside());
        if (Take("(")) return Inside();
        var length = _rest.IndexOfAnyExcept("0123456789.");
        if (length < 0) length = _rest.Length;
        var value = double.Parse(_rest[..length], CultureInfo.InvariantCulture);
        _rest = _rest[length..];
        return value;
    }

    double Inside()
    {
        var value = Sum();
        return Take(")") ? value : throw new FormatException("Missing ) in a formula");
    }
}
