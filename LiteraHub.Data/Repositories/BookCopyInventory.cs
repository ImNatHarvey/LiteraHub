using System.Data.Common;
using Dapper;
using LiteraHub.Core.Models;

namespace LiteraHub.Data.Repositories;

// The callers hold the title's update lock and use the same transaction for
// obligations, physical copy transitions, aggregate projection and audit.
internal static class BookCopyInventory
{
    internal const string SelectCopies = """
        SELECT c.CopyId,c.BookId,c.ConditionStatusId,COALESCE(s.Name,N'Unassessed') AS Condition,
               c.State,c.Eligibility,c.DefectNotes,c.IsProvisional,c.Revision
        FROM dbo.BookCopies c LEFT JOIN dbo.BookStatuses s ON s.StatusId=c.ConditionStatusId
        """;

    internal static Task InitializeAsync(DbConnection db, DbTransaction tx, int bookId, bool legacy = true, int? actorUserId = null) =>
        db.ExecuteAsync("EXEC dbo.InitializeBookInventory @BookId,@Legacy,@ActorUserId;", new { bookId, Legacy = legacy, ActorUserId = actorUserId }, tx);

    internal static Task SyncAsync(DbConnection db, DbTransaction tx, int bookId) =>
        db.ExecuteAsync("EXEC dbo.SyncBookInventory @BookId;", new { bookId }, tx);

    internal static Task<PhysicalBookCopy?> FindAsync(DbConnection db, DbTransaction tx, int bookId, int copyId) =>
        db.QuerySingleOrDefaultAsync<PhysicalBookCopy>(SelectCopies + " WHERE c.BookId=@bookId AND c.CopyId=@copyId;", new { bookId, copyId }, tx);

    internal static async Task<PhysicalBookCopy> SelectAvailableAsync(DbConnection db, DbTransaction tx, int bookId,
        int? copyId = null, byte[]? expectedRevision = null, bool acknowledged = false)
    {
        if (acknowledged && (copyId is null || expectedRevision is null))
            throw new InvalidOperationException("Acknowledgment must refer to a specific copy and its current revision.");
        var copy = await db.QueryFirstOrDefaultAsync<PhysicalBookCopy>(SelectCopies + """
             WHERE c.BookId=@bookId AND c.State=N'Available' AND s.IsActive=1
               AND (@copyId IS NULL OR c.CopyId=@copyId)
               AND ((c.Eligibility=N'Standard' AND s.IsBorrowable=1)
                   OR (@copyId IS NOT NULL AND c.Eligibility=N'Conditional' AND s.Name=N'Poor' AND c.IsProvisional=0))
             ORDER BY c.CopyId;
            """, new { bookId, copyId }, tx) ?? throw new InvalidOperationException("No eligible physical copy is available.");
        if (expectedRevision is not null && !copy.Revision.SequenceEqual(expectedRevision))
            throw new InvalidOperationException("The copy was updated. Review its latest condition before continuing.");
        if (copy.Eligibility == "Conditional")
        {
            string? policy = await db.QuerySingleOrDefaultAsync<string>("SELECT SettingValue FROM dbo.Settings WHERE SettingKey=N'ConditionalLendingEnabled';", transaction: tx);
            if (policy != "1" || !acknowledged || expectedRevision is null || expectedRevision.Length != 8)
                throw new InvalidOperationException("Conditional lending requires an enabled policy and acknowledgment of the selected copy's current defects.");
        }
        return copy;
    }

    internal static async Task<PhysicalBookCopy> ForObligationAsync(DbConnection db, DbTransaction tx, int bookId, int? copyId, string state)
    {
        if (copyId is not int id) throw new InvalidOperationException("The physical copy link is missing. Reconcile the inventory first.");
        var copy = await FindAsync(db, tx, bookId, id);
        if (copy is null || copy.State != state) throw new InvalidOperationException("The physical copy state conflicts with its circulation record.");
        return copy;
    }

    internal static async Task MoveAsync(DbConnection db, DbTransaction tx, PhysicalBookCopy copy, string target, string kind,
        int actor, int? borrowId = null, int? requestId = null)
    {
        int changed = await db.ExecuteAsync("UPDATE dbo.BookCopies SET State=@target WHERE CopyId=@CopyId AND BookId=@BookId AND State=@State AND Revision=@Revision;",
            new { target, copy.CopyId, copy.BookId, copy.State, copy.Revision }, tx);
        if (changed != 1) throw new InvalidOperationException("Physical copy changed. Reload and try again.");
        await RecordAsync(db, tx, copy.CopyId, kind, actor, borrowId, requestId);
    }

    internal static Task RecordAsync(DbConnection db, DbTransaction tx, int copyId, string kind, int actor,
        int? borrowId = null, int? requestId = null) => db.ExecuteAsync("""
        INSERT dbo.BookCopyHistory(CopyId,Kind,ConditionStatusId,State,Eligibility,DefectNotes,IsProvisional,ActorUserId,BorrowId,RequestId)
        SELECT CopyId,@kind,ConditionStatusId,State,Eligibility,DefectNotes,IsProvisional,@actor,@borrowId,@requestId
        FROM dbo.BookCopies WHERE CopyId=@copyId;
        """, new { copyId, kind, actor, borrowId, requestId }, tx);

