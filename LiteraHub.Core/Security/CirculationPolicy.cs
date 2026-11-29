using LiteraHub.Core.Models;
using System.Globalization;

namespace LiteraHub.Core.Security;

public static class CirculationPolicy
{
    // STI Balagtas operates in Philippine civil time (UTC+08:00, no DST).
    public static DateTime LocalDate(DateTimeOffset instant) => instant.ToOffset(TimeSpan.FromHours(8)).Date;
    public static LoanStatus Status(DateTime due, DateTime? returned, DateTime today) =>
        returned.HasValue ? LoanStatus.Returned : due.Date < today.Date ? LoanStatus.Overdue :
        due.Date == today.Date ? LoanStatus.DueToday : LoanStatus.Borrowed;
    public static int ReadPositiveSetting(string? value, string key, int max)
    {
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n < 1 || n > max)
            throw new InvalidOperationException($"Invalid circulation setting: {key}.");
        return n;
    }
    public static string? ValidateRemarks(string? remarks)
    {
        var value = remarks?.Trim();
        if (value?.Length > 500) throw new ArgumentException("Remarks cannot exceed 500 characters.");
        return string.IsNullOrEmpty(value) ? null : value;
    }
    public static void ValidateQuery(LoanQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Page < 1 || query.PageSize is < 1 or > 100 || (long)(query.Page - 1) * query.PageSize > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(query), "Invalid pagination.");
        if (query.Search?.Length > 200 || !Enum.IsDefined(query.Sort) || (query.Status.HasValue && !Enum.IsDefined(query.Status.Value)))
            throw new ArgumentException("Invalid loan filter.", nameof(query));
    }
}
