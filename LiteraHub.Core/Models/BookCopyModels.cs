namespace LiteraHub.Core.Models;

/// <summary>A physical accession; CopyId remains stable through all circulation transitions.</summary>
public sealed class PhysicalBookCopy
{
    public int CopyId { get; set; }
    public int BookId { get; set; }
    public int? ConditionStatusId { get; set; }
    public string Condition { get; set; } = "Unassessed";
    public string State { get; set; } = "";
    public string Eligibility { get; set; } = "";
    public string? DefectNotes { get; set; }
    public bool IsProvisional { get; set; }
    public byte[] Revision { get; set; } = Array.Empty<byte>();
    public string CopyNumber => $"CPY-{CopyId:D8}";
}

public sealed record CopyInspectionInput(int? ConditionStatusId, string State, string Eligibility, string? DefectNotes = null);

public sealed class BookCopyHistoryRow
{
    public long EventId { get; set; }
    public int CopyId { get; set; }
    public string Kind { get; set; } = "";
    public string Condition { get; set; } = "Unassessed";
    public string State { get; set; } = "";
    public string Eligibility { get; set; } = "";
    public string? DefectNotes { get; set; }
    public bool IsProvisional { get; set; }
    public int? ActorUserId { get; set; }
    public int? BorrowId { get; set; }
    public int? RequestId { get; set; }
    public DateTime CreatedAt { get; set; }
}
