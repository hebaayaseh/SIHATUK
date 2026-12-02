using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Sehatak.Application.Common;
using Sehatak.Domain.Enums.SharedEnums;
using Sehatak.IntegrationTests.Infrastructure;
using Shouldly;
using ActivationJob = Sehatak.Infrastructure.Services.SuperAdminService.Background.SubscriptionActivationService;

namespace Sehatak.IntegrationTests.Api;

/// <summary>
/// The hourly "your subscription ends within 7 days" reminder of the real background service. The test host replaces the
/// e-mail sender with a fresh fake per scope, so what is checked is the stamp the job leaves on the subscription
/// (RenewalReminderSentAt): set once when the reminder is taken, never set twice, and only for the right subscriptions.
/// </summary>
[Collection(SqlServerCollection.Name)]
public class SubscriptionReminderFlowTests(SqlServerFixture fx) : OnboardingFlowBase(fx)
{
    private async Task RunReminderJobAsync()
    {
        var job = new ActivationJob(Api.Services.GetRequiredService<IServiceScopeFactory>(), NullLogger<ActivationJob>.Instance);
        var method = typeof(ActivationJob).GetMethod("SendRenewalReminders", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        await (Task)method.Invoke(job, null)!;
    }

    private async Task<DateTime?> StampAsync(int subscriptionId)
    {
        await using var shared = Fx.Harness.NewSharedDb();
        return (await shared.CenterSubscriptions.AsNoTracking().SingleAsync(s => s.Id == subscriptionId)).RenewalReminderSentAt;
    }

    private async Task<int> ActiveSubscriptionIdAsync(Onboarded o) => (await SubscriptionsAsync(o.CenterId)).Single().Id;

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(7)]
    public async Task A_subscription_ending_within_seven_days_gets_its_reminder_stamped_once(int daysLeft)
    {
        var o = await OnboardAsync();
        var id = await ActiveSubscriptionIdAsync(o);
        await SetSubscriptionDatesAsync(id, ClinicClock.Today.AddDays(daysLeft - 30), ClinicClock.Today.AddDays(daysLeft));
        (await StampAsync(id)).ShouldBeNull();

        await RunReminderJobAsync();
        var first = await StampAsync(id);
        first.ShouldNotBeNull();

        // every later pass (the job runs each hour) leaves it alone: one reminder per subscription
        await RunReminderJobAsync();
        await RunReminderJobAsync();
        (await StampAsync(id)).ShouldBe(first);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(20)]
    public async Task A_subscription_with_more_than_seven_days_left_is_not_reminded_yet(int daysLeft)
    {
        var o = await OnboardAsync();
        var id = await ActiveSubscriptionIdAsync(o);
        await SetSubscriptionDatesAsync(id, ClinicClock.Today.AddDays(daysLeft - 30), ClinicClock.Today.AddDays(daysLeft));

        await RunReminderJobAsync();
        (await StampAsync(id)).ShouldBeNull();

        // a week later the same subscription is inside the window and is reminded
        await SetSubscriptionDatesAsync(id, ClinicClock.Today.AddDays(-25), ClinicClock.Today.AddDays(5));
        await RunReminderJobAsync();
        (await StampAsync(id)).ShouldNotBeNull();
    }

    [Fact]
    public async Task Only_active_subscriptions_that_have_not_ended_are_reminded()
    {
        var o = await OnboardAsync();
        var id = await ActiveSubscriptionIdAsync(o);

        // ends today: that is the expiry job's business, not a reminder
        await SetSubscriptionDatesAsync(id, ClinicClock.Today.AddDays(-30), ClinicClock.Today);
        await RunReminderJobAsync();
        (await StampAsync(id)).ShouldBeNull();

        // a pending (queued) or an expired subscription is never reminded
        await SetSubscriptionDatesAsync(id, ClinicClock.Today.AddDays(-25), ClinicClock.Today.AddDays(3), SubscriptionStatus.Pending);
        await RunReminderJobAsync();
        (await StampAsync(id)).ShouldBeNull();

        await SetSubscriptionDatesAsync(id, ClinicClock.Today.AddDays(-25), ClinicClock.Today.AddDays(3), SubscriptionStatus.Expired);
        await RunReminderJobAsync();
        (await StampAsync(id)).ShouldBeNull();

        await SetSubscriptionDatesAsync(id, ClinicClock.Today.AddDays(-25), ClinicClock.Today.AddDays(3), SubscriptionStatus.Active);
        await RunReminderJobAsync();
        (await StampAsync(id)).ShouldNotBeNull();
    }

    [Fact]
    public async Task A_center_without_an_admin_email_is_skipped_and_reminded_once_it_has_one()
    {
        var o = await OnboardAsync();
        var id = await ActiveSubscriptionIdAsync(o);
        await SetSubscriptionDatesAsync(id, ClinicClock.Today.AddDays(-27), ClinicClock.Today.AddDays(3));

        await using (var shared = Fx.Harness.NewSharedDb())
        {
            (await shared.MedicalCenters.SingleAsync(c => c.Id == o.CenterId)).AdminEmail = null;
            await shared.SaveChangesAsync();
        }
        await RunReminderJobAsync();
        (await StampAsync(id)).ShouldBeNull();

        await using (var shared = Fx.Harness.NewSharedDb())
        {
            (await shared.MedicalCenters.SingleAsync(c => c.Id == o.CenterId)).AdminEmail = o.AdminEmail;
            await shared.SaveChangesAsync();
        }
        await RunReminderJobAsync();
        (await StampAsync(id)).ShouldNotBeNull();
    }

    [Fact]
    public async Task Each_subscription_gets_its_own_reminder_so_a_renewal_is_reminded_again_when_its_own_end_is_near()
    {
        var o = await OnboardAsync();
        var first = await ActiveSubscriptionIdAsync(o);
        await SetSubscriptionDatesAsync(first, ClinicClock.Today.AddDays(-25), ClinicClock.Today.AddDays(5));
        await RunReminderJobAsync();
        (await StampAsync(first)).ShouldNotBeNull();

        // the owner renews early: a queued subscription starts when the old one ends and has no stamp of its own
        var renewed = await SendAsync(HttpMethod.Post, $"/RenewSubscription/renew-active-subscription/{o.CenterId}", await AdminTokenAsync(o), new { newPlanId = o.PlanId });
        renewed.StatusCode.ShouldBe(System.Net.HttpStatusCode.OK, await renewed.Content.ReadAsStringAsync());

        var second = (await SubscriptionsAsync(o.CenterId)).Single(s => s.Id != first);
        (await StampAsync(second.Id)).ShouldBeNull();
        (await StampAsync(first)).ShouldNotBeNull();
    }
}
