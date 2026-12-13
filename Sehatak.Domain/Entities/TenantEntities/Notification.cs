using Sehatak.Domain.Enums;
using System.ComponentModel.DataAnnotations;

namespace Sehatak.Domain.Entities.TenantEntities
{
    public class Notification
    {
        [Key]
        public int Id { get; set; }

        public int UserId { get; set; }

        public NotificationType Type { get; set; }

        public string Message { get; set; } = string.Empty;

        public bool IsRead { get; set; } = false;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public int? AppointmentId { get; set; }
        public int? ConsultationId { get; set; }
        public int? LabRequestId { get; set; }
        public DateTime? EventDate { get; set; }

        //  Navigation Properties :
        public User User { get; set; } = null!;
    }
}
