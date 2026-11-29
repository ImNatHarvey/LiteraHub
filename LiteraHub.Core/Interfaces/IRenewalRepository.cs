using LiteraHub.Core.Models;

namespace LiteraHub.Core.Interfaces;

public interface IRenewalRepository
{
    Task<int> SubmitRenewalAsync(int borrowId);
    Task ReviewRenewalAsync(int renewalId, bool approve);
    Task<IReadOnlyList<RenewalRow>> GetRenewalsAsync(int page = 1, int pageSize = 25);
    Task<int?> GetOwnQueuePositionAsync(int requestId);
}
