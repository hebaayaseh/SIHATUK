using Sehatak.Application.DTOs.LabDto;

namespace Sehatak.Application.DTOs.BillPaymentDto
{
    public class LabBillPaymentResponseDto
    {
        public int? LabId { get; set; }
        public int PatientId { get; set; }
        public string PatientName { get; set; } = string.Empty;
        public string? DoctorName { get; set; }
        public int? DoctorId { get; set; }
        public string? CenterName { get; set; }
        public string Title { get; set; } = string.Empty;     // أسماء التحاليل مفصولة بفاصلة
        public string? LabStatus { get; set; }
        public DateTime? RequestedAt { get; set; }
        public List<LabItemResponseDto>? Items { get; set; }
        public int PaymentId { get; set; }                    // 0 إذا Unpaid
        public string BillPaymentStatus { get; set; } = "Pending";
        public decimal Amount { get; set; }
        public string BillPaymentType { get; set; } = "Lab";
        public string? Method { get; set; }                   // null إذا Unpaid
        public DateTime? PaidAt { get; set; }
        public DateTime? BillDate { get; set; }
    }
}