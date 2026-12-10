namespace Sikkhaloy.Shared.Auth;

public sealed class LoginRequest
{
    public string UserName { get; set; } = "";
    public string Password { get; set; } = "";
    public string DeviceId { get; set; } = "";
}

public sealed class LoginResponse
{
    public bool Succeeded { get; set; }
    public string? Error { get; set; }
    public string? AccessToken { get; set; }
    public string? RefreshToken { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public SessionSnapshot? Session { get; set; }
}

public sealed class SessionSnapshot
{
    public string UserName { get; set; } = "";
    public string Role { get; set; } = "";
    public int SchoolID { get; set; }
    public string SchoolName { get; set; } = "";
    public int RegistrationID { get; set; }
    public int EducationYearID { get; set; }
    public string DeviceId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public int StudentID { get; set; }
    public int StudentClassID { get; set; }
    public int ClassID { get; set; }
    public string StudentCode { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string SectionName { get; set; } = "";
    public int TeacherID { get; set; }
    public int EmployeeID { get; set; }

    public bool IsAuthority =>
        string.Equals(Role, "Authority", StringComparison.OrdinalIgnoreCase)
        || string.Equals(Role, "Sub-Authority", StringComparison.OrdinalIgnoreCase);

    public bool IsStudent =>
        string.Equals(Role, "Student", StringComparison.OrdinalIgnoreCase);

    public bool IsTeacher =>
        string.Equals(Role, "Teacher", StringComparison.OrdinalIgnoreCase);

    public bool IsDonor =>
        string.Equals(Role, "Donor", StringComparison.OrdinalIgnoreCase);

    /// <summary>Student and Teacher keep a long-lived login; office roles do not.</summary>
    public bool IsPersistentLogin => AuthSessionPolicy.IsPersistentRole(Role);
}

public sealed class RefreshRequest
{
    public string? RefreshToken { get; set; }
}

/// <summary>A brother or sister of the signed-in student (same school, same guardian SMS phone) the guardian can switch to.</summary>
public sealed class StudentSiblingDto
{
    public int StudentID { get; set; }
    public string Name { get; set; } = "";
    public string StudentCode { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string SectionName { get; set; } = "";
    /// <summary>Photo as a data URL (same source as the dashboard photo); null when the student has none.</summary>
    public string? PhotoDataUrl { get; set; }
}

public sealed class SwitchStudentRequest
{
    public int StudentID { get; set; }
}
