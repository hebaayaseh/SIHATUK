using Microsoft.EntityFrameworkCore;
using Sehatak.Application.Common;
using Sehatak.Application.DTOs.Exceptions;
using Sehatak.Application.DTOs.FinancialReport;
using Sehatak.Application.Interfaces.IFinancialReports;
using Sehatak.Domain.Enums.SharedEnums;
using Sehatak.Infrastructure.Data;

namespace Sehatak.Infrastructure.Services.FinancialReportServices
{
    public class SuperAdminFinancialSummaryService : ISuperAdminFinancialSummary
    {
        private readonly SharedDbContext sharedDbContext;
        public SuperAdminFinancialSummaryService(SharedDbContext sharedDbContext)
        {
            this.sharedDbContext = sharedDbContext;
        }

        public async Task<SuperAdminFinancialSummaryDto> GetAsync(int year, int? month)
        {
            // same validation and same period/queries as the Excel report, so the numbers match
            if (year < 1 || year > 9998)
                throw new BusinessException("Validation.InvalidYear");

            if (month.HasValue && (month.Value < 1 || month.Value > 12))
                throw new BusinessException("Validation.InvalidMonth");

            var periodStart = month.HasValue ? new DateTime(year, month.Value, 1) : new DateTime(year, 1, 1);
            var periodEnd = month.HasValue ? periodStart.AddMonths(1) : periodStart.AddYears(1);

            var fromUtc = ClinicClock.ToUtc(periodStart);
            var toUtc = ClinicClock.ToUtc(periodEnd);
            var fromDate = DateOnly.FromDateTime(periodStart);
            var toDate = DateOnly.FromDateTime(periodEnd);

            var payments = await sharedDbContext.subscriptionPayments
                .Where(p => p.RecordedBySuperAdminId != null
                         && p.PaidAt >= fromUtc
                         && p.PaidAt < toUtc)
                .Select(p => new { CenterName = p.Center!.Name, p.Amount, p.PaidAt })
                .ToListAsync();

            var subs = await sharedDbContext.CenterSubscriptions
                .Where(c => c.Status == SubscriptionStatus.Active
                         && c.StartDate >= fromDate
                         && c.StartDate < toDate)
                .Select(c => new { CenterName = c.Center.Name, c.AmountPaid, c.StartDate })
                .ToListAsync();

            var result = new SuperAdminFinancialSummaryDto { Year = year, Month = month };

            result.ConfirmedPayments = Build(payments.Select(x => (x.CenterName, x.Amount)));
            result.ActiveSubscriptions = Build(subs.Select(x => (x.CenterName, x.AmountPaid)));

            if (!month.HasValue)
            {
                for (var m = 1; m <= 12; m++)
                {
                    result.Months.Add(new MonthAmountsDto
                    {
                        Month = m,
                        ConfirmedPayments = payments.Where(p => ClinicClock.FromUtc(p.PaidAt).Month == m).Sum(p => p.Amount),
                        ActiveSubscriptions = subs.Where(s => s.StartDate.Month == m).Sum(s => s.AmountPaid)
                    });
                }
            }

            return result;
        }

        private static CenterAmountsDto Build(IEnumerable<(string CenterName, decimal Amount)> rows)
        {
            var list = rows.ToList();
            return new CenterAmountsDto
            {
                Total = list.Sum(x => x.Amount),
                Count = list.Count,
                ByCenter = list
                    .GroupBy(x => x.CenterName)
                    .Select(g => new CenterAmountItemDto { CenterName = g.Key, Total = g.Sum(x => x.Amount) })
                    .OrderByDescending(x => x.Total)
                    .ToList()
            };
        }
    }
}
