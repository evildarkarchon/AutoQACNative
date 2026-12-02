namespace AutoQACNative.Core.SkipList;

/// <summary>
/// Case-insensitive filename-only wildcard matcher supporting '*' (zero or more characters)
/// and '?' (exactly one character), with zero regex metacharacter leakage or ReDoS risk.
/// </summary>
internal static class SkipListGlobMatcher
{
    public static bool IsMatch(ReadOnlySpan<char> fileName, ReadOnlySpan<char> pattern)
    {
        var textIndex = 0;
        var patternIndex = 0;
        var lastStarPatternIndex = -1;
        var lastStarTextIndex = 0;

        while (textIndex < fileName.Length)
        {
            if (patternIndex < pattern.Length
                && (pattern[patternIndex] == '?'
                    || char.ToUpperInvariant(pattern[patternIndex]) == char.ToUpperInvariant(fileName[textIndex])))
            {
                textIndex++;
                patternIndex++;
            }
            else if (patternIndex < pattern.Length && pattern[patternIndex] == '*')
            {
                lastStarPatternIndex = patternIndex;
                lastStarTextIndex = textIndex;
                patternIndex++;
            }
            else if (lastStarPatternIndex >= 0)
            {
                patternIndex = lastStarPatternIndex + 1;
                lastStarTextIndex++;
                textIndex = lastStarTextIndex;
            }
            else
            {
                return false;
            }
        }

        while (patternIndex < pattern.Length && pattern[patternIndex] == '*')
        {
            patternIndex++;
        }

        return patternIndex == pattern.Length;
    }

    public static bool ContainsPathSeparator(string value)
        => value.IndexOfAny(['\\', '/', ':']) >= 0;

    public static bool ContainsWildcard(string value)
        => value.IndexOfAny(['*', '?']) >= 0;
}
