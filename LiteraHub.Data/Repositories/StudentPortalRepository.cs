using Dapper;
using System.Data;
using LiteraHub.Core.Models;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Security;

namespace LiteraHub.Data.Repositories;

public sealed class StudentPortalInfo
{
    public string StudentNo { get; set; } = "";
    public string FullName { get; set; } = "";
    public string Username { get; set; } = "";
}

public sealed class StudentPortalRepository(IDbConnectionFactory factory, ISessionContext session)
{
    public async Task<StudentPortalInfo?> GetOwnAsync()
    {
        var actor = session.Current;
        if (actor is null || !StudentAccountPolicy.IsStudentRole(actor.RoleName) || actor.StudentId is not > 0) return null;
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        var result = await db.QuerySingleOrDefaultAsync<StudentPortalInfo>($$"""
            SELECT s.StudentNo, CONCAT_WS(' ',s.FirstName,NULLIF(s.MiddleName,''),s.LastName) AS FullName,u.Username
            FROM dbo.Users u JOIN dbo.Roles r ON r.RoleId=u.RoleId JOIN dbo.Students s ON s.StudentId=u.StudentId
            WHERE {{AccountEligibility.Sql}} AND {{AccountEligibility.OwnSession}};
            """, new { userId = actor.UserId, sessionRole = actor.RoleName, sessionStudentId = actor.StudentId, sessionVersion = actor.SessionVersion });
        return session.Current == actor ? result : null;
    }
    // Student self-service is a separate path. Staff StudentsEdit permission is never granted.
    private UserSession RequireStudent()
    {
        var actor = session.Current;
        if (actor is null || !StudentAccountPolicy.IsStudentRole(actor.RoleName) || actor.StudentId is not > 0)
            throw new UnauthorizedAccessException("Student account required.");
        return actor;
    }

    private static async Task<Student?> ReadOwnStudentAsync(System.Data.Common.DbConnection db,
        System.Data.Common.DbTransaction? tx, UserSession actor)
    {
        // Serializable save transactions retain eligibility locks until commit.
        string hint = tx is null ? "" : "WITH (UPDLOCK,HOLDLOCK)";
        return await db.QuerySingleOrDefaultAsync<Student>($$"""
            SELECT s.StudentId,s.StudentNo,s.FirstName,s.MiddleName,s.LastName,
                   s.HouseNo,s.Street,s.Municipality,s.CityProvince,s.ZipCode,
                   s.RegionCode,s.ProvinceCode,s.CityMunicipalityCode,s.BarangayCode,s.RegionName,s.BarangayName,
                   s.BirthDate,s.Gender,s.MobileNo,s.LandlineNo,s.Email,s.IsActive,s.CreatedAt
            FROM dbo.Users u JOIN dbo.Roles r ON r.RoleId=u.RoleId
            JOIN dbo.Students s {{hint}} ON s.StudentId=u.StudentId
            WHERE {{AccountEligibility.Sql}} AND {{AccountEligibility.OwnSession}};
            """, new
        {
            userId = actor.UserId,
            sessionRole = actor.RoleName,
            sessionStudentId = actor.StudentId,
            sessionVersion = actor.SessionVersion
        }, tx);
    }

    public async Task<Student?> GetOwnDetailsAsync()
    {
        var actor = RequireStudent();
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        var result = await ReadOwnStudentAsync(db, null, actor);
        if (session.Current != actor) throw new UnauthorizedAccessException("Student session changed.");
        return result;
    }

    private static StudentInput Snapshot(Student s) => new(s.StudentNo, s.FirstName, s.MiddleName, s.LastName,
        s.HouseNo, s.Street, s.Municipality, s.CityProvince, s.ZipCode, s.BirthDate, s.Gender, s.MobileNo, s.LandlineNo, s.Email)
    {
        RegionCode = s.RegionCode,
        ProvinceCode = s.ProvinceCode,
        CityMunicipalityCode = s.CityMunicipalityCode,
        BarangayCode = s.BarangayCode,
        RegionName = s.RegionName,
        BarangayName = s.BarangayName
    };

