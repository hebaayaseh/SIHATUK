using Sehatak.Application.DTOs.MedicalRecordDto;
using Sehatak.Domain.Enums;

namespace Sehatak.Application.DTOs.BillPaymentDto
{
    public class AppointmentBillPaymentResponseDto
    {
        public int? AppointmentId { get; set; }
        public int PatientId { get; set; }
        public string PatientName { get; set; } = string.Empty;
        public int? DoctorId { get; set; }
        public string? DoctorName { get; set; }
        public string? DepartmentName { get; set; }
        public string? CenterName { get; set; }
        public DateOnly? AppointmentDate { get; set; }
        public TimeOnly? TimeSlot { get; set; }
        public int? QueueNumber { get; set; }
        public AppointmentStatus? AppointmentStatus { get; set; }
        public bool IsFollowUp { get; set; }
        public decimal ConsultationCost { get; set; }
        public decimal ItemsTotal { get; set; }
        public List<MedicalRecordItemResponseDto>? Items { get; set; }
        public int PaymentId { get; set; }
        public string BillPaymentStatus { get; set; } = "Pending";
        public decimal Amount { get; set; }
        public string BillPaymentType { get; set; } = "Appointment";
        public string Method { get; set; } = "Cash";
        public DateTime? PaidAt { get; set; }
        public DateTime? BillDate { get; set; }
    }
}