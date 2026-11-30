using System.Net;
using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Sehatak.Application.Common;
using Sehatak.Domain.Entities.SharedEntities;
using Sehatak.Domain.Enums.SharedEnums;
using Sehatak.IntegrationTests.Infrastructure;
using Shouldly;
using System.Net.Http.Json;

namespace Sehatak.IntegrationTests.Api;

/// <summary>
/// The super admin's platform tools over real HTTP: plans and their features, e-mails to centers, the yearly/monthly
/// financial report (.xlsx) and the tenant database migrations.
/// The shared test database is used by every suite, so lists are searched page by page and counts are only
/// compared where the test created every row involved.
/// </summary>
[Collection(SqlServerCollection.Name)]
public class PlansAndPlatformFlowTests(SqlServerFixture fx) : OnboardingFlowBase(fx)
{
    private static string Unique(string p) => $"{p} {Guid.NewGuid():N}"[..24];

    // The controller class name is part of this route, so it is read from the running app instead of being typed here.
    private string SearchUrl(int centerId)
    {
        var raw = Api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(e => e.RoutePattern.RawText!).First(t => t.EndsWith("/search-doctor/{centerId}"));
        return "/" + raw.TrimStart('/').Replace("{centerId}", centerId.ToString());
    }

    // ---------- helpers ----------

    private async Task<bool> PlanIsListedAsync(string token, string name)
    {
        for (var page = 1; page <= 200; page++)
        {
            var json = await OkJsonAsync(await GetAsync($"/Plan/list-of-plan?PageNumber={page}&PageSize=50", token));
            if (JsonContains(json.GetProperty("items"), name)) return true;
            if (json.GetProperty("items").GetArrayLength() < 50) return false;
        }
        return false;
    }

    private async Task<(int Id, string Name)> NewPlanAsync(string super, decimal price = 150m, int days = 30)
    {
        var name = Unique("Plan");
        var json = await OkJsonAsync(await PostAsync("/Plan/superAdmin-supscription-plan", new { Name = name, Price = price, DurationDays = days }, super));
        return (json.GetProperty("id").GetInt32(), name);
    }

    private async Task<(int Id, string Name)> NewFeatureAsync()
    {
        var name = Unique("Feature");
        await using var shared = Fx.Harness.NewSharedDb();
        var f = new PlatformFeature { NameOfFeature = name, Description = "e2e" };
        shared.PlatformFeatures.Add(f);
        await shared.SaveChangesAsync();
        return (f.Id, name);
    }

    // ---------- plans ----------

    [Fact]
    public async Task Super_admin_creates_a_plan_it_is_listed_and_the_numbers_are_saved()
    {
        var super = await SuperAdminLoginAsync();
        var (id, name) = await NewPlanAsync(super, 175m, 45);

        (await PlanIsListedAsync(super, name)).ShouldBeTrue();
        await using var shared = Fx.Harness.NewSharedDb();
        var plan = await shared.SubscriptionPlans.AsNoTracking().SingleAsync(p => p.Id == id);
        plan.Price.ShouldBe(175m);
        plan.DurationDays.ShouldBe(45);
        plan.IsActive.ShouldBeTrue();
    }

