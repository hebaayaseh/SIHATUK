using Microsoft.EntityFrameworkCore;
using Sehatak.Application.DTOs.SuperAdminDashboardDto;
using Sehatak.Application.Interfaces.ISuperAdminDashboard;
using Sehatak.Domain.Enums;
using Sehatak.Domain.Enums.SharedEnums;
using Sehatak.Infrastructure.Data;

namespace Sehatak.Infrastructure.Services.SuperAdminService.DashboardService
{
    public class SuperAdminDashboardService : ISuperAdminDashboard
    {
        private readonly SharedDbContext sharedDbContext;
        public SuperAdminDashboardService(SharedDbContext sharedDbContext)
        {
            this.sharedDbContext = sharedDbContext;
        }

        public async Task<SuperAdminDashboardResponseDto> GetAsync(int centersCount)
        {
            centersCount = Math.Clamp(centersCount, 1, 20);

            // one grouped query for the three center counters
            var byStatus = await sharedDbContext.MedicalCenters
                .GroupBy(c => c.CenterStatus)
                .Select(g => new { Status = g.Key, Count = g.Count() })
                .ToListAsync();

            int Count(CenterStatus s) => byStatus.Where(x => x.Status == s).Sum(x => x.Count);

            var pendingRequests = await sharedDbContext.centerRegistrationRequests
                .CountAsync(r => r.Status == CenterRegistrationStatus.Pending);

            // same filters as the "pending registration payments" and "pending payments" screens
            var pendingRegistrationPayments = await sharedDbContext.subscriptionPayments
                .CountAsync(p => p.RequestId != null
                              && p.RecordedBySuperAdminId == null
                              && p.Request!.Status == CenterRegistrationStatus.Pending);

            var pendingSubscriptionPayments = await sharedDbContext.subscriptionPayments
                .CountAsync(p => p.RecordedBySuperAdminId == null && p.RequestId == null);

            var latest = await sharedDbContext.MedicalCenters
                .OrderByDescending(c => c.CreatedAt)
                .ThenByDescending(c => c.Id)
                .Take(centersCount)
                .Select(c => new { c.Id, c.Name, c.LogoUrl, c.CenterStatus })
                .ToListAsync();

            return new SuperAdminDashboardResponseDto
            {
                TotalMedicalCenters = byStatus.Sum(x => x.Count),
                ActiveMedicalCenters = Count(CenterStatus.Active),
                SuspendedMedicalCenters = Count(CenterStatus.Suspended),
                PendingRegistrationRequests = pendingRequests,
                PendingRegistrationPayments = pendingRegistrationPayments,
                PendingSubscriptionPayments = pendingSubscriptionPayments,
                MedicalCenters = latest.Select(c => new DashboardCenterItemDto
                {
                    CenterId = c.Id,
                    CenterName = c.Name,
                    LogoUrl = c.LogoUrl,
                    Status = c.CenterStatus.ToString()
                }).ToList()
            };
        }
    }
}
