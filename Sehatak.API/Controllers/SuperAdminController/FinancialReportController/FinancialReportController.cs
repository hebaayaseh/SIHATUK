using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sehatak.Application.DTOs.FinancialReport;
using Sehatak.Application.Interfaces.IFinancialReports;

namespace Sehatak.API.Controllers.SuperAdminController.FinancialReport
{
    [ApiController]
    [Route("[Controller]")]
    public class FinancialReportController : ControllerBase
    {
        private readonly IFinancialReport financialReport;
        private readonly ISuperAdminFinancialSummary summary;
        public FinancialReportController(IFinancialReport financialReport, ISuperAdminFinancialSummary summary)
        {
            this.financialReport = financialReport;
            this.summary = summary;
        }
        [Authorize(Policy = "SuperAdminOnly")]
        [HttpGet("superAdmin-financial-report")]
        public async Task<IActionResult> ExportReport([FromQuery] int year, [FromQuery] int? month)
        {
            var request = new FinancialReportRequestDto { Year = year, Month = month };
            var fileBytes = await financialReport.GenerateReportAsync(request);

            var fileName = month.HasValue
                ? $"financial-report-{year}-{month:D2}.xlsx"
                : $"financial-report-{year}.xlsx";

            return File(
                fileBytes,
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                fileName
            );

        }

        /// <summary>Dashboard version of the Excel report. Without month = the whole year, with a per-month breakdown.</summary>
        [Authorize(Policy = "SuperAdminOnly")]
        [HttpGet("superAdmin-financial-summary")]
        public async Task<IActionResult> FinancialSummary([FromQuery] int year, [FromQuery] int? month)
        {
            var result = await summary.GetAsync(year, month);
            return Ok(result);
        }
    }
}
