namespace WritingAssistant.Focus;

internal static class ExcelFormulaBar
{
    public const int MaxLength = 4096;

    public static bool IsProse(string? text)
    {
        if (text is not { Length: > 0 and <= MaxLength })
            return false;

        // Classify the entire formula bar, including any prefix on an earlier line.
        string content = text.Trim();
        return content.Length > 0 && content[0] is not ('=' or '+' or '-' or '@' or '{' or '\'') &&
            content.Any(char.IsLetter) && content.Any(char.IsWhiteSpace);
    }
}
