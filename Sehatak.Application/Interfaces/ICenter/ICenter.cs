using Sehatak.Application.Common;
using Sehatak.Application.DTOs.CentersDto;
using Sehatak.Application.DTOs.CreateCenterRequestDto;
using Sehatak.Domain.Enums.SharedEnums;

namespace Sehatak.Application.Interfaces.MedicalCenter
{
    public interface ICenter
    {
        Task<CenterResponseDto> CreateCenterAsync(createCenterRequestDto request);
        Task<CreateAdminResponseDto> CreateAdminAsync(int centerId, CreateAdminRequestDto request);
        Task<SpasificCenterResponseDto> GetSpasificCenterById(int centerId);
        Task<PagedResult<ListOfCentersResponseDto>> GetListOfCenters(PagedRequest request, CenterStatus? status = null);
        Task<bool> SuspendedCenter(int centerId);
        Task<bool> ActiveCenter(int centerId);
        Task<PagedResult<PublicCenterDto>> SearchActiveCentersAsync(SearchCentersRequest request);
        Task<MyCenterResponseDto> GetMyCenterAsync(int centerId);
    }
}
