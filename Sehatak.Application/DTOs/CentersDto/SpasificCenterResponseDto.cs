
using Sehatak.Domain.Enums.SharedEnums;

namespace Sehatak.Application.DTOs.CentersDto
{
    public class SpasificCenterResponseDto
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;

        public string UniqueUrl { get; set; } = string.Empty;

        public string? Phone { get; set; }

        public string? Address { get; set; }

        public string? LogoUrl { get; set; }
        public int? AddedBySuperAdminId { get; set; }

        public string? AdminWhatsappNumber { get; set; }
        public string? PlanName { get; set; }
        public string? AdminEmail { get; set; }
        public CenterStatus Status { get; set; }

        public List<string> FeatureNames { get; set; } = new List<string>();

        public List<CenterFeatureItemDto> Features { get; set; } = new();
        public List<CenterAdminItemDto> Admins { get; set; } = new();

    }
    public class CenterFeatureItemDto
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? Description { get; set; }
        public bool IsEnabled { get; set; }
    }

    public class CenterAdminItemDto
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? Phone { get; set; }
        public string Email { get; set; } = string.Empty;
        public bool IsActive { get; set; }
    }
}
