using LiteraHub.Core.Models;

namespace LiteraHub.Core.Interfaces;

public interface IBookRequestRepository
{
    Task<int> SubmitRequestAsync(int bookId);
    Task ApproveRequestAsync(int requestId);
    Task RejectRequestAsync(int requestId);
    Task CancelRequestAsync(int requestId);
    Task ExpireRequestAsync(int requestId);
    Task<int> PickupAsync(int requestId, string? remarks = null);
    Task<IReadOnlyList<BookRequestRow>> GetRequestsAsync(int page = 1, int pageSize = 25);
}
