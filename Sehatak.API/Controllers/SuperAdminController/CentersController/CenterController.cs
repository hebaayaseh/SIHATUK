using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sehatak.API.Security;
using Sehatak.Application.Common;
using Sehatak.Application.DTOs.CentersDto;
using Sehatak.Application.DTOs.CreateCenterRequestDto;
using Sehatak.Application.Interfaces.MedicalCenter;
using Sehatak.Domain.Enums.SharedEnums;

namespace Sehatak.API.Controllers.SuperAdminController.Centers
{
    [ApiController]
    [Route("[Controller]")]
    public class CenterController : ControllerBase
    {
        private readonly ICenter centerService;
        public CenterController(ICenter centerService)
        {
            this.centerService = centerService;
        }

        [Authorize(Policy = "SuperAdminOnly")]
        [HttpPost("superAdmin-create-center")]
        public async Task<IActionResult> CreateCenter([FromForm]createCenterRequestDto request)
        {
            var result = await centerService.CreateCenterAsync(request);
            return Ok(result);
        }
        [Authorize(Policy = "SuperAdminOnly")]
        [HttpPost("superAdmin-create-admin/{centerId}")]
        public async Task<IActionResult> CreateAdminToCenter(int centerId, [FromBody] CreateAdminRequestDto request)
        {
            var result = await centerService.CreateAdminAsync(centerId, request);
            return Ok(result);
        }

        [Authorize(Policy = "AdminOrAbove")]
        [HttpGet("superAdmin-admin-get-center-by-Id/{centerId}")]
        public async Task<IActionResult> GetCenterById(int centerId)
        {
            var result = await centerService.GetSpasificCenterById(centerId);
            return Ok(result);
        }

        [Authorize(Policy = "SuperAdminOnly")]
        [HttpGet("superAdmin-get-all-centers")]
        public async Task<IActionResult> GetAllCenters([FromQuery] PagedRequest request, [FromQuery] CenterStatus? status = null)
        {
            var result = await centerService.GetListOfCenters(request, status);
            return Ok(result);
        }

        [Authorize(Policy = "SuperAdminOnly")]
        [HttpPatch("superAdmin-suspened-center/{centerId}")]
        public async Task<IActionResult> SuspendedCenter(int centerId)
        {
            var result = await centerService.SuspendedCenter(centerId);
            return Ok(result);
        }


        [Authorize(Policy = "SuperAdminOnly")]
        [HttpPatch("superAdmin-active-center/{centerId}")]
        public async Task<IActionResult> ActiveCenter(int centerId)
        {
            var result = await centerService.ActiveCenter(centerId);
            return Ok(result);
        }

        [AllowAnonymous]
        [CenterAgnostic]
        [HttpGet("patient-search-centers")]
        public async Task<IActionResult> SearchCenters([FromQuery] SearchCentersRequest request)
    => Ok(await centerService.SearchActiveCentersAsync(request));

        [Authorize(Policy = "AdminOnly")]
        [HttpGet("admin-get-my-center/{centerId}")]
        public async Task<IActionResult> GetMyCenter(int centerId)
            => Ok(await centerService.GetMyCenterAsync(centerId));
    }
}
