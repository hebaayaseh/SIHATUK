

namespace Sehatak.Application.DTOs.NotificatiionDto
{
    public class GetNotificatioResponseDto
    {
        public string Type { get; set; }
        public int NotificationId { get; set; }
        public string Message { get; set; }
        public bool isRead { get; set; }
        public DateTime CreatedAt { get; set; }

        public int? AppointmentId { get; set; }
        public int? ConsultationId { get; set; }
        public int? LabRequestId { get; set; }
        public DateTime? EventDate { get; set; }
    }
}
