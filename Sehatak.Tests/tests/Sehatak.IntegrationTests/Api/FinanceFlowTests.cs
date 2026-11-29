using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sehatak.Application.Common;
using Sehatak.IntegrationTests.Infrastructure;
using Shouldly;

namespace Sehatak.IntegrationTests.Api;

/// <summary>E2E batch 9a: the owner's expenses and salaries over HTTP, and how they reach the monthly profit report.</summary>
[Collection(SqlServerCollection.Name)]
public class FinanceFlowTests(SqlServerFixture fx) : FlowTestBase(fx)
{
    private static DateOnly Today => ClinicClock.Today;
    private string Month => $"year={Today.Year}&month={Today.Month}";

    private Task<HttpResponseMessage> AddExpense(decimal amount, int section = 4, string? name = "rent", string? date = null) =>
        PostAsync($"/Expense/admin-add-expense/{C.Id}", new { name, amount, section, expenseDate = date ?? Today.ToString("yyyy-MM-dd") }, AdminToken);

    private async Task<JsonElement> ReportAsync() =>
        await OkJsonAsync(await GetAsync($"/FinancialReport/admin-net-profit/{C.Id}?{Month}", AdminToken));

    private static async Task Ok(HttpResponseMessage r) => r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());

    // ---------- expenses ----------

    [Fact]
    public async Task An_expense_goes_through_add_list_update_delete_and_the_profit_report_follows()
    {
        var add = await OkJsonAsync(await AddExpense(30m, name: "rent"));
        var id = add.GetProperty("id").GetInt32();
        add.GetProperty("section").GetString().ShouldBe("Center");

        var list = await OkJsonAsync(await GetAsync($"/Expense/admin-get-expenses/{C.Id}?{Month}&PageNumber=1&PageSize=10", AdminToken));
        list.GetProperty("totalCount").GetInt32().ShouldBe(1);
        JsonContains(list, "rent").ShouldBeTrue(list.ToString());
        (await ReportAsync()).GetProperty("centerExpenses").GetDecimal().ShouldBe(30m);

        // the amount changes
        await Ok(await SendAsync(HttpMethod.Put, $"/Expense/admin-update-expense/{C.Id}/{id}", AdminToken, new { amount = 45m, name = "rent (april)" }));
        (await ReportAsync()).GetProperty("centerExpenses").GetDecimal().ShouldBe(45m);
        JsonContains(await OkJsonAsync(await GetAsync($"/Expense/admin-get-expenses/{C.Id}?{Month}&PageNumber=1&PageSize=10", AdminToken)), "rent (april)").ShouldBeTrue();

        // deleted: gone from both
        await Ok(await SendAsync(HttpMethod.Delete, $"/Expense/admin-delete-expense/{C.Id}/{id}", AdminToken));
        (await OkJsonAsync(await GetAsync($"/Expense/admin-get-expenses/{C.Id}?{Month}&PageNumber=1&PageSize=10", AdminToken))).GetProperty("totalCount").GetInt32().ShouldBe(0);
        (await ReportAsync()).GetProperty("centerExpenses").GetDecimal().ShouldBe(0m);
    }

    [Fact]
    public async Task The_expense_list_can_be_filtered_by_section_and_is_newest_first()
    {
        await AddExpense(10m, section: 1, name: "gm");
        await AddExpense(20m, section: 2, name: "lab");
        await AddExpense(40m, section: 4, name: "center");

        var lab = await OkJsonAsync(await GetAsync($"/Expense/admin-get-expenses/{C.Id}?{Month}&section=2&PageNumber=1&PageSize=10", AdminToken));
        lab.GetProperty("totalCount").GetInt32().ShouldBe(1);
        JsonContains(lab, "lab").ShouldBeTrue();

        var all = await OkJsonAsync(await GetAsync($"/Expense/admin-get-expenses/{C.Id}?{Month}&PageNumber=1&PageSize=10", AdminToken));
        all.GetProperty("totalCount").GetInt32().ShouldBe(3);
        all.GetProperty("items")[0].GetProperty("name").GetString().ShouldBe("center");     // same date: the last added first
    }

    [Fact]
    public async Task An_expense_outside_the_month_is_not_in_that_months_list_or_profit()
    {
        var lastMonth = Today.AddMonths(-1);
        await AddExpense(99m, date: lastMonth.ToString("yyyy-MM-dd"));

        (await OkJsonAsync(await GetAsync($"/Expense/admin-get-expenses/{C.Id}?{Month}&PageNumber=1&PageSize=10", AdminToken))).GetProperty("totalCount").GetInt32().ShouldBe(0);
        (await ReportAsync()).GetProperty("centerExpenses").GetDecimal().ShouldBe(0m);

        var other = await OkJsonAsync(await GetAsync($"/FinancialReport/admin-net-profit/{C.Id}?year={lastMonth.Year}&month={lastMonth.Month}", AdminToken));
        other.GetProperty("centerExpenses").GetDecimal().ShouldBe(99m);
    }

    [Theory]
    [InlineData(0, 4)]
    [InlineData(-5, 4)]
    [InlineData(100_000_000, 4)]
    [InlineData(10, 99)]
    [InlineData(10, 0)]
    public async Task A_bad_amount_or_section_is_a_clean_400_and_nothing_is_stored(decimal amount, int section)
    {
        ((int)(await AddExpense(amount, section)).StatusCode).ShouldBe(400);

        await using var db = Db();
        (await db.Expenses.AnyAsync()).ShouldBeFalse();
    }

    [Fact]
    public async Task A_name_longer_than_150_characters_is_refused()
    {
        ((int)(await AddExpense(10m, name: new string('x', 151))).StatusCode).ShouldBe(400);
    }

    [Fact]
    public async Task Updating_or_deleting_an_expense_that_does_not_exist_is_a_400()
    {
        ((int)(await SendAsync(HttpMethod.Put, $"/Expense/admin-update-expense/{C.Id}/99999999", AdminToken, new { amount = 5m })).StatusCode).ShouldBe(400);
        ((int)(await SendAsync(HttpMethod.Delete, $"/Expense/admin-delete-expense/{C.Id}/99999999", AdminToken)).StatusCode).ShouldBe(400);
        ((int)(await GetAsync($"/Expense/admin-get-expenses/{C.Id}?year={Today.Year}&month=13&PageNumber=1&PageSize=10", AdminToken)).StatusCode).ShouldBe(400);
    }

    [Fact]
    public async Task Expenses_are_for_the_owner_only()
    {
        foreach (var role in new[] { "Doctor", "Receptionist", "Patient", "LabTechnician", "Nurse" })
        {
            (await PostAsync($"/Expense/admin-add-expense/{C.Id}", new { name = "x", amount = 1m, section = 4, expenseDate = Today.ToString("yyyy-MM-dd") }, Token(role, C.Id, 1))).StatusCode.ShouldBe(HttpStatusCode.Forbidden, role);
            (await GetAsync($"/Expense/admin-get-expenses/{C.Id}?{Month}&PageNumber=1&PageSize=10", Token(role, C.Id, 1))).StatusCode.ShouldBe(HttpStatusCode.Forbidden, role);
        }
        (await GetAsync($"/Expense/admin-get-expenses/{C.Id}?{Month}&PageNumber=1&PageSize=10")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await GetAsync($"/Expense/admin-get-expenses/{C.Id + 1}?{Month}&PageNumber=1&PageSize=10", AdminToken)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // ---------- salaries ----------

    [Fact]
    public async Task Salaries_are_set_per_category_and_per_doctor_updated_in_place_and_reach_the_profit_report()
    {
        await Ok(await SendAsync(HttpMethod.Put, $"/Salary/admin-set-category-salary/{C.Id}", AdminToken, new { year = Today.Year, month = Today.Month, category = 1, amount = 1000m }));
        await Ok(await SendAsync(HttpMethod.Put, $"/Salary/admin-set-doctor-salary/{C.Id}", AdminToken, new { doctorId = Doc.DoctorId, year = Today.Year, month = Today.Month, amount = 500m }));

        var list = await OkJsonAsync(await GetAsync($"/Salary/admin-get-salaries/{C.Id}?{Month}", AdminToken));
        list.GetProperty("categoriesTotal").GetDecimal().ShouldBe(1000m);
        list.GetProperty("doctorsTotal").GetDecimal().ShouldBe(500m);
        (await ReportAsync()).GetProperty("salaries").GetProperty("totalSalaries").GetDecimal().ShouldBe(1500m);

        // setting it again changes the same row instead of adding a second one
        await Ok(await SendAsync(HttpMethod.Put, $"/Salary/admin-set-category-salary/{C.Id}", AdminToken, new { year = Today.Year, month = Today.Month, category = 1, amount = 1200m }));
        await using (var db = Db()) (await db.MonthlySalaries.CountAsync(s => s.Year == Today.Year && s.Month == Today.Month)).ShouldBe(1);
        (await ReportAsync()).GetProperty("salaries").GetProperty("totalSalaries").GetDecimal().ShouldBe(1700m);

        // another month is separate
        var other = Today.AddMonths(-1);
        (await OkJsonAsync(await GetAsync($"/FinancialReport/admin-net-profit/{C.Id}?year={other.Year}&month={other.Month}", AdminToken)))
            .GetProperty("salaries").GetProperty("totalSalaries").GetDecimal().ShouldBe(0m);
    }

    [Fact]
    public async Task Net_profit_is_income_minus_expenses_minus_salaries_for_a_real_month()
    {
        await AddExpense(30m);
        await SendAsync(HttpMethod.Put, $"/Salary/admin-set-category-salary/{C.Id}", AdminToken, new { year = Today.Year, month = Today.Month, category = 2, amount = 200m });

        var r = await ReportAsync();

        var income = r.GetProperty("monthTotal").GetDecimal();
        r.GetProperty("netProfit").GetDecimal().ShouldBe(income - 30m - 200m);
    }

    [Theory]
    [InlineData(-1, 1, 1)]
    [InlineData(100_000_000, 1, 1)]
    [InlineData(100, 0, 1)]
    [InlineData(100, 13, 1)]
    [InlineData(100, 1, 99)]
    public async Task A_bad_salary_request_is_a_400(decimal amount, int month, int category)
    {
        var res = await SendAsync(HttpMethod.Put, $"/Salary/admin-set-category-salary/{C.Id}", AdminToken, new { year = Today.Year, month, category, amount });

        ((int)res.StatusCode).ShouldBe(400);
    }

    [Fact]
    public async Task A_doctor_salary_needs_a_real_doctor_of_this_center()
    {
        var res = await SendAsync(HttpMethod.Put, $"/Salary/admin-set-doctor-salary/{C.Id}", AdminToken, new { doctorId = 99999999, year = Today.Year, month = Today.Month, amount = 100m });

        ((int)res.StatusCode).ShouldBe(400);
    }

    [Fact]
    public async Task Salaries_are_for_the_owner_only()
    {
        foreach (var role in new[] { "Doctor", "Receptionist", "Patient", "LabTechnician" })
        {
            (await SendAsync(HttpMethod.Put, $"/Salary/admin-set-category-salary/{C.Id}", Token(role, C.Id, 1), new { year = Today.Year, month = Today.Month, category = 1, amount = 1m })).StatusCode.ShouldBe(HttpStatusCode.Forbidden, role);
            (await GetAsync($"/Salary/admin-get-salaries/{C.Id}?{Month}", Token(role, C.Id, 1))).StatusCode.ShouldBe(HttpStatusCode.Forbidden, role);
        }
        (await GetAsync($"/Salary/admin-get-salaries/{C.Id}?{Month}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
