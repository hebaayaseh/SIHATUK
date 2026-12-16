using Sehatak.Application.DTOs.FinancialReport;

namespace Sehatak.Application.Interfaces.IFinancialReports
{
    public interface ISuperAdminFinancialSummary
    {
        Task<SuperAdminFinancialSummaryDto> GetAsync(int year, int? month);
    }
}
