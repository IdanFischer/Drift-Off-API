using Drift.Core.Accounts;

namespace Drift.Tests;

public class AccountRulesTests
{
    private static Dictionary<string, string[]> Validate(
        string email = "sam@example.com", string password = "correct horse", string name = "Sam", string zone = "Asia/Jerusalem") =>
        AccountRules.ValidateSignUp(email, password, name, zone);

    [Fact]
    public void A_normal_sign_up_is_valid() => Assert.Empty(Validate());

    [Theory]
    [InlineData("sam")]
    [InlineData("sam@")]
    [InlineData("@example.com")]
    [InlineData("sam@example")]
    [InlineData("sam@@example.com")]
    [InlineData("sam smith@example.com")]
    [InlineData("sam@example..com")]
    public void Bad_emails_are_rejected(string email) => Assert.Contains("email", Validate(email: email).Keys);

    [Fact]
    public void Emails_are_trimmed_and_lower_cased() =>
        Assert.Equal("sam@example.com", AccountRules.NormalizeEmail("  Sam@Example.COM "));

    [Theory]
    [InlineData(7, false)]
    [InlineData(8, true)]
    [InlineData(128, true)]
    [InlineData(129, false)]
    public void Passwords_must_be_8_to_128_characters(int length, bool valid) =>
        Assert.Equal(valid, !Validate(password: new string('x', length)).ContainsKey("password"));

    [Theory]
    [InlineData("   ")]
    [InlineData("")]
    public void A_blank_name_is_rejected(string name) => Assert.Contains("displayName", Validate(name: name).Keys);

    [Fact]
    public void A_name_over_80_characters_is_rejected() => Assert.Contains("displayName", Validate(name: new string('a', 81)).Keys);

    [Theory]
    [InlineData("Mars/Olympus_Mons")]
    [InlineData("")]
    public void Unknown_time_zones_are_rejected(string zone) => Assert.Contains("timeZone", Validate(zone: zone).Keys);

    [Theory]
    [InlineData("America/New_York")]
    [InlineData("UTC")]
    public void Iana_time_zones_are_accepted(string zone) => Assert.Empty(Validate(zone: zone));
}
