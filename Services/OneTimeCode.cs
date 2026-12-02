using System.Text.RegularExpressions;

namespace DynamicIsland.Services;

/// <summary>Finds a sign-in / verification code in a message ("Your code is 482 913"), so the card can offer to copy it.</summary>
public static class OneTimeCode
{
    private static readonly Regex Words = new(
        @"(code|código|codigo|cód|otp|pin|passcode|verif|senha|password|contraseña|kod|код|пароль|验证码)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // 4…8 digits, or two groups of three ("482 913", "123-456"); not part of a longer number, a price, a time or a date
    private static readonly Regex Digits = new(@"(?<![\d.,:/])(?<!\d-)(\d{3}[ -]?\d{3}|\d{4,8})(?![\d.,:/%]|-\d)", RegexOptions.CultureInvariant);

    /// <summary>The code without spaces or dashes, or null when the message has none.</summary>
    public static string? Find(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || !Words.IsMatch(text)) return null;
        var m = Digits.Match(text);
        return m.Success ? m.Groups[1].Value.Replace(" ", "").Replace("-", "") : null;
    }
}
