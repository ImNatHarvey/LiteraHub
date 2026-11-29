using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Models;
using LiteraHub.Core.Security;

namespace LiteraHub.Services.Circulation;

// The repository independently revalidates live authorization inside each transaction.
public sealed class CirculationService(ICirculationRepository repository, IPermissionService permissions)
{
    public Task<IReadOnlyList<PhysicalBookCopy>> GetIssueCopiesAsync(int bookId)
    {
        permissions.Demand(RolePermission.BorrowReturnBorrow);
        return repository.GetIssueCopiesAsync(bookId);
    }
    public Task<int> IssueAsync(IssueLoanInput input)
    {
        permissions.Demand(RolePermission.BorrowReturnBorrow);
        return repository.IssueAsync(input);
    }
    public Task ReturnAsync(ReturnLoanInput input)
    {
        permissions.Demand(RolePermission.BorrowReturnReturn);
        return repository.ReturnAsync(input);
    }
    public Task<LoanPage> SearchAsync(LoanQuery query)
    {
        permissions.Demand(RolePermission.BorrowReturnView);
        return repository.SearchAsync(query);
    }
}