    // The caller supplies the record originally displayed and validated input, not a mutable account identity.
    // The database rechecks ownership, live role, active state, credential setup and session version.
    public async Task<bool> UpdateOwnDetailsAsync(Student expected, StudentInput input)
    {
        ArgumentNullException.ThrowIfNull(expected); ArgumentNullException.ThrowIfNull(input);
        var actor = RequireStudent();
        if (actor.StudentId != expected.StudentId || !string.Equals(expected.StudentNo, input.StudentNo, StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Only your own personal information can be updated. Student ID cannot change.");
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        var current = await ReadOwnStudentAsync(db, tx, actor);
        if (current is null || current.StudentId != expected.StudentId || session.Current != actor)
            throw new UnauthorizedAccessException("Student session is no longer valid.");
        // Avoid silently overwriting changes made since the editor was opened.
        if (Snapshot(current) != Snapshot(expected)) return false;
        var args = new DynamicParameters(input); args.Add("studentId", current.StudentId);
        int affected = await db.ExecuteAsync("""
            UPDATE dbo.Students SET FirstName=@FirstName,MiddleName=@MiddleName,LastName=@LastName,
                HouseNo=@HouseNo,Street=@Street,Municipality=@Municipality,CityProvince=@CityProvince,
                ZipCode=@ZipCode,RegionCode=@RegionCode,ProvinceCode=@ProvinceCode,
                CityMunicipalityCode=@CityMunicipalityCode,BarangayCode=@BarangayCode,
                RegionName=@RegionName,BarangayName=@BarangayName,BirthDate=@BirthDate,Gender=@Gender,
                MobileNo=@MobileNo,LandlineNo=@LandlineNo,Email=@Email
            WHERE StudentId=@studentId AND IsActive=1;
            """, args, tx);
        if (affected != 1) return false;
        await AuditWriter.WriteAsync(db, tx, actor, new AuditEvent(AuditModule.Students, AuditAction.Updated, current.StudentId));
        if (session.Current != actor) throw new UnauthorizedAccessException("Student session changed.");
        await tx.CommitAsync(); return true;
    }

    private const string SelectBooks = """
        SELECT
            b.BookId, b.Isbn, b.Title, b.Description,
            b.CategoryId, c.Name AS CategoryName,
            b.StatusId,
            CASE WHEN b.InventoryInitialized=0 OR b.TotalCopies=0 THEN s.Name
                 WHEN inventory.ConditionCount>1 THEN N'Mixed'
                 WHEN inventory.KnownCondition IS NULL THEN N'Unassessed'
                 ELSE COALESCE(cs.Name,s.Name) END AS StatusName,
            CAST(CASE WHEN b.InventoryInitialized=0 THEN CASE WHEN s.IsActive=1 AND s.IsBorrowable=1 THEN 1 ELSE 0 END
                 WHEN b.AvailableCopies>0 THEN 1 ELSE 0 END AS bit) AS ConditionAllowsBorrowing,
            b.TotalCopies, b.AvailableCopies,
            inventory.ConditionalCopies, inventory.UnassessedCopies, inventory.ProvisionalCopies,
            CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.Settings WHERE SettingKey=N'ConditionalLendingEnabled' AND SettingValue=N'1') THEN 1 ELSE 0 END AS bit) AS ConditionalLendingEnabled,
            b.CoverPath, b.IsActive, b.CreatedAt,
            COALESCE((
                SELECT STRING_AGG(
                    CONCAT(a.FirstName, ' ', a.LastName), ', ')
                FROM dbo.BookAuthors ba
                INNER JOIN dbo.Authors a
                    ON a.AuthorId = ba.AuthorId
                WHERE ba.BookId = b.BookId
            ), '') AS Authors
        FROM dbo.Books b
        INNER JOIN dbo.Categories c
            ON c.CategoryId = b.CategoryId
        INNER JOIN dbo.BookStatuses s
            ON s.StatusId = b.StatusId
        OUTER APPLY (
            SELECT COUNT(DISTINCT ISNULL(c.ConditionStatusId,0)) AS ConditionCount, MIN(c.ConditionStatusId) AS KnownCondition,
                COUNT(CASE WHEN c.State=N'Available' AND c.Eligibility=N'Conditional' AND c.IsProvisional=0 AND st.IsActive=1 AND st.Name=N'Poor' THEN 1 END) AS ConditionalCopies,
                COUNT(CASE WHEN c.ConditionStatusId IS NULL THEN 1 END) AS UnassessedCopies,
                COUNT(CASE WHEN c.IsProvisional=1 THEN 1 END) AS ProvisionalCopies
            FROM dbo.BookCopies c LEFT JOIN dbo.BookStatuses st ON st.StatusId=c.ConditionStatusId WHERE c.BookId=b.BookId AND c.State<>N'Retired'
        ) inventory
        LEFT JOIN dbo.BookStatuses cs ON cs.StatusId=inventory.KnownCondition
        """;

    public async Task<IReadOnlyList<Book>> GetBooksAsync()
    {
        var actor = session.Current;
        if (actor is null || !StudentAccountPolicy.IsStudentRole(actor.RoleName) || actor.StudentId is not > 0)
            throw new UnauthorizedAccessException("Student account required.");
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        int valid = await db.ExecuteScalarAsync<int>($$"""
            SELECT COUNT(*) FROM dbo.Users u JOIN dbo.Roles r ON r.RoleId=u.RoleId
            WHERE {{AccountEligibility.Sql}} AND {{AccountEligibility.OwnSession}};
            """, new { userId = actor.UserId, sessionRole = actor.RoleName, sessionStudentId = actor.StudentId, sessionVersion = actor.SessionVersion }, tx);
        if (valid != 1) throw new UnauthorizedAccessException("Student session is no longer valid.");
        var books = (await db.QueryAsync<Book>(SelectBooks + " WHERE b.IsActive=1 ORDER BY b.Title,b.BookId;", transaction: tx)).ToList();
        var categories = await db.QueryAsync<(int BookId, string Name)>("""
            SELECT bc.BookId,c.Name FROM dbo.BookCategories bc JOIN dbo.Categories c ON c.CategoryId=bc.CategoryId
            JOIN dbo.Books b ON b.BookId=bc.BookId WHERE b.IsActive=1 ORDER BY c.Name;
            """, transaction: tx);
        var groups = categories.ToLookup(x => x.BookId, x => x.Name);
        foreach (var book in books) { book.CategoryNames = groups[book.BookId].ToList(); if (book.CategoryNames.Count == 0) book.CategoryNames.Add(book.CategoryName); }
        if (session.Current != actor) throw new UnauthorizedAccessException("Student session changed.");
        await tx.CommitAsync(); return books;
    }
}
