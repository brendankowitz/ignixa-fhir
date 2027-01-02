using System.Text.RegularExpressions;

namespace Ignixa.Skills;

/// <summary>Selects and prints lines of a log, as grep does.</summary>
public static class Lines
{
    public static void Print(IEnumerable<string> lines)
    {
        foreach (string line in lines)
        {
            Console.WriteLine(line);
        }
    }

    /// <summary>Returns each line matching <paramref name="pattern"/> with the <paramref name="after"/> lines after it, once each.</summary>
    public static IEnumerable<string> Matching(IReadOnlyList<string> lines, string pattern, int after = 0, int maxMatches = int.MaxValue)
    {
        Regex regex = new(pattern);
        int printedUpTo = -1;
        int matches = 0;
        for (int i = 0; i < lines.Count && matches < maxMatches; i++)
        {
            if (!regex.IsMatch(lines[i]))
            {
                continue;
            }

            matches++;
            for (int j = Math.Max(i, printedUpTo + 1); j <= Math.Min(i + after, lines.Count - 1); j++)
            {
                yield return lines[j];
                printedUpTo = j;
            }
        }
    }
}
