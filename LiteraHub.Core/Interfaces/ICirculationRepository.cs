using LiteraHub.Core.Models;

namespace LiteraHub.Core.Interfaces;

public interface ICirculationRepository
{
    Task<IReadOnlyList<PhysicalBookCopy>> GetIssueCopiesAsync(int bookId);
    Task<int> IssueAsync(IssueLoanInput input);
    Task ReturnAsync(ReturnLoanInput input);
    Task<LoanPage> SearchAsync(LoanQuery query);
}
