using Microsoft.AspNetCore.Identity;

namespace Domain.Identity;

/// <summary>
/// Role claim constants for the four platform roles defined in the SRS.
/// </summary>
public static class Roles
{
    public const string Admin = "Admin";
    public const string Instructor = "Instructor";
    public const string Student = "Student";

    public static readonly string[] All = [Admin, Instructor, Student];
}
