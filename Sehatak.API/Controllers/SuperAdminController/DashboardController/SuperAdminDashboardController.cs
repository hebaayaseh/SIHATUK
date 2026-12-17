using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sehatak.Application.Interfaces.ISuperAdminDashboard;

namespace Sehatak.API.Controllers.SuperAdminController.Dashboard
{
    [ApiController]
    [Route("[Controller]")]
    public class SuperAdminDashboardController : ControllerBase
    {
        private readonly ISuperAdminDashboard dashboard;
        public SuperAdminDashboardController(ISuperAdminDashboard dashboard)
        {
            this.dashboard = dashboard;
        }

        [Authorize(Policy = "SuperAdminOnly")]
        [HttpGet("superAdmin-dashboard")]
        public async Task<IActionResult> GetDashboard([FromQuery] int centersCount = 5)
        {
            var result = await dashboard.GetAsync(centersCount);
            return Ok(result);
        }
    }
}
