namespace LiteraHub.Core.Models;

public sealed class BookRequestRow
{
    public int RequestId { get; set; }
    public int StudentId { get; set; }
    public int BookId { get; set; }
    public string StudentNo { get; set; } = "";
    public string Title { get; set; } = "";
    public string Status { get; set; } = "";
    public DateTime SubmittedAt { get; set; }
    public DateTime PendingUntil { get; set; }
    public DateTime? PickupUntil { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public DateTime? ClosedAt { get; set; }
    public int? BorrowId { get; set; }
    public int? CopyId { get; set; }
}
