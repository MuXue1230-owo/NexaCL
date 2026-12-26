using System.Globalization;
using System.Text;

namespace Nexa.Services.Accounts;

internal static class CloudProfileIdentity
{
    internal static bool ValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 32 && name is not ("." or "..") &&
        name == name.Trim() && name.EnumerateRunes().All(c =>
            Rune.IsLetterOrDigit(c) || c.Value is ' ' or '_' or '-' or '.' ||
            Rune.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or
                UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark);
}