    [Theory]
    [InlineData("", 100, 30)]
    [InlineData("Valid name", -5, 30)]
    [InlineData("Valid name", 100, 0)]
    [InlineData("Valid name", 100, 4000)]
    public async Task A_plan_with_bad_values_is_refused(string name, decimal price, int days)
    {
        var super = await SuperAdminLoginAsync();
        (await PostAsync("/Plan/superAdmin-supscription-plan", new { Name = name, Price = price, DurationDays = days }, super))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Editing_a_plan_changes_only_the_fields_that_were_sent()
    {
        var super = await SuperAdminLoginAsync();
        var (id, name) = await NewPlanAsync(super, 100m, 30);

        var edited = await OkJsonAsync(await PostAsync($"/Plan/superAdmin-edit-plan/{id}", new { price = 300m }, super));
        edited.GetProperty("price").GetDecimal().ShouldBe(300m);
        edited.GetProperty("name").GetString().ShouldBe(name);
        edited.GetProperty("durationDays").GetInt32().ShouldBe(30);

        var renamed = Unique("Renamed");
        (await PostAsync($"/Plan/superAdmin-edit-plan/{id}", new { name = renamed, durationDays = 90 }, super)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PlanIsListedAsync(super, renamed)).ShouldBeTrue();
        (await PlanIsListedAsync(super, name)).ShouldBeFalse();

        await using var shared = Fx.Harness.NewSharedDb();
        var plan = await shared.SubscriptionPlans.AsNoTracking().SingleAsync(p => p.Id == id);
        plan.Price.ShouldBe(300m);
        plan.DurationDays.ShouldBe(90);
    }

    [Fact]
    public async Task Editing_a_plan_refuses_an_empty_request_bad_values_and_an_unknown_plan()
    {
        var super = await SuperAdminLoginAsync();
        var (id, _) = await NewPlanAsync(super);
        (await PostAsync($"/Plan/superAdmin-edit-plan/{id}", new { }, super)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync($"/Plan/superAdmin-edit-plan/{id}", new { price = -1m }, super)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync($"/Plan/superAdmin-edit-plan/{id}", new { name = "" }, super)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync($"/Plan/superAdmin-edit-plan/{id}", new { durationDays = 0 }, super)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync("/Plan/superAdmin-edit-plan/99999999", new { price = 10m }, super)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_plan_that_is_switched_off_disappears_from_the_list()
    {
        var super = await SuperAdminLoginAsync();
        var (id, name) = await NewPlanAsync(super);
        (await PlanIsListedAsync(super, name)).ShouldBeTrue();

        await using (var shared = Fx.Harness.NewSharedDb())
        {
            (await shared.SubscriptionPlans.SingleAsync(p => p.Id == id)).IsActive = false;
            await shared.SaveChangesAsync();
        }
        (await PlanIsListedAsync(super, name)).ShouldBeFalse();
    }

    // ---------- features ----------

    [Fact]
    public async Task A_feature_is_assigned_to_a_plan_and_shows_in_the_plan_list_and_its_feature_list()
    {
        var super = await SuperAdminLoginAsync();
        var (planId, planName) = await NewPlanAsync(super);
        var (featureId, featureName) = await NewFeatureAsync();

        var assigned = await OkJsonAsync(await PostAsync($"/Plan/superAdmin-assign-feature/{planId}", new { featureId }, super));
        assigned.GetProperty("featureName").GetString().ShouldBe(featureName);

        // the super admin and the center admin both read the plan's features
        var forSuper = await OkJsonAsync(await GetAsync($"/Plan/superAdminOrAdmin-get-features/{planId}?PageNumber=1&PageSize=10", super));
        forSuper.GetProperty("totalCount").GetInt32().ShouldBe(1);
        JsonContains(forSuper, featureName).ShouldBeTrue(forSuper.ToString());
        (await GetAsync($"/Plan/superAdminOrAdmin-get-features/{planId}?PageNumber=1&PageSize=10", AdminToken)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // and the public plan list carries the feature name next to the plan
        for (var page = 1; page <= 200; page++)
        {
            var list = await OkJsonAsync(await GetAsync($"/Plan/list-of-plan?PageNumber={page}&PageSize=50", super));
            var mine = list.GetProperty("items").EnumerateArray().FirstOrDefault(i => i.GetProperty("name").GetString() == planName);
            if (mine.ValueKind == JsonValueKind.Object)
            {
                JsonContains(mine, featureName).ShouldBeTrue(mine.ToString());
                return;
            }
            if (list.GetProperty("items").GetArrayLength() < 50) break;
        }
        throw new ShouldAssertException("The plan was not found in the plan list.");
    }

    [Fact]
    public async Task A_feature_cannot_be_assigned_twice_or_to_unknown_plans_or_unknown_features()
    {
        var super = await SuperAdminLoginAsync();
        var (planId, _) = await NewPlanAsync(super);
        var (featureId, _) = await NewFeatureAsync();

        (await PostAsync($"/Plan/superAdmin-assign-feature/{planId}", new { featureId }, super)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PostAsync($"/Plan/superAdmin-assign-feature/{planId}", new { featureId }, super)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync($"/Plan/superAdmin-assign-feature/{planId}", new { featureId = 99999999 }, super)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync("/Plan/superAdmin-assign-feature/99999999", new { featureId }, super)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        await using var shared = Fx.Harness.NewSharedDb();
        (await shared.PlanFeatures.CountAsync(x => x.PlanId == planId)).ShouldBe(1);
    }

    [Fact]
    public async Task Plan_endpoints_follow_the_roles()
    {
        var super = await SuperAdminLoginAsync();
        var (planId, _) = await NewPlanAsync(super);
        var p = await RegisterVerifyLoginAsync();

        (await GetAsync("/Plan/list-of-plan")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await GetAsync("/Plan/list-of-plan", p.Token)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await GetAsync("/Plan/list-of-plan", AdminToken)).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await PostAsync("/Plan/superAdmin-supscription-plan", new { Name = "x", Price = 1m, DurationDays = 1 }, AdminToken)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await PostAsync($"/Plan/superAdmin-edit-plan/{planId}", new { price = 1m }, AdminToken)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await PostAsync($"/Plan/superAdmin-assign-feature/{planId}", new { featureId = 1 }, AdminToken)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await PostAsync($"/Plan/superAdmin-edit-plan/{planId}", new { price = 1m })).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await GetAsync($"/Plan/superAdminOrAdmin-get-features/{planId}", p.Token)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // ---------- e-mails to centers ----------

    [Fact]
    public async Task Super_admin_sends_an_email_to_one_center_to_all_active_centers_and_to_expired_ones()
    {
        var o = await OnboardAsync();
        var super = o.SuperToken;
        var url = "/SendEmails/send-email";

        var one = await OkJsonAsync(await PostAsync(url, new { Target = "specific", CenterId = o.CenterId, Subject = "Hello", Message = "Maintenance tonight" }, super));
        one.GetProperty("sentTo").GetInt32().ShouldBe(1);

        var active = await OkJsonAsync(await PostAsync(url, new { Target = "Active", Subject = "Hello all", Message = "News" }, super));
        active.GetProperty("sentTo").GetInt32().ShouldBeGreaterThanOrEqualTo(1);

        // the same center's subscription runs out; now it belongs to the "expired" audience
        var sub = (await SubscriptionsAsync(o.CenterId)).Single();
        await SetSubscriptionDatesAsync(sub.Id, ClinicClock.Today.AddDays(-40), ClinicClock.Today.AddDays(-10));
        await RunExpiryJobAsync();
        (await CenterAsync(o.CenterId)).CenterStatus.ShouldBe(CenterStatus.Suspended);

        var expired = await OkJsonAsync(await PostAsync(url, new { Target = "expired", Subject = "Renew", Message = "Please renew" }, super));
        expired.GetProperty("sentTo").GetInt32().ShouldBeGreaterThanOrEqualTo(1);

        // a suspended center can still be addressed directly (so it can be told to renew)
        (await OkJsonAsync(await PostAsync(url, new { Target = "specific", CenterId = o.CenterId, Subject = "Renew", Message = "Please renew" }, super)))
            .GetProperty("sentTo").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task The_email_endpoint_refuses_bad_input_and_everyone_but_the_super_admin()
    {
        var super = await SuperAdminLoginAsync();
        var url = "/SendEmails/send-email";

        (await PostAsync(url, new { Target = "everyone", Subject = "s", Message = "m" }, super)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync(url, new { Target = "specific", Subject = "s", Message = "m" }, super)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);          // no center
        (await PostAsync(url, new { Target = "specific", CenterId = 99999999, Subject = "s", Message = "m" }, super)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync(url, new { Target = "active", Subject = "", Message = "m" }, super)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync(url, new { Target = "active", Subject = "s", Message = "" }, super)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        (await PostAsync(url, new { Target = "active", Subject = "s", Message = "m" })).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await PostAsync(url, new { Target = "active", Subject = "s", Message = "m" }, AdminToken)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // ---------- super admin financial report (.xlsx) ----------

    private async Task<XLWorkbook> ReportAsync(string super, string query)
    {
        var res = await GetAsync($"/FinancialReport/superAdmin-financial-report?{query}", super);
        res.StatusCode.ShouldBe(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        res.Content.Headers.ContentType!.MediaType.ShouldBe("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        return new XLWorkbook(new MemoryStream(await res.Content.ReadAsByteArrayAsync()));
    }

    private static List<string> Column1(IXLWorksheet sheet) =>
        sheet.RowsUsed().Select(r => r.Cell(1).GetString()).ToList();

    [Fact]
    public async Task The_financial_report_lists_a_newly_activated_center_in_its_month_and_not_in_other_periods()
    {
        var o = await OnboardAsync();
        var start = (await SubscriptionsAsync(o.CenterId)).Single().StartDate;

        using (var monthly = await ReportAsync(o.SuperToken, $"year={start.Year}&month={start.Month}"))
        {
            monthly.Worksheets.Select(w => w.Name).ShouldBe(new[] { "Payment confirmed", "Active Subscription" });
            Column1(monthly.Worksheet("Active Subscription")).ShouldContain(o.Name);
            Column1(monthly.Worksheet("Payment confirmed")).ShouldContain("Amount Total");
        }
        using (var yearly = await ReportAsync(o.SuperToken, $"year={start.Year}"))
            Column1(yearly.Worksheet("Active Subscription")).ShouldContain(o.Name);
        using (var other = await ReportAsync(o.SuperToken, "year=2020&month=1"))
            Column1(other.Worksheet("Active Subscription")).ShouldNotContain(o.Name);
    }

    [Theory]
    [InlineData("year=2026&month=13")]
    [InlineData("year=2026&month=0")]
    [InlineData("year=0")]
    public async Task The_financial_report_refuses_an_impossible_period(string query)
    {
        var super = await SuperAdminLoginAsync();
        (await GetAsync($"/FinancialReport/superAdmin-financial-report?{query}", super)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_financial_report_is_for_the_super_admin_only()
    {
        var url = "/FinancialReport/superAdmin-financial-report?year=2026";
        (await GetAsync(url)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await GetAsync(url, AdminToken)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // ---------- tenant migrations ----------

    [Fact]
    public async Task Super_admin_migrates_one_tenant_and_the_database_stays_usable()
    {
        var super = await SuperAdminLoginAsync();
        var json = await OkJsonAsync(await PostAsync($"/MigrateTenant/superAdmin-migrate-tenant/{C.Id}", new { }, super));
        json.GetProperty("success").GetBoolean().ShouldBeTrue(json.ToString());
        json.GetProperty("centerId").GetInt32().ShouldBe(C.Id);

        // nothing broke: the center still answers
        (await GetAsync($"{SearchUrl(C.Id)}?PageNumber=1&PageSize=10")).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await PostAsync("/MigrateTenant/superAdmin-migrate-tenant/99999999", new { }, super)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // Migrates EVERY center in the shared test database one after the other, so it grows with the number of
    // centers the other tests created. It runs on its own client because the default one gives up after 100 seconds.
    [Fact]
    [Trait("Category", "Slow")]
    public async Task Super_admin_migrates_all_tenants_and_the_counts_add_up()
    {
        var super = await SuperAdminLoginAsync();
        using var client = Api.CreateClient();
        client.Timeout = TimeSpan.FromMinutes(20);
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", super);
        var json = await OkJsonAsync(await client.PostAsJsonAsync("/MigrateTenant/superAdmin-migrate-all-tenants", new { }));

        var total = json.GetProperty("totalCenters").GetInt32();
        total.ShouldBeGreaterThanOrEqualTo(1);
        (json.GetProperty("succeededCount").GetInt32() + json.GetProperty("failedCount").GetInt32()).ShouldBe(total);
        json.GetProperty("succeeded").EnumerateArray().Select(x => x.GetProperty("centerId").GetInt32()).ShouldContain(C.Id, json.ToString());
    }

    [Fact]
    public async Task Migration_endpoints_are_for_the_super_admin_only()
    {
        (await PostAsync("/MigrateTenant/superAdmin-migrate-all-tenants", new { })).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await PostAsync("/MigrateTenant/superAdmin-migrate-all-tenants", new { }, AdminToken)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await PostAsync($"/MigrateTenant/superAdmin-migrate-tenant/{C.Id}", new { }, AdminToken)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
