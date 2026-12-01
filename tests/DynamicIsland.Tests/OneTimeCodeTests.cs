using DynamicIsland.Services;
using Xunit;

namespace DynamicIsland.Tests;

public class OneTimeCodeTests
{
    [Theory]
    [InlineData("Your verification code is 482913", "482913")]
    [InlineData("O seu código de acesso: 4821", "4821")]
    [InlineData("Telegram code: 51 920", null)]            // two short groups are not one code
    [InlineData("Ваш код: 123-456", "123456")]
    [InlineData("G-735102 is your Google verification code", "735102")]
    [InlineData("PIN 9087 for your login", "9087")]
    public void FindsTheCodeInASignInMessage(string text, string? code) =>
        Assert.Equal(code, OneTimeCode.Find(text));

    [Theory]
    [InlineData("See you at 18:30 tomorrow")]               // no code word
    [InlineData("Order 123456 has shipped")]                // a number, but not a code
    [InlineData("Your code costs 25.99")]                   // a price
    [InlineData("")]
    public void LeavesOtherMessagesAlone(string text) =>
        Assert.Null(OneTimeCode.Find(text));
}
