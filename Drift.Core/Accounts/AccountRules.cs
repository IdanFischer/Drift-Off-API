namespace Drift.Core.Accounts;

/// <summary>Rules for new accounts, kept out of the controller so they can be tested directly.</summary>
public static class AccountRules
{
    public const int MinPasswordLength = 8;
    public const int MaxPasswordLength = 128;
    public const int MaxEmailLength = 320;
    public const int MaxDisplayNameLength = 80;

    /// <summary>Emails are compared trimmed and lower-cased, so "Sam@Example.com " and "sam@example.com" are one account.</summary>
    public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    /// <summary>Problems with a sign-up, keyed by field name (camelCase, like the JSON), so the form can show each next to its input.</summary>
    public static Dictionary<string, string[]> ValidateSignUp(string email, string password, string displayName, string timeZone)
    {
        var errors = new Dictionary<string, string[]>();

        if (!LooksLikeEmail(NormalizeEmail(email))) errors["email"] = ["Enter a valid email address."];

        if (PasswordProblem(password) is { } problem) errors["password"] = [problem];

        var name = displayName.Trim();
        if (name.Length == 0) errors["displayName"] = ["Enter your name."];
        else if (name.Length > MaxDisplayNameLength) errors["displayName"] = [$"Name can't be longer than {MaxDisplayNameLength} characters."];

        if (!IsIanaTimeZone(timeZone)) errors["timeZone"] = ["Unknown time zone. Use an IANA id such as Asia/Jerusalem."];

        return errors;
    }

    /// <summary>What's wrong with a new password, or null if it's fine. Used by sign-up and password reset.</summary>
    public static string? PasswordProblem(string password) =>
        password.Length < MinPasswordLength ? $"Password must be at least {MinPasswordLength} characters."
        : password.Length > MaxPasswordLength ? $"Password can't be longer than {MaxPasswordLength} characters."
        : null;

    /// <summary>
    /// A deliberately loose check: one @, something before it, a dotted domain after it, no spaces.
    /// The only real proof of an address is a confirmation email; this just catches typos.
    /// </summary>
    public static bool LooksLikeEmail(string email)
    {
        if (email.Length > MaxEmailLength || email.Any(char.IsWhiteSpace)) return false;
        var at = email.IndexOf('@');
        if (at <= 0 || at != email.LastIndexOf('@')) return false;
        var domain = email[(at + 1)..];
        var dot = domain.IndexOf('.');
        return dot > 0 && dot < domain.Length - 1 && !domain.Contains("..");
    }

    /// <summary>Bedtimes are converted with this zone, so it has to be one the server knows, in IANA form (what browsers report).</summary>
    public static bool IsIanaTimeZone(string id) =>
        id.Length is > 0 and <= 64 && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) && zone.HasIanaId;
}
