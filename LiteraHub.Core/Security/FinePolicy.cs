using System.Globalization;
using LiteraHub.Core.Models;

namespace LiteraHub.Core.Security;

public static class FinePolicy
{
    public static FinePolicySnapshot Parse(string? rate, string? grace, string? cap)
    {
        if (!decimal.TryParse(rate, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var r) ||
            !decimal.TryParse(cap, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var c) ||
            !int.TryParse(grace, NumberStyles.None, CultureInfo.InvariantCulture, out var g))
            throw new InvalidOperationException("Invalid library fine configuration.");
        var policy = new FinePolicySnapshot(r, g, c);
        Validate(policy);
        return policy;
    }
    public static void Validate(FinePolicySnapshot policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (policy.DailyRate is < 0 or > 100000 || policy.Cap is < 0 or > 10000000 ||
            policy.GraceDays is < 0 or > 3650 || decimal.Round(policy.DailyRate, 2) != policy.DailyRate ||
            decimal.Round(policy.Cap, 2) != policy.Cap)
            throw new InvalidOperationException("Invalid library fine configuration.");
    }
    public static FineCalculation Calculate(FinePolicySnapshot policy, DateTime dueDate, DateTime endDate)
    {
        Validate(policy);
        int days = Math.Max(0, (endDate.Date - dueDate.Date).Days - policy.GraceDays);
        // A zero rate OR zero cap disables charges. No unlimited cap is implicit.
        return new(days, Math.Min(policy.Cap, days * policy.DailyRate));
    }
    public static bool ParseBlock(string? value) => value switch
    {
        "0" => false,
        "1" => true,
        _ => throw new InvalidOperationException("Invalid outstanding fine restriction setting.")
    };
    public static string ValidateEntry(FineEntryInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.FineId <= 0 || input.OperationId == Guid.Empty || !Enum.IsDefined(input.Kind) ||
            input.Amount is <= 0 or > 10000000 || decimal.Round(input.Amount, 2) != input.Amount)
            throw new ArgumentException("Invalid fine ledger entry.", nameof(input));
        var reason = input.Reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 250 || reason.Any(char.IsControl))
            throw new ArgumentException("A reason or receipt reference of 1–250 characters is required.", nameof(input));
        return reason;
    }
}
