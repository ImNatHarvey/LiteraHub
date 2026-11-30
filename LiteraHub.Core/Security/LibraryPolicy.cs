using System.Globalization;

namespace LiteraHub.Core.Security;

public sealed record LibraryPolicyField(string Key, string Label, string Group, int Maximum = 0, bool Toggle = false);

public static class LibraryPolicy
{
    public static IReadOnlyList<LibraryPolicyField> Fields { get; } = Array.AsReadOnly(new LibraryPolicyField[]
    {
        new("LoanDays", "Loan duration (days)", "Borrowing & Inventory", 3650),
        new("MaxActiveLoans", "Maximum active loans", "Borrowing & Inventory", 1000),
        new("BlockOverdueBorrowing", "Block borrowing with overdue loans", "Borrowing & Inventory", Toggle: true),
        new("ConditionalLendingEnabled", "Conditional lending", "Borrowing & Inventory", Toggle: true),
        new("RequestPendingDays", "Request expiry (days)", "Requests & Renewals", 365),
        new("ReservationPickupHours", "Pickup deadline (hours)", "Requests & Renewals", 720),
        new("MaxRenewals", "Maximum renewals", "Requests & Renewals", 100),
        new("RenewalDays", "Renewal extension (days)", "Requests & Renewals", 365),
        new("AutoAllocateReservations", "Automatic FIFO allocation", "Requests & Renewals", Toggle: true),
        new("FineDailyRate", "Daily fine (PHP)", "Fines & Restrictions"),
        new("FineGraceDays", "Grace period (days)", "Fines & Restrictions"),
        new("FineCap", "Maximum fine (PHP)", "Fines & Restrictions"),
        new("FineBlockOutstanding", "Block borrowing with fines", "Fines & Restrictions", Toggle: true)
    });

    public static bool ParseOverdueBlock(string? value) => value switch
    {
        "0" => false,
        "1" => true,
        _ => throw new InvalidOperationException("Invalid overdue borrowing restriction setting.")
    };

    public static Dictionary<string, string> Validate(IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count != Fields.Count || Fields.Any(f => !values.ContainsKey(f.Key)))
            throw new ArgumentException("All recognized library policy fields are required.");
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in Fields)
        {
            var value = values[field.Key]?.Trim() ?? "";
            if (field.Toggle && value is not ("0" or "1"))
                throw new ArgumentException(field.Label + " must be enabled or disabled.");
            if (field.Maximum > 0)
                value = CirculationPolicy.ReadPositiveSetting(value, field.Label, field.Maximum).ToString(CultureInfo.InvariantCulture);
            result.Add(field.Key, value);
        }
        var fine = FinePolicy.Parse(result["FineDailyRate"], result["FineGraceDays"], result["FineCap"]);
        result["FineDailyRate"] = fine.DailyRate.ToString("0.00", CultureInfo.InvariantCulture);
        result["FineCap"] = fine.Cap.ToString("0.00", CultureInfo.InvariantCulture);
        result["FineGraceDays"] = fine.GraceDays.ToString(CultureInfo.InvariantCulture);
        return result;
    }
}
