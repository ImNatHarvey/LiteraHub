using LiteraHub.Core.Models;

namespace LiteraHub.Core.Interfaces;

public interface IFineRepository
{
    Task<FineCalculation> QuoteFineAsync(int borrowId);
    Task<IReadOnlyList<FineRow>> GetFinesAsync(int? studentId = null, int page = 1, int pageSize = 25);
    Task<IReadOnlyList<FineLedgerRow>> GetFineLedgerAsync(int fineId);
    Task<int> RecordFineEntryAsync(FineEntryInput input);
}

public interface IStudentNotificationRepository
{
    Task<IReadOnlyList<StudentNotificationRow>> GetNotificationsAsync(int page = 1, int pageSize = 25);
    Task<int> GetUnreadNotificationCountAsync();
    Task MarkNotificationReadAsync(int notificationId);
    Task MarkAllNotificationsReadAsync();
}
