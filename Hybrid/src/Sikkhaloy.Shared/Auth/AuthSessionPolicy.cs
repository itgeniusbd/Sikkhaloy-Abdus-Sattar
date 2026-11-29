namespace Sikkhaloy.Shared.Auth;

/// <summary>
/// Student and Teacher stay signed in until they log out. Admin, Sub-Admin, Authority and Donor keep the shorter token policy.
/// </summary>
public static class AuthSessionPolicy
{
    public const int DefaultPersistentLifetimeHours = 24;
    public const int DefaultPersistentRefreshGraceHours = 24 * 365;
    public const int DefaultPersistentMaxSessionDays = 0;
    public const int DefaultPersistentCookieDays = 365;
    public const int DefaultPersistentRefreshDays = 365;

    public static bool IsPersistentRole(string? role) =>
        string.Equals(role, "Student", StringComparison.OrdinalIgnoreCase)
        || string.Equals(role, "Teacher", StringComparison.OrdinalIgnoreCase);
}
