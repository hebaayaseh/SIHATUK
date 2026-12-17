using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sehatak.Application.DTOs.EditProfile.EditEmailOrPasswored;
using Sehatak.Application.DTOs.EditProfile.EditSuperAdmin;
using Sehatak.Application.Interfaces.IProfileInterface;

namespace Sehatak.API.Controllers.SuperAdminController.SuperAdminProfile
{
    [ApiController]
    [Route("[Controller]")]
    public class EditSuperAdminProfileController : ControllerBase
    {
        private readonly IProfile profile;
        public EditSuperAdminProfileController(IProfile profile)
        {
            this.profile = profile;
        }

        [Authorize(Policy = "SuperAdminOnly")]
        [HttpGet("superAdmin--view-profile")]

        public async Task<IActionResult> superAdminViewProfile()
        {
            var superAdminId = int.Parse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);
            var reault = await profile.ViewProfile(superAdminId);
            return Ok(reault);
        }

        [Authorize(Policy = "SuperAdminOnly")]
        [HttpPost("superAdmin--edit-email")]
        public async Task<IActionResult> RequestEditEmail( [FromBody] EditEmailRequest request)
        {
            var superAdminId = int.Parse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);

            await profile.RequestEditEmail(superAdminId, request);
            return Ok(new { message = "Verification code sent" });
        }

        [Authorize(Policy = "SuperAdminOnly")]
        [HttpPost("superAdmin--confirm-edit-email")]
        public async Task<IActionResult> ConfirmEditEmail( [FromBody] ConfirmEditEmailRequest request)
        {
            var superAdminId = int.Parse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);
            var result = await profile.ConfirmEditEmail(superAdminId, request);
            return Ok(result);
        }


        [Authorize(Policy = "SuperAdminOnly")]
        [HttpPost("superAdmin--edit-password")]
        public async Task<IActionResult> RequestEditPassword( [FromBody] EditPasswordRequest request)
        {
            var superAdminId = int.Parse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);

            await profile.RequestEditPassword(superAdminId, request);
            return Ok(new { message = "Verification code sent" });
        }

        [Authorize(Policy = "SuperAdminOnly")]
        [HttpPost("superAdmin--confirm-edit-password")]
        public async Task<IActionResult> ConfirmEditPassword([FromBody] ConfirmEditPasswordRequest request)
        {
            var superAdminId = int.Parse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);

            var result = await profile.ConfirmEditPassword(superAdminId, request);
            return Ok(result);
        }

        [Authorize(Policy = "SuperAdminOnly")]
        [HttpPut("superAdmin--edit-name")]
        public async Task<IActionResult> EditName([FromBody] EditNameRequest request)
        {
            var superAdminId = int.Parse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);

            var result = await profile.EditName(superAdminId, request);
            return Ok(result);
        }

        [Authorize(Policy = "SuperAdminOnly")]
        [HttpPut("superAdmin--edit-profile-image")]
        public async Task<IActionResult> EditProfileImage([FromForm] EditProfileImageRequest request)
        {
            var superAdminId = int.Parse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);

            var result = await profile.EditProfileImage(superAdminId, request);
            return Ok(result);
        }

    }
}
