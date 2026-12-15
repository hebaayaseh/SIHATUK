

namespace Sehatak.Application.DTOs.CreateCenterRequestDto
{
    public class CenterRequestStatusResponseDto
    {
        public int RequestId { get; set; }
        public string Status { get; set; } = string.Empty;
        public string? RejectionReason { get; set; }
        public string CenterName { get; set; } = string.Empty;
        public string? PaymentStatus { get; set; }
        public int PlanId { get; set; }
        
    }
}
