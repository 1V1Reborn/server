using System.Globalization;
using System.Text.RegularExpressions;

namespace OneVOne.Photon;

/// <summary>
/// The matchmaking filters the game sends, like <c>1200 >= C1 AND 1200 &lt;= C2 AND C0 = '1v1_Clash'</c>.
/// shortcut: comparisons joined by AND only, which is all the client builds. Add OR and brackets if a build needs them.
/// </summary>
static partial class LobbyFilter
{
    [GeneratedRegex(@"^\s*('[^']*'|[\w.+-]+)\s*(>=|<=|<>|!=|=|>|<)\s*('[^']*'|[\w.+-]+)\s*$")]
    private static partial Regex Comparison();

    [GeneratedRegex(@"\s+AND\s+", RegexOptions.IgnoreCase)]
    private static partial Regex And();

    public static Func<Table, bool> Parse(string filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return _ => true;
        var tests = And().Split(filter).Select(part =>
        {
            var match = Comparison().Match(part);
            if (!match.Success) throw new FormatException($"Can't read '{part}'");
            return (Left: match.Groups[1].Value, Op: match.Groups[2].Value, Right: match.Groups[3].Value);
        }).ToList();
        return props => tests.All(t => Compare(Operand(t.Left, props), t.Op, Operand(t.Right, props)));
    }

    static object? Operand(string text, Table props) =>
        text[0] == '\'' ? text[1..^1]
        : double.TryParse(text, CultureInfo.InvariantCulture, out var number) ? number
        : props.GetValueOrDefault(text) switch { int i => (double)i, byte b => (double)b, string s => s, _ => null };

    static bool Compare(object? a, string op, object? b)
    {
        int order;
        if (a is double x && b is double y) order = x.CompareTo(y);
        else if (a is string s && b is string t) order = string.CompareOrdinal(s, t);
        else return false;
        return op switch { "=" => order == 0, "<>" or "!=" => order != 0, ">" => order > 0, "<" => order < 0, ">=" => order >= 0, _ => order <= 0 };
    }
}
