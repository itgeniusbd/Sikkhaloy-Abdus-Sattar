using Microsoft.Extensions.Configuration;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.SyncApi.Services;

var failed = 0;

void Check(string name, bool ok)
{
    Console.WriteLine((ok ? "OK  " : "FAIL") + "  " + name);
    if (!ok)
        failed++;
}

var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
{
    ["Jwt:Key"] = "jwt-auth-check-secret-key-32-chars!!",
    ["Jwt:Issuer"] = "sikkhaloy-hybrid",
    ["Jwt:LifetimeHours"] = "12",
    ["Jwt:RefreshGraceHours"] = "12",
    ["Jwt:MaxSessionDays"] = "30"
}).Build();

var tokens = new JwtTokenService(config);

Check("Student and Teacher are persistent roles; Admin, Sub-Admin, Authority, Donor are not",
    AuthSessionPolicy.IsPersistentRole("Student")
    && AuthSessionPolicy.IsPersistentRole("Teacher")
    && AuthSessionPolicy.IsPersistentRole("student")
    && !AuthSessionPolicy.IsPersistentRole("Admin")
    && !AuthSessionPolicy.IsPersistentRole("Sub-Admin")
    && !AuthSessionPolicy.IsPersistentRole("Authority")
    && !AuthSessionPolicy.IsPersistentRole("Sub-Authority")
    && !AuthSessionPolicy.IsPersistentRole("Donor")
    && !AuthSessionPolicy.IsPersistentRole(""));

var adminSession = new SessionSnapshot { UserName = "office.admin", Role = "Admin", SchoolID = 1, RegistrationID = 1, EducationYearID = 1 };
var subSession = new SessionSnapshot { UserName = "office.sub", Role = "Sub-Admin", SchoolID = 1, RegistrationID = 2, EducationYearID = 1 };
var studentSession = new SessionSnapshot { UserName = "stu.one", Role = "Student", SchoolID = 1, RegistrationID = 3, EducationYearID = 1, StudentID = 9 };
var teacherSession = new SessionSnapshot { UserName = "tea.one", Role = "Teacher", SchoolID = 1, RegistrationID = 4, EducationYearID = 1, TeacherID = 5 };

var admin = tokens.Create(adminSession, DateTimeOffset.UtcNow, "stamp-admin");
var sub = tokens.Create(subSession, DateTimeOffset.UtcNow, "stamp-sub");
var student = tokens.Create(studentSession, DateTimeOffset.UtcNow, "stamp-stu");
var teacher = tokens.Create(teacherSession, DateTimeOffset.UtcNow, "stamp-tea");

Check("Admin access token lasts about 12 hours (office policy from Jwt:LifetimeHours)",
    admin.ExpiresAt - DateTimeOffset.UtcNow is var adminLife
    && adminLife > TimeSpan.FromHours(11.5) && adminLife < TimeSpan.FromHours(12.5));

Check("Sub-Admin access token uses the same office lifetime as Admin",
    Math.Abs((sub.ExpiresAt - admin.ExpiresAt).TotalMinutes) < 1);

Check("Student access token lasts about 24 hours (persistent default), not the office 12 hours",
    student.ExpiresAt - DateTimeOffset.UtcNow is var stuLife
    && stuLife > TimeSpan.FromHours(23.5) && stuLife < TimeSpan.FromHours(24.5));

Check("Teacher access token uses the same persistent lifetime as Student",
    Math.Abs((teacher.ExpiresAt - student.ExpiresAt).TotalMinutes) < 1);

Check("A still-valid Admin token can be refreshed", tokens.CheckForRefresh(admin.Token).Ok);
Check("A still-valid Student token can be refreshed", tokens.CheckForRefresh(student.Token).Ok);

var studentExpired = tokens.CheckForRefresh(student.Token);
// Can't easily backdate exp without forging; instead wrap with a custom clock by creating a token
// and inspecting grace policy via a token built with an old auth_time through reflected create...
// Build an expired-looking token by using a dedicated helper: reuse CheckForRefresh on a handmade expired JWT.

var oldAuth = DateTimeOffset.UtcNow.AddDays(-40);
var adminOld = tokens.Create(adminSession, oldAuth, "stamp-admin");
var studentOld = tokens.Create(studentSession, oldAuth, "stamp-stu");

Check("Admin refresh is refused 40 days after password login (MaxSessionDays=30)",
    !tokens.CheckForRefresh(adminOld.Token).Ok
    && tokens.CheckForRefresh(adminOld.Token).Error == "login.expired");

Check("Student refresh is still allowed 40 days after password login (no session-day cap)",
    tokens.CheckForRefresh(studentOld.Token).Ok);

Check("Password stamp is kept on a Student token",
    studentExpired.Ok && JwtTokenService.StampMatches(studentExpired.PasswordStamp, "stamp-stu"));

Check("A different password stamp does not match",
    !JwtTokenService.StampMatches("stamp-stu", "stamp-other"));

Check("Tokens made before the stamp claim still pass the stamp check (empty vs current)",
    JwtTokenService.StampMatches(null, "stamp-stu"));

Check("A broken token is refused",
    !tokens.CheckForRefresh("not-a-jwt").Ok);

Check("An empty token is refused",
    !tokens.CheckForRefresh("").Ok);

Console.WriteLine();
if (failed == 0)
{
    Console.WriteLine("All checks passed.");
    return 0;
}

Console.WriteLine(failed + " check(s) failed.");
return 1;
