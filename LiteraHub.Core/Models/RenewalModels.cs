namespace LiteraHub.Core.Models;

public sealed class RenewalRow
{
    public int RenewalId { get; set; }
    public int BorrowId { get; set; }
    public int StudentId { get; set; }
    public string Title { get; set; } = "";
    public string Status { get; set; } = "";
    public DateTime OriginalDueDate { get; set; }
    public int ExtensionDays { get; set; }
    public DateTime? NewDueDate { get; set; }
    public DateTime SubmittedAt { get; set; }
    public DateTime? ReviewedAt { get; set; }
}
