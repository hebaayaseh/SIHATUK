namespace Sehatak.Application.DTOs.SuperAdminDashboardDto
{
    public class SuperAdminDashboardResponseDto
    {
        public int TotalMedicalCenters { get; set; }
        public int ActiveMedicalCenters { get; set; }
        public int SuspendedMedicalCenters { get; set; }

        public int PendingRegistrationRequests { get; set; }

        /// <summary>Payments of registration requests that are still waiting for confirmation.</summary>
        public int PendingRegistrationPayments { get; set; }

        /// <summary>Payments of existing centers' subscriptions that are still waiting for confirmation.</summary>
        public int PendingSubscriptionPayments { get; set; }

        /// <summary>The newest centers (default 5).</summary>
        public List<DashboardCenterItemDto> MedicalCenters { get; set; } = new();
    }

    public class DashboardCenterItemDto
    {
        public int CenterId { get; set; }
        public string CenterName { get; set; } = string.Empty;
        public string? LogoUrl { get; set; }
        public string Status { get; set; } = string.Empty;
    }
}
