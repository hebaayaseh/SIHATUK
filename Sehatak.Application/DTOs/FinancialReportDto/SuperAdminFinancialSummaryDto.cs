namespace Sehatak.Application.DTOs.FinancialReport
{
    /// <summary>Dashboard version of the super-admin Excel report (monthly or yearly).</summary>
    public class SuperAdminFinancialSummaryDto
    {
        public int Year { get; set; }
        public int? Month { get; set; }

        /// <summary>Sheet "Payment confirmed": payments confirmed by a super admin.</summary>
        public CenterAmountsDto ConfirmedPayments { get; set; } = new();

        /// <summary>Sheet "Active Subscription": amounts of subscriptions that started in the period.</summary>
        public CenterAmountsDto ActiveSubscriptions { get; set; } = new();

        /// <summary>Filled only for a yearly request: one entry per month 1..12.</summary>
        public List<MonthAmountsDto> Months { get; set; } = new();
    }

    public class CenterAmountsDto
    {
        public decimal Total { get; set; }
        public int Count { get; set; }
        public List<CenterAmountItemDto> ByCenter { get; set; } = new();
    }

    public class CenterAmountItemDto
    {
        public string CenterName { get; set; } = string.Empty;
        public decimal Total { get; set; }
    }

    public class MonthAmountsDto
    {
        public int Month { get; set; }
        public decimal ConfirmedPayments { get; set; }
        public decimal ActiveSubscriptions { get; set; }
    }
}
