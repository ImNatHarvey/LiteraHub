namespace LiteraHub.Core.Models;

public enum LoanStatus { Borrowed, DueToday, Overdue, Returned }
public enum LoanSort { Newest, Oldest, DueDate, StudentName, Title }

public sealed record IssueLoanInput(int StudentId, int BookId, string? Remarks = null,
    int? CopyId = null, byte[]? ExpectedCopyRevision = null, bool ConditionalAcknowledged = false);
public sealed record ReturnLoanInput(int BorrowId, int ConditionStatusId, string? Remarks = null, string? DefectNotes = null);
public sealed record LoanQuery(string? Search = null, LoanStatus? Status = null,
    DateTime? BorrowDate = null, DateTime? ReturnDate = null, int Page = 1, int PageSize = 25,
    LoanSort Sort = LoanSort.Newest);
public sealed class LoanRow
{
    public int BorrowId { get; set; }
    public int StudentId { get; set; }
    public int BookId { get; set; }
    public string StudentNo { get; set; } = "";
    public string StudentName { get; set; } = "";
    public string Isbn { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTime BorrowDate { get; set; }
    public DateTime DueDate { get; set; }
    public DateTime? ReturnDate { get; set; }
    public string Status { get; set; } = "";
    public string? Remarks { get; set; }
    public string? ReturnRemarks { get; set; }
    public string? ReturnCondition { get; set; }
    public int? CopyId { get; set; }
    public string? IssueCondition { get; set; }
    public string? IssueDefectNotes { get; set; }
    public string? ReturnDefectNotes { get; set; }
    public bool IssueConditionProvisional { get; set; }
    public DateTime? ConditionalAcknowledgedAt { get; set; }
    public string CopyNumber => CopyId is int id ? $"CPY-{id:D8}" : "Legacy — not recorded";
    public int? CreatedByUserId { get; set; }
    public int? ReturnedByUserId { get; set; }
    public DateTime? ReturnedAt { get; set; }
}
public sealed class LoanSummary
{
    public int Active { get; set; }
    public int DueToday { get; set; }
    public int Overdue { get; set; }
    public int ReturnedToday { get; set; }
}
public sealed record LoanPage(IReadOnlyList<LoanRow> Rows, int TotalMatches, int Page, int PageSize, LoanSummary Summary);