    internal static async Task ApplyReturnAsync(DbConnection db, DbTransaction tx, PhysicalBookCopy copy, int conditionStatusId,
        bool borrowable, string? notes, int actor, int borrowId)
    {
        string? condition = await db.QuerySingleOrDefaultAsync<string>("SELECT Name FROM dbo.BookStatuses WHERE StatusId=@conditionStatusId AND IsActive=1;", new { conditionStatusId }, tx);
        if (condition is null) throw new InvalidOperationException("Return condition is unavailable.");
        // Existing issue defects are never erased from the historical snapshot.
        // For a non-Good return, retain prior notes unless staff supplied a new assessment.
        string? defects = condition == "Good" ? null : notes ?? copy.DefectNotes;
        if (defects?.Length > 500) throw new InvalidOperationException("Defect notes are too long.");
        int changed = await db.ExecuteAsync("""
            UPDATE dbo.BookCopies SET ConditionStatusId=@conditionStatusId,State=@state,Eligibility=@eligibility,DefectNotes=@defects,IsProvisional=0
            WHERE CopyId=@CopyId AND BookId=@BookId AND State=N'Borrowed' AND Revision=@Revision;
            """, new { conditionStatusId, state = borrowable ? "Available" : "Unavailable", eligibility = borrowable ? "Standard" : "Blocked", defects, copy.CopyId, copy.BookId, copy.Revision }, tx);
        if (changed != 1) throw new InvalidOperationException("The physical copy is no longer on loan.");
        if (await db.ExecuteAsync("UPDATE dbo.BorrowReturns SET ReturnDefectNotes=@defects WHERE BorrowId=@borrowId AND CopyId=@CopyId AND Status=N'Returned';", new { defects, borrowId, copy.CopyId }, tx) != 1)
            throw new InvalidOperationException("The loan's copy link changed during return.");
        await RecordAsync(db, tx, copy.CopyId, "Returned", actor, borrowId);
        await SyncAsync(db, tx, copy.BookId);
    }

