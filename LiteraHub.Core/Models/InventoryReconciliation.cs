namespace LiteraHub.Core.Models;

/// <summary>Conservative planning only: no inferred historical copy identities.</summary>
public sealed record InventoryReconciliation(
    int Total, int StoredAvailable, int Borrowed, int Reserved,
    int StandardAvailable, int UnassessedUnavailable)
{
    public static InventoryReconciliation Create(int total, int available, int borrowed,
        int reserved, bool titleAllowsBorrowing)
    {
        if (total < 0 || available < 0 || borrowed < 0 || reserved < 0)
            throw new ArgumentOutOfRangeException(nameof(total), "Inventory counts cannot be negative.");
        if ((long)available + borrowed + reserved > total)
            throw new InvalidOperationException("Inventory counts conflict with existing commitments.");
        int standard = titleAllowsBorrowing ? available : 0;
        return new(total, available, borrowed, reserved, standard,
            total - borrowed - reserved - standard);
    }
}
