using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sehatak.Application.Common;
using Sehatak.IntegrationTests.Infrastructure;
using Shouldly;

namespace Sehatak.IntegrationTests.Api;

/// <summary>
/// E2E batch 9c: feedback from users and guests to the super admin (with his notifications and reply),
/// and the patient's medication reminders. Needs OnboardingFlowBase from batch 6 for the super admin login.
/// </summary>
[Collection(SqlServerCollection.Name)]
public class FeedbackAndRemindersFlowTests(SqlServerFixture fx) : OnboardingFlowBase(fx)
{
    private string PatientToken(PatientInfo p) => Token("Patient", C.Id, p.UserId);
    private static async Task Ok(HttpResponseMessage r) => r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());

    private Task<HttpResponseMessage> Submit(PatientInfo p, string subject = "App crashes", string message = "It closes when I open my results.", int type = 1) =>
        PostAsync($"/Feedback/submit-feedback/{C.Id}", new { type, subject, message }, PatientToken(p));

    // ---------- feedback ----------

    [Fact]
    public async Task A_feedback_goes_from_the_patient_to_the_super_admin_and_the_reply_comes_back()
    {
        var super = await SuperAdminLoginAsync();
        var p = await C.AddPatientAsync();
        var other = await C.AddPatientAsync();

        await Ok(await Submit(p));

        // the sender sees it, somebody else does not
        var mine = await OkJsonAsync(await GetAsync($"/Feedback/get-my-feedbacks/{C.Id}?PageNumber=1&PageSize=10", PatientToken(p)));
        mine.GetProperty("totalCount").GetInt32().ShouldBe(1);
        (await OkJsonAsync(await GetAsync($"/Feedback/get-my-feedbacks/{C.Id}?PageNumber=1&PageSize=10", PatientToken(other)))).GetProperty("totalCount").GetInt32().ShouldBe(0);

        // the super admin got a notification and sees it in the inbox, filtered by center and status
        (await OkJsonAsync(await GetAsync("/Feedback/superAdmin-unread-notifications-count", super))).GetProperty("unreadCount").GetInt32().ShouldBeGreaterThan(0);
        var inbox = await OkJsonAsync(await GetAsync($"/Feedback/superAdmin-get-feedbacks?PageNumber=1&PageSize=10&centerId={C.Id}&status=1", super));
        inbox.GetProperty("totalCount").GetInt32().ShouldBe(1);
        JsonContains(inbox, "App crashes").ShouldBeTrue(inbox.ToString());
        int feedbackId;
        await using (var shared = Fx.Harness.NewSharedDb())
            feedbackId = await shared.Feedbacks.Where(f => f.CenterId == C.Id).Select(f => f.Id).SingleAsync();

        // in progress, then answered
        await Ok(await SendAsync(HttpMethod.Patch, $"/Feedback/superAdmin-update-feedback-status/{feedbackId}", super, new { status = 2 }));
        await using (var shared = Fx.Harness.NewSharedDb())
            ((int)(await shared.Feedbacks.SingleAsync(f => f.Id == feedbackId)).Status).ShouldBe(2);

        await Ok(await PostAsync($"/Feedback/superAdmin-reply-feedback/{feedbackId}", new { reply = "Fixed in the next version.", status = 3 }, super));

        var after = await OkJsonAsync(await GetAsync($"/Feedback/get-my-feedbacks/{C.Id}?PageNumber=1&PageSize=10", PatientToken(p)));
        JsonContains(after, "Fixed in the next version.").ShouldBeTrue(after.ToString());
        JsonContains(after, "Resolved").ShouldBeTrue(after.ToString());

        // nothing is left in the "New" bucket
        (await OkJsonAsync(await GetAsync($"/Feedback/superAdmin-get-feedbacks?PageNumber=1&PageSize=10&centerId={C.Id}&status=1", super))).GetProperty("totalCount").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task A_guest_can_send_feedback_without_logging_in_and_the_super_admin_sees_it()
    {
        var super = await SuperAdminLoginAsync();

        var res = await PostAsync("/Feedback/submit-guest-feedback", new { name = "Visitor", email = "visitor@test.local", phone = "0591234567", centerId = C.Id, type = 3, subject = "Nice idea", message = "Please add dark mode." });
        await Ok(res);

        var inbox = await OkJsonAsync(await GetAsync($"/Feedback/superAdmin-get-feedbacks?PageNumber=1&PageSize=10&type=3&centerId={C.Id}", super));
        JsonContains(inbox, "Please add dark mode.").ShouldBeTrue(inbox.ToString());

        // a guest with no center at all is fine too, an unknown center is not
        await Ok(await PostAsync("/Feedback/submit-guest-feedback", new { name = "Visitor", email = "visitor@test.local", type = 4, subject = "Hello", message = "General question." }));
        ((int)(await PostAsync("/Feedback/submit-guest-feedback", new { name = "Visitor", email = "visitor@test.local", centerId = 99999999, type = 4, subject = "Hello", message = "General question." })).StatusCode).ShouldBe(400);
    }

    [Fact]
    public async Task A_feedback_with_no_subject_or_message_or_a_bad_email_is_refused_and_not_stored()
    {
        var p = await C.AddPatientAsync();

        ((int)(await Submit(p, subject: "")).StatusCode).ShouldBe(400);
        ((int)(await Submit(p, message: "")).StatusCode).ShouldBe(400);
        ((int)(await PostAsync("/Feedback/submit-guest-feedback", new { name = "V", email = "not-an-email", type = 1, subject = "s", message = "m" })).StatusCode).ShouldBe(400);

        await using var shared = Fx.Harness.NewSharedDb();
        (await shared.Feedbacks.AnyAsync(f => f.CenterId == C.Id)).ShouldBeFalse();
    }

    [Fact]
    public async Task The_super_admin_notifications_can_be_read_one_by_one_or_all_at_once()
    {
        var super = await SuperAdminLoginAsync();
        var p = await C.AddPatientAsync();
        await Submit(p, "one");
        await Submit(p, "two");

        (await OkJsonAsync(await GetAsync("/Feedback/superAdmin-unread-notifications-count", super))).GetProperty("unreadCount").GetInt32().ShouldBe(2);
        var list = await OkJsonAsync(await GetAsync("/Feedback/superAdmin-get-notifications?PageNumber=1&PageSize=10", super));
        var id = list.GetProperty("items")[0].GetProperty("notificationId").GetInt32();

        await Ok(await SendAsync(HttpMethod.Put, $"/Feedback/superAdmin-read-notification/{id}", super));
        (await OkJsonAsync(await GetAsync("/Feedback/superAdmin-unread-notifications-count", super))).GetProperty("unreadCount").GetInt32().ShouldBe(1);

        await Ok(await SendAsync(HttpMethod.Put, "/Feedback/superAdmin-read-all-notifications", super));
        (await OkJsonAsync(await GetAsync("/Feedback/superAdmin-unread-notifications-count", super))).GetProperty("unreadCount").GetInt32().ShouldBe(0);

        ((int)(await SendAsync(HttpMethod.Put, "/Feedback/superAdmin-read-notification/99999999", super)).StatusCode).ShouldBe(400);
    }

    [Fact]
    public async Task Replying_to_or_updating_a_feedback_that_does_not_exist_is_a_400()
    {
        var super = await SuperAdminLoginAsync();

        ((int)(await SendAsync(HttpMethod.Patch, "/Feedback/superAdmin-update-feedback-status/99999999", super, new { status = 2 })).StatusCode).ShouldBe(400);
        ((int)(await PostAsync("/Feedback/superAdmin-reply-feedback/99999999", new { reply = "x", status = 3 }, super)).StatusCode).ShouldBe(400);
    }

    [Fact]
    public async Task Feedback_inbox_belongs_to_the_super_admin_only()
    {
        var p = await C.AddPatientAsync();
        await Submit(p);

        foreach (var role in new[] { "Admin", "Doctor", "Receptionist", "Patient" })
        {
            (await GetAsync("/Feedback/superAdmin-get-feedbacks?PageNumber=1&PageSize=10", Token(role, C.Id, 1))).StatusCode.ShouldBe(HttpStatusCode.Forbidden, role);
            (await GetAsync("/Feedback/superAdmin-unread-notifications-count", Token(role, C.Id, 1))).StatusCode.ShouldBe(HttpStatusCode.Forbidden, role);
            (await PostAsync("/Feedback/superAdmin-reply-feedback/1", new { reply = "x", status = 3 }, Token(role, C.Id, 1))).StatusCode.ShouldBe(HttpStatusCode.Forbidden, role);
        }
        (await PostAsync($"/Feedback/submit-feedback/{C.Id}", new { type = 1, subject = "s", message = "m" })).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await GetAsync("/Feedback/superAdmin-get-feedbacks?PageNumber=1&PageSize=10")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ---------- medication reminders ----------

    private Task<HttpResponseMessage> AddReminder(PatientInfo p, string name = "Panadol", bool daily = true, int days = 5, int selectedDays = 127, int? sub = null) =>
        PostAsync($"/MedicationReminder/patient-add-medication-reminder/{C.Id}{(sub != null ? $"?subPatientId={sub}" : "")}",
            new { medicationName = name, reminderTime = "08:00:00", isDaily = daily, selectedDays, durationInDays = days, notes = "after food" }, PatientToken(p));

    private async Task<JsonElement> Reminders(PatientInfo p, int? sub = null) =>
        await OkJsonAsync(await GetAsync($"/MedicationReminder/get-medications-reminders/{C.Id}?PageNumber=1&PageSize=10{(sub != null ? $"&subPatientId={sub}" : "")}", PatientToken(p)));

    [Fact]
    public async Task A_reminder_is_added_listed_changed_and_deleted_by_its_patient()
    {
        var p = await C.AddPatientAsync();

        var added = await OkJsonAsync(await AddReminder(p, days: 5));
        var id = added.GetProperty("id").GetInt32();
        added.GetProperty("isActive").GetBoolean().ShouldBeTrue();
        added.GetProperty("startDate").GetString().ShouldBe(ClinicClock.Today.ToString("yyyy-MM-dd"));
        added.GetProperty("endDate").GetString().ShouldBe(ClinicClock.Today.AddDays(4).ToString("yyyy-MM-dd"));      // 5 days including today

        (await Reminders(p)).GetProperty("totalCount").GetInt32().ShouldBe(1);

        await Ok(await SendAsync(HttpMethod.Put, $"/MedicationReminder/update-medication-reminder/{C.Id}?reminderId={id}", PatientToken(p), new { medicationName = "Brufen", durationInDays = 10 }));
        var changed = await Reminders(p);
        JsonContains(changed, "Brufen").ShouldBeTrue(changed.ToString());
        JsonContains(changed, ClinicClock.Today.AddDays(9).ToString("yyyy-MM-dd")).ShouldBeTrue(changed.ToString());

        await Ok(await SendAsync(HttpMethod.Delete, $"/MedicationReminder/delete-medication-reminder/{C.Id}?reminderId={id}", PatientToken(p)));
        (await Reminders(p)).GetProperty("totalCount").GetInt32().ShouldBe(0);
        ((int)(await SendAsync(HttpMethod.Delete, $"/MedicationReminder/delete-medication-reminder/{C.Id}?reminderId={id}", PatientToken(p))).StatusCode).ShouldBe(400);
    }

    [Fact]
    public async Task A_weekly_reminder_keeps_the_chosen_days_and_a_daily_one_means_every_day()
    {
        var p = await C.AddPatientAsync();

        var weekly = await OkJsonAsync(await AddReminder(p, "Weekly", daily: false, selectedDays: 2 | 16));   // Monday + Thursday
        var daily = await OkJsonAsync(await AddReminder(p, "Daily", daily: true));

        weekly.GetProperty("days").ToString().ShouldBeOneOf("18", "Monday, Thursday");
        daily.GetProperty("days").ToString().ShouldBeOneOf("127", "All");
    }

    [Fact]
    public async Task Reminders_belong_to_one_patient_and_his_sub_patients_only()
    {
        var parent = await C.AddPatientAsync();
        var sub = await C.AddSubPatientAsync(parent);
        var stranger = await C.AddPatientAsync();
        var strangersChild = await C.AddSubPatientAsync(stranger);

        var mine = (await OkJsonAsync(await AddReminder(parent, "Mine"))).GetProperty("id").GetInt32();
        var childs = (await OkJsonAsync(await AddReminder(parent, "For the child", sub: sub.PatientId))).GetProperty("id").GetInt32();

        // each list shows only its own
        var own = await Reminders(parent);
        own.GetProperty("totalCount").GetInt32().ShouldBe(1);
        JsonContains(own, "Mine").ShouldBeTrue();
        var kids = await Reminders(parent, sub.PatientId);
        kids.GetProperty("totalCount").GetInt32().ShouldBe(1);
        JsonContains(kids, "For the child").ShouldBeTrue();

        // a stranger sees nothing of it and cannot change or delete it
        (await Reminders(stranger)).GetProperty("totalCount").GetInt32().ShouldBe(0);
        ((int)(await SendAsync(HttpMethod.Put, $"/MedicationReminder/update-medication-reminder/{C.Id}?reminderId={mine}", PatientToken(stranger), new { medicationName = "Hacked" })).StatusCode).ShouldBe(400);
        ((int)(await SendAsync(HttpMethod.Delete, $"/MedicationReminder/delete-medication-reminder/{C.Id}?reminderId={mine}", PatientToken(stranger))).StatusCode).ShouldBe(400);

        // and nobody acts on somebody else's child
        ((int)(await AddReminder(parent, "x", sub: strangersChild.PatientId)).StatusCode).ShouldBe(400);
        ((int)(await GetAsync($"/MedicationReminder/get-medications-reminders/{C.Id}?PageNumber=1&PageSize=10&subPatientId={strangersChild.PatientId}", PatientToken(parent))).StatusCode).ShouldBe(400);

        await using var db = Db();
        (await db.MedicationReminders.CountAsync()).ShouldBe(2);
        (await db.MedicationReminders.SingleAsync(r => r.Id == mine)).MedicationName.ShouldBe("Mine");
        childs.ShouldBeGreaterThan(0);
    }

    [Theory]
    [InlineData("", 5)]
    [InlineData("Panadol", 0)]
    [InlineData("Panadol", -3)]
    public async Task A_reminder_with_no_name_or_no_duration_is_refused(string name, int days)
    {
        var p = await C.AddPatientAsync();

        ((int)(await AddReminder(p, name, days: days)).StatusCode).ShouldBe(400);

        await using var db = Db();
        (await db.MedicationReminders.AnyAsync()).ShouldBeFalse();
    }

    [Fact]
    public async Task Reminder_doors_are_for_patients_only()
    {
        foreach (var role in new[] { "Doctor", "Receptionist", "Admin", "LabTechnician" })
        {
            (await GetAsync($"/MedicationReminder/get-medications-reminders/{C.Id}?PageNumber=1&PageSize=10", Token(role, C.Id, 1))).StatusCode.ShouldBe(HttpStatusCode.Forbidden, role);
            (await PostAsync($"/MedicationReminder/patient-add-medication-reminder/{C.Id}", new { medicationName = "x", reminderTime = "08:00:00", isDaily = true, durationInDays = 1 }, Token(role, C.Id, 1))).StatusCode.ShouldBe(HttpStatusCode.Forbidden, role);
        }
        (await GetAsync($"/MedicationReminder/get-medications-reminders/{C.Id}?PageNumber=1&PageSize=10")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