    internal static async Task ValidateInspectionAsync(DbConnection db, DbTransaction tx, CopyInspectionInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.State is not ("Available" or "Unavailable" or "Maintenance" or "Retired") ||
            input.Eligibility is not ("Standard" or "Conditional" or "Blocked"))
            throw new InvalidOperationException("Select a valid inspection state and lending eligibility.");
        if (input.DefectNotes?.Length > 500) throw new InvalidOperationException("Defect notes must be at most 500 characters.");
        if (input.State == "Retired" && input.Eligibility != "Blocked" || input.State == "Available" && input.Eligibility == "Blocked")
            throw new InvalidOperationException("This state cannot use the selected lending eligibility.");
        if (input.ConditionStatusId is not int conditionId)
        {
            if (input.Eligibility != "Blocked") throw new InvalidOperationException("An unassessed copy cannot be lent.");
            return;
        }
        var condition = await db.QuerySingleOrDefaultAsync<BookLookupOption>("SELECT StatusId AS Id,Name,IsActive,IsBorrowable FROM dbo.BookStatuses WHERE StatusId=@conditionId;", new { conditionId }, tx);
        if (condition is null || !condition.IsActive) throw new InvalidOperationException("Condition is unavailable.");
        if (input.Eligibility == "Standard" && !condition.IsBorrowable)
            throw new InvalidOperationException("This condition cannot be approved for standard lending.");
        if (input.Eligibility == "Conditional" && (condition.Name != "Poor" || string.IsNullOrWhiteSpace(input.DefectNotes)))
            throw new InvalidOperationException("Conditional lending requires an assessed Poor copy and a description of its defects.");
    }

    internal static async Task<int> AddAsync(DbConnection db, DbTransaction tx, int bookId, CopyInspectionInput input, int actor)
    {
        await ValidateInspectionAsync(db, tx, input);
        if (input.State == "Retired") throw new InvalidOperationException("A new copy cannot start retired.");
        int id = await db.QuerySingleAsync<int>("""
            INSERT dbo.BookCopies(BookId,ConditionStatusId,State,Eligibility,DefectNotes)
            OUTPUT INSERTED.CopyId VALUES(@bookId,@ConditionStatusId,@State,@Eligibility,@DefectNotes);
            """, new { bookId, input.ConditionStatusId, input.State, input.Eligibility, input.DefectNotes }, tx);
        await RecordAsync(db, tx, id, "Created", actor);
        return id;
    }

    internal static async Task InspectAsync(DbConnection db, DbTransaction tx, PhysicalBookCopy copy, CopyInspectionInput input, int actor, string kind = "Inspected", bool confirmInspection = true)
    {
        await ValidateInspectionAsync(db, tx, input);
        if (copy.State is "Reserved" or "Borrowed" or "Retired") throw new InvalidOperationException("Only uncommitted, non-retired copies can be inspected or adjusted.");
        int changed = await db.ExecuteAsync("""
            UPDATE dbo.BookCopies SET ConditionStatusId=@ConditionStatusId,State=@State,Eligibility=@Eligibility,DefectNotes=@DefectNotes,IsProvisional=CASE WHEN @confirmInspection=1 THEN 0 ELSE IsProvisional END
            WHERE CopyId=@CopyId AND BookId=@BookId AND Revision=@Revision AND State NOT IN(N'Reserved',N'Borrowed',N'Retired');
            """, new { input.ConditionStatusId, input.State, input.Eligibility, input.DefectNotes, copy.CopyId, copy.BookId, copy.Revision, confirmInspection }, tx);
        if (changed != 1) throw new InvalidOperationException("Physical copy changed. Reload and try again.");
        await RecordAsync(db, tx, copy.CopyId, input.State == "Retired" ? "Retired" : kind, actor);
    }

    // The old aggregate editor may still manage simple, uniform inventory. Once
    // conditions differ or a conditional/unknown copy exists, it may only edit
    // metadata. Physical adjustments must identify the exact copy instead.
    internal static async Task ApplyCatalogEditAsync(DbConnection db, DbTransaction tx, int bookId, BookInput input, int oldTotal, int oldAvailable, int oldCondition, int actor)
    {
        if (input.TotalCopies == oldTotal && input.AvailableCopies == oldAvailable && input.StatusId == oldCondition) return;
        var rows = (await db.QueryAsync<PhysicalBookCopy>(SelectCopies + " WHERE c.BookId=@bookId AND c.State<>N'Retired' ORDER BY c.CopyId;", new { bookId }, tx)).ToList();
        if (rows.Count != oldTotal) throw new InvalidOperationException("Physical inventory does not match the title totals.");
        if (rows.Any(c => c.ConditionStatusId != oldCondition || c.Eligibility == "Conditional" || c.State == "Maintenance" || !string.IsNullOrEmpty(c.DefectNotes)))
            throw new InvalidOperationException("This title has individual copy conditions. Adjust the specific copies instead of overwriting the inventory totals.");
        int committed = rows.Count(c => c.State is "Borrowed" or "Reserved");
        if (input.TotalCopies < committed || input.AvailableCopies > input.TotalCopies - committed)
            throw new InvalidOperationException("Copy counts conflict with active loans or reservations.");
        if (committed > 0 && input.StatusId != oldCondition)
            throw new InvalidOperationException("Release or return committed copies before changing the title's default condition.");
        var condition = await db.QuerySingleOrDefaultAsync<BookLookupOption>("SELECT StatusId AS Id,Name,IsActive,IsBorrowable FROM dbo.BookStatuses WHERE StatusId=@StatusId;", input, tx);
        if (condition is null || !condition.IsActive) throw new InvalidOperationException("Condition is unavailable.");
        int targetAvailable = condition.IsBorrowable ? input.AvailableCopies : 0;
        // Retire surplus idle copies, preferring unavailable stock. IDs and history remain.
        int remove = Math.Max(0, oldTotal - input.TotalCopies);
        var idle = rows.Where(c => c.State is "Available" or "Unavailable").OrderBy(c => c.State == "Available").ThenByDescending(c => c.CopyId).ToList();
        foreach (var copy in idle.Take(remove))
            await InspectAsync(db, tx, copy, new(copy.ConditionStatusId, "Retired", "Blocked", copy.DefectNotes), actor, "CatalogAdjusted", confirmInspection: false);
        idle = idle.Skip(remove).ToList();
        // Preserve current available copies first, rather than rotating their identities.
        idle = idle.OrderBy(c => c.State != "Available").ThenBy(c => c.CopyId).ToList();
        int remaining = targetAvailable;
        foreach (var copy in idle)
        {
            string state = remaining > 0 ? "Available" : "Unavailable";
            if (remaining > 0) remaining--;
            string eligibility = condition.IsBorrowable ? "Standard" : "Blocked";
            if (copy.ConditionStatusId != input.StatusId || copy.State != state || copy.Eligibility != eligibility)
                await InspectAsync(db, tx, copy, new(input.StatusId, state, eligibility), actor, "CatalogAdjusted", confirmInspection: false);
        }
        for (int i = oldTotal; i < input.TotalCopies; i++)
        {
            string state = remaining > 0 ? "Available" : "Unavailable";
            if (remaining > 0) remaining--;
            await AddAsync(db, tx, bookId, new(input.StatusId, state, condition.IsBorrowable ? "Standard" : "Blocked"), actor);
        }
        if (remaining != 0) throw new InvalidOperationException("Unable to reconcile the requested availability.");
        await SyncAsync(db, tx, bookId);
    }
}
