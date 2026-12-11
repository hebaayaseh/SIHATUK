using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sehatak.Application.Common;
using Sehatak.Application.DTOs.AppointmentDto;
using Sehatak.Application.Interfaces.ApointmentInterface;
using System.Security.Claims;

namespace Sehatak.API.Controllers.PatientController.AppointmentController
{
    [ApiController]
    [Route("[Controller]")]
    public class Appointmentcontroller : ControllerBase
    {
        private readonly IAppointment slotService;
        public Appointmentcontroller(IAppointment slotService)
        {
            this.slotService = slotService;
        }
        [AllowAnonymous]
        [HttpGet("patient-get-available-doctor-slot/{centerId}/{doctorId}")]
        public async Task<IActionResult> AvailableDoctorSlot(int centerId, int doctorId, [FromQuery] DateOnly date)
        {
            var result = await slotService.GetAvailableDoctorSlot(centerId, doctorId, date);
            return Ok(result);
        }
        [Authorize(Policy = "PatientOnly")]
        [HttpPost("patient-book/{centerId}/{doctorId}")]
        public async Task<IActionResult> BookAppointment(int centerId, int doctorId, [FromBody] BookAppointmentRequest request)
        {
            var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            var result = await slotService.BookAppointmentAsync(centerId, doctorId, userId, request);
            return Ok(result);
        }
        [Authorize(Policy = "PatientOnly")]
        [HttpPost("patient-cancel-appointment/{centerId}/{doctorId}")]
        public async Task<IActionResult> CancelAppointment(int centerId, int doctorId, [FromBody] CancelAppointmentRequest request)
        {
            var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            var result = await slotService.CancelAppointmentAsync(centerId, doctorId, userId, request);
            return Ok(result);
        }

        [Authorize(Policy = "DoctorOnly")]
        [HttpPost("doctor-cancel-slot/{centerId}")]
        public async Task<IActionResult> CancelSlotAsync(int centerId, DeleteDoctorSlotRequest request)
        {
            var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            var result = await slotService.DeleteDoctorSlotAsync(centerId, userId, request);
            return Ok(result);
        }
        [Authorize(Policy = "PatientOnly")]
        [HttpPost("patient-reschedule-appointment/{centerId}/{doctorId}")]
        public async Task<IActionResult> RescheduleAppointment(int centerId, int doctorId, [FromBody] RescheduleAppointmentRequest request)
        {
            var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            var result = await slotService.RescheduleAppointmentAsync(centerId, doctorId, userId, request);
            return Ok(result);
        }
        [Authorize(Policy = "PatientOnly")]
        [HttpPost("patient-join-waitlist/{centerId}/{doctorId}")]
        public async Task<IActionResult> JoinWaitLis(int centerId, int doctorId, [FromBody] DateOnly date, int? subPatientId)
        {
            var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            var result = await slotService.JoinWaitListAsync(centerId, doctorId, userId, date, subPatientId);
            return Ok(result);
        }

        [Authorize(Policy = "PatientOnly")]
        [HttpGet("patient-view-appointment/{centerId}/{appointmentId}")]
        public async Task<IActionResult> ViewAppointment(int centerId, int appointmentId,int? subPatientId)
        {
            var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            var result = await slotService.GetPatientAppointmentAsync(centerId, userId,appointmentId, subPatientId);
            return Ok(result);
        }

        [Authorize(Policy = "ReceptionistOnly")]
        [HttpGet("receptionist-view-waitlist/{centerId}/{doctorId}")]
        public async Task<IActionResult> ViewPatientsWaitList(int centerId, int doctorId, DateOnly date, [FromQuery] PagedRequest request)
        {
            var result = await slotService.GetPatientsWaitListsAsync(centerId, doctorId, date, request);
            return Ok(result);
        }
        [Authorize(Policy = "PatientOnly")]
        [HttpGet("patient-view-my-waitlist/{centerId}/{doctorId}")]
        public async Task<IActionResult> ViewWaitLis(int centerId, int doctorId, DateOnly date, int? subPatientId)
        {
            var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            var result = await slotService.GetPatientWaitListsAsync(centerId, doctorId, userId, date, subPatientId);
            return Ok(result);
        }
        [AllowAnonymous]
        [HttpGet("patient-get-doctor/{centerId}/{doctorId}")]
        public async Task<IActionResult> GetDoctor(int centerId, int doctorId)
        {
            var result = await slotService.GetDoctorAsync(centerId, doctorId);
            return Ok(result);
        }
        [AllowAnonymous]
        [HttpGet("patient-get-doctors/{centerId}")]
        public async Task<IActionResult> GetDoctors(int centerId, [FromQuery] PagedRequest request)
        {
            var result = await slotService.GetDoctorsAsync(centerId, request);
            return Ok(result);
        }

        [Authorize(Policy = "ReceptionistOnly")]
        [HttpPost("receptionist-book-appointment/{centerId}/{doctorId}")]
        public async Task<IActionResult> ReceptionistBookAppointment(int centerId, int doctorId, [FromBody] ReceptionistBookRequestDto request)
        {
            var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            var result = await slotService.ReceptionistBookAppointmentAsync(centerId, userId, doctorId, request);
            return Ok(result);

        }

        [Authorize(Policy = "ReceptionistOnly")]
        [HttpPost("receptionist-cancel-appointment/{centerId}/{doctorId}")]
        public async Task<IActionResult> ReceptionistCancelAppointment(int centerId, int doctorId, [FromBody] ReceptionistCancelAppointmentRequest request)
        {
            var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            var result = await slotService.ReceptionistCancelAppointmentAsync(centerId, doctorId, userId, request);
            return Ok(result);
        }

        [Authorize(Policy = "ReceptionistOnly")]
        [HttpPost("receptionist-reschedule-appointment/{centerId}/{doctorId}")]
        public async Task<IActionResult> ReceptionistRescheduleAppointment(int centerId, int doctorId, [FromBody] ReceptionistRescheduleAppointmentRequest request)
        {
            var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            var result = await slotService.ReceptionistRescheduleAppointmentAsync(centerId, doctorId, userId, request);
            return Ok(result);
        }
        [Authorize(Policy = "ReceptionistOnly")]
        [HttpPost("receptionist-enter-from-waitlist/{centerId}/{doctorId}")]
        public async Task<IActionResult> ReceptionistEnterFromWaitlist(int centerId, int doctorId, [FromBody] ReceptionistEnterFromWaitlistRequest request)
        {
            var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            return Ok(await slotService.ReceptionistEnterFromWaitlistAsync(centerId, doctorId, userId, request));
        }

        [Authorize(Policy = "ReceptionistOnly")]
        [HttpDelete("receptionist-remove-from-waitlist/{centerId}/{doctorId}/{waitListId}")]
        public async Task<IActionResult> ReceptionistRemoveFromWaitlist(int centerId, int doctorId, int waitListId)
        {
            var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            return Ok(await slotService.ReceptionistRemoveFromWaitlistAsync(centerId, doctorId, userId, waitListId));
        }
    }
}
