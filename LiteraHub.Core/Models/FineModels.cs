namespace LiteraHub.Core.Models;

public sealed record FinePolicySnapshot(decimal DailyRate, int GraceDays, decimal Cap);
public sealed record FineCalculation(int ChargeableDays, decimal Amount);
public enum FineEntryKind { Payment, Waiver }
public sealed record FineEntryInput(int FineId, Guid OperationId, FineEntryKind Kind, decimal Amount, string Reason);
public sealed class FineRow
{
    public int FineId { get; set; }
    public int BorrowId { get; set; }
    public int StudentId { get; set; }
    public string StudentNo { get; set; } = "";
    public string Title { get; set; } = "";
    public decimal DailyRate { get; set; }
    public int GraceDays { get; set; }
    public decimal Cap { get; set; }
    public int ChargeableDays { get; set; }
    public decimal Amount { get; set; }
    public decimal Paid { get; set; }
    public decimal Waived { get; set; }
    public decimal Balance => Amount - Paid - Waived;
    public DateTime AssessedAt { get; set; }
}
public sealed class FineLedgerRow
{
    public int EntryId { get; set; }
    public int FineId { get; set; }
    public Guid OperationId { get; set; }
    public string Kind { get; set; } = "";
    public decimal Amount { get; set; }
    public string Reason { get; set; } = "";
    public int ActorUserId { get; set; }
    public DateTime CreatedAt { get; set; }
}
public sealed class StudentNotificationRow
{
    public int NotificationId { get; set; }
    public string Kind { get; set; } = "";
    public int EntityId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ReadAt { get; set; }
    public DateTime? DeadlineDate { get; set; }
}
