using Sehatak.Domain.Enums;

namespace Sehatak.Application.DTOs.BillPaymentDto
{
    public class ConsultationBillPaymentResponseDto
    {
        public int? ConsultationId { get; set; }          
        public int PatientId { get; set; }
        public string PatientName { get; set; } = string.Empty;
        public string? DoctorName { get; set; }
        public int? DoctorId { get; set; }
        public string? CenterName { get; set; }
        public string Title { get; set; } = string.Empty;
        public ConsultationStatus? ConsultationStatus { get; set; }
        public int PaymentId { get; set; }                // 0 إذا ما في دفع بعد
        public string BillPaymentStatus { get; set; } = "Pending";
        public decimal Amount { get; set; }
        public string BillPaymentType { get; set; } = "Consultation";
        public string? Method { get; set; }               // null إذا Unpaid
        public DateTime? PaidAt { get; set; }
        public DateTime? BillDate { get; set; }
    }
}