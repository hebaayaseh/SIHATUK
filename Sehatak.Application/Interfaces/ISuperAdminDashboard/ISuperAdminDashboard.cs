using Sehatak.Application.DTOs.SuperAdminDashboardDto;

namespace Sehatak.Application.Interfaces.ISuperAdminDashboard
{
    public interface ISuperAdminDashboard
    {
        Task<SuperAdminDashboardResponseDto> GetAsync(int centersCount);
    }
}
