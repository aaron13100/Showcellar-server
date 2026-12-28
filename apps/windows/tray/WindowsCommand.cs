// SlopTank modification notice: added or changed by SlopTank on 2026-12-28.
using System.Linq;
using System.Text;

namespace Showcellar.Windows;

internal static class WindowsCommand
{
    public static string Arguments(params string[] values) => string.Join(" ", values.Select(Quote));

    private static string Quote(string value)
    {
        if (value.Length != 0 && !value.Any(c => char.IsWhiteSpace(c) || c == '"'))
        {
            return value;
        }

        // The Windows argument parser treats backslashes specially only before a quote.
        var result = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var character in value)
        {
            if (character == '\\')
            {
                backslashes++;
                continue;
            }

            result.Append('\\', character == '"' ? backslashes * 2 + 1 : backslashes);
            result.Append(character);
            backslashes = 0;
        }

        return result.Append('\\', backslashes * 2).Append('"').ToString();
    }
}
