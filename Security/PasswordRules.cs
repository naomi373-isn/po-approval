using System.Security.Cryptography;

namespace PoApproval.Security;

// Password rules and temporary passwords. Hashing and checking passwords is done by ASP.NET Core Identity.
// Identity enforces the same rules (see AuthSetup); this gives friendly messages first.
public static class PasswordRules
{
    // At least 10 characters, with upper case, lower case, a number and a symbol.
    public static string? Weakness(string? password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < 10) return "The password must be at least 10 characters long.";
        if (!password.Any(char.IsUpper)) return "The password needs at least one capital letter.";
        if (!password.Any(char.IsLower)) return "The password needs at least one small letter.";
        if (!password.Any(char.IsDigit)) return "The password needs at least one number.";
        if (password.All(char.IsLetterOrDigit)) return "The password needs at least one symbol, for example # or !.";
        return null;
    }

    // A temporary password for new accounts and resets. The person must change it at first sign-in.
    public static string Temporary()
    {
        const string upper = "ABCDEFGHJKLMNPQRSTUVWXYZ", lower = "abcdefghijkmnpqrstuvwxyz", digits = "23456789", symbols = "#!@$%";
        var chars = new List<char>
        {
            upper[RandomNumberGenerator.GetInt32(upper.Length)], lower[RandomNumberGenerator.GetInt32(lower.Length)],
            digits[RandomNumberGenerator.GetInt32(digits.Length)], symbols[RandomNumberGenerator.GetInt32(symbols.Length)]
        };
        var all = upper + lower + digits;
        while (chars.Count < 12) chars.Add(all[RandomNumberGenerator.GetInt32(all.Length)]);
        return new string(chars.OrderBy(_ => RandomNumberGenerator.GetInt32(1000)).ToArray());
    }
}
