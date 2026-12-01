using System.Data.Common;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Models;
using LiteraHub.Data.Repositories;

namespace LiteraHub.Services.Students;

/// <summary>Own-record adapter for the shared StudentDetailsPage. No staff grants or lifecycle mutations.</summary>
public sealed class StudentSelfService(StudentPortalRepository portal, Student original) : IStudentService
{
    public Task<IReadOnlyList<Student>> GetAllAsync(bool includeInactive = false) =>
        throw new UnauthorizedAccessException("Student directory access is not available.");

    public async Task<Student?> GetByIdAsync(int studentId)
    {
        if (studentId != original.StudentId) return null;
        var own = await portal.GetOwnDetailsAsync();
        return own?.StudentId == studentId ? own : null;
    }

    public Task<ServiceResult> CreateAsync(StudentInput input) => Denied();
    public Task<ServiceResult> SetActiveAsync(int studentId, bool isActive) => Denied();
    public Task<ServiceResult> DeleteAsync(int studentId) => Denied();
    private static Task<ServiceResult> Denied() => Task.FromResult(ServiceResult.Fail("This action is restricted to authorized library staff."));

    public async Task<ServiceResult> UpdateAsync(int studentId, StudentInput input)
    {
        if (studentId != original.StudentId || input is null ||
            !string.Equals(input.StudentNo, original.StudentNo, StringComparison.Ordinal))
            return ServiceResult.Fail("You can only edit your own record. Student ID cannot be changed.");
        var address = StudentService.PrepareAddress(input, original, out var prepared);
        if (!address.Success) return address;
        var validation = StudentService.Validate(prepared);
        if (!validation.Success) return validation;
        var normalized = StudentService.Normalize(prepared) with { StudentNo=original.StudentNo };
        if (normalized.Gender is not ("Male" or "Female" or "Other" or "Prefer not to say"))
            return ServiceResult.Fail("Select a valid gender.");
        try
        {
            return await portal.UpdateOwnDetailsAsync(original, normalized)
                ? ServiceResult.Ok()
                : ServiceResult.Fail("Your student record has changed. Cancel and reopen Personal Information before saving again.");
        }
        catch (UnauthorizedAccessException)
        {
            return ServiceResult.Fail("Your student session is no longer valid. Sign in again.");
        }
        catch (DbException)
        {
            return ServiceResult.Fail("Unable to save your personal information. Please try again or contact the library.");
        }
    }
}
