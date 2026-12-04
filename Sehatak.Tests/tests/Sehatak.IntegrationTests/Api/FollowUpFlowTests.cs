using System.Net;
using Microsoft.EntityFrameworkCore;
using Sehatak.Application.Common;
using Sehatak.Domain.Entities;
using Sehatak.Domain.Entities.TenantEntities;
using Sehatak.Domain.Enums;
using Sehatak.Domain.Enums.PaymentEnums;
using Sehatak.IntegrationTests.Infrastructure;
using Shouldly;

namespace Sehatak.IntegrationTests.Api;

/// <summary>
/// E2E batch 5 (part 2): follow-up visits over real HTTP.
/// the doctor (or receptionist) grants a follow-up -> the patient books it within the allowed date ->
/// it is billed at the follow-up price -> what happens when someone cancels.
/// </summary>
[Collection(SqlServerCollection.Name)]
public class FollowUpFlowTests(SqlServerFixture fx) : FlowTestBase(fx)
{
    private int _receptionistId;
    private string RecToken => ReceptionistToken(_receptionistId);
    private string PatientToken(PatientInfo p) => Token("Patient", C.Id, p.UserId);
    private string Later(int days) => Date.AddDays(days).ToString("yyyy-MM-dd");

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _receptionistId = await C.AddReceptionistAsync();
        await AddVisitPriceAsync();                                                // visit = 50
        await using var db = Db();
        db.ServicePrices.Add(new ServicePrice { ServiceName = "Follow-up", Price = 20m, Type = ServiceType.FollowUp });
        await db.SaveChangesAsync();
    }

    private static async Task Ok(HttpResponseMessage r) => r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
    private static void Rejected(HttpResponseMessage r) => ((int)r.StatusCode).ShouldBeInRange(400, 403);

    private async Task<(PatientInfo P, int Original)> FinishedVisitAsync(AppointmentStatus s = AppointmentStatus.Completed, TimeOnly? slot = null)
    {
        var p = await C.AddPatientAsync();
        return (p, await C.AddAppointmentAsync(Doc.DoctorId, p.PatientId, Date, slot ?? S0900, s));
    }

    private Task<HttpResponseMessage> DoctorAdd(PatientInfo p, int original, string? allow, string? token = null) =>
        PostAsync($"/FollowUp/doctor-add-followup/{C.Id}", new { originalAppointmentId = original, patientId = p.PatientId, allowFollowUpDate = allow }, token ?? DoctorToken);

    private Task<HttpResponseMessage> RecAdd(PatientInfo p, int original, string? allow, int? doctorId = null, string? token = null) =>
        PostAsync($"/FollowUp/receptionist-add-followup/{C.Id}",
            new { originalAppointmentId = original, patientId = p.PatientId, doctorId = doctorId ?? Doc.DoctorId, allowFollowUpDate = allow }, token ?? RecToken);

    private async Task<int> FollowUpIdAsync(int original)
    {
        await using var db = Db();
        return await db.FollowUps.Where(f => f.OriginalAppointmentId == original).Select(f => f.Id).SingleAsync();
    }

    private Task<HttpResponseMessage> BookFollowUp(PatientInfo p, int followUpId, string slot, string date, string? token = null) =>
        PostAsync($"/Appointment/patient-book/{C.Id}/{Doc.DoctorId}", new { timeSlot = slot, dateOnly = date, followUpId }, token ?? PatientToken(p));

    // ---------- the journey ----------

    [Fact]
    public async Task Grant_book_visit_and_pay_the_follow_up_price()
    {
        var (p, original) = await FinishedVisitAsync();

        await Ok(await DoctorAdd(p, original, Later(14)));
        var followUpId = await FollowUpIdAsync(original);

        await using (var db0 = Db())
            (await db0.Notifications.AnyAsync(n => n.UserId == p.UserId && n.Type == NotificationType.Appointment)).ShouldBeTrue();

        var list = await OkJsonAsync(await GetAsync($"/FollowUp/patient-get-followups/{C.Id}?PageNumber=1&PageSize=10", PatientToken(p)));
        list.GetProperty("items").GetArrayLength().ShouldBe(1);
        list.GetProperty("items")[0].GetProperty("id").GetInt32().ShouldBe(followUpId);

        var res = await OkJsonAsync(await BookFollowUp(p, followUpId, "09:30:00", Later(7)));
        res.GetProperty("success").GetBoolean().ShouldBeTrue(res.ToString());

        int newAppt;
        await using (var db1 = Db())
        {
            var f = await db1.FollowUps.SingleAsync(x => x.Id == followUpId);
            f.Status.ShouldBe(FollowUpStatus.Booked);
            f.ScheduledAppointmentId.ShouldNotBeNull();
            newAppt = f.ScheduledAppointmentId!.Value;
            (await db1.Appointments.SingleAsync(a => a.Id == newAppt)).IsFollowUp.ShouldBeTrue();
        }

        var dash = await OkJsonAsync(await GetAsync(
            $"/AppointmentDashboard/patient-appointment-dashboard/{C.Id}?date={Later(7)}&PageNumber=1&PageSize=10&status=Confirmed", PatientToken(p)));
        dash.GetProperty("items")[0].GetProperty("isFollowUp").GetBoolean().ShouldBeTrue();

        // the doctor writes the record: the bill uses the follow-up price, not the visit price
        await Ok(await PostAsync($"/MedicalRecord/doctor-add-medicalrecord/{C.Id}",
            new { patientId = p.PatientId, appointmentId = newAppt, diagnosis = "better", prescription = "r", notes = "n" }, DoctorToken));
        await using var db2 = Db();
        (await db2.Payments.SingleAsync(x => x.AppointmentId == newAppt)).Amount.ShouldBe(20m);
    }

    [Fact]
    public async Task The_receptionist_can_grant_a_follow_up_for_any_doctor_and_sees_the_pending_list()
    {
        var (p, original) = await FinishedVisitAsync();

        await Ok(await RecAdd(p, original, Later(10)));

        await using var db = Db();
        var f = await db.FollowUps.SingleAsync(x => x.OriginalAppointmentId == original);
        f.Status.ShouldBe(FollowUpStatus.Pending);
        f.DoctorId.ShouldBe(Doc.DoctorId);

        var rec = await OkJsonAsync(await GetAsync($"/FollowUp/receptionist-get-followups/{C.Id}?PageNumber=1&PageSize=10", RecToken));
        rec.ToString().ShouldContain($"\"followUpId\":{f.Id}");
        var doctor = await OkJsonAsync(await GetAsync($"/FollowUp/doctor-get-followups/{C.Id}?PageNumber=1&PageSize=10", DoctorToken));
        doctor.ToString().ShouldContain($"\"followUpId\":{f.Id}");
    }

    // ---------- booking rules ----------

    [Fact]
    public async Task A_follow_up_cannot_be_booked_after_its_date_or_by_someone_else_or_twice()
    {
        var (p, original) = await FinishedVisitAsync();
        var stranger = await C.AddPatientAsync();
        await Ok(await DoctorAdd(p, original, Later(7)));
        var followUpId = await FollowUpIdAsync(original);

        Rejected(await BookFollowUp(p, followUpId, "09:30:00", Later(14)));                      // after the allowed date
        Rejected(await BookFollowUp(stranger, followUpId, "09:30:00", Later(7)));                 // not theirs
        Rejected(await BookFollowUp(p, 999999, "09:30:00", Later(7)));
        await using (var db0 = Db())
            (await db0.Appointments.CountAsync(a => a.IsFollowUp)).ShouldBe(0);

        await Ok(await BookFollowUp(p, followUpId, "09:30:00", Later(7)));
        Rejected(await BookFollowUp(p, followUpId, "10:00:00", Later(7)));                       // already booked

        await using var db = Db();
        (await db.Appointments.CountAsync(a => a.IsFollowUp && a.appointmentStatus == AppointmentStatus.Confirmed)).ShouldBe(1);
    }

    // ---------- cancelling ----------

    [Fact]
    public async Task A_patient_who_cancels_the_follow_up_visit_loses_the_follow_up()
    {
        var (p, original) = await FinishedVisitAsync();
        await Ok(await DoctorAdd(p, original, Later(14)));
        var followUpId = await FollowUpIdAsync(original);
        await Ok(await BookFollowUp(p, followUpId, "09:30:00", Later(7)));

        await Ok(await PostAsync($"/Appointment/patient-cancel-appointment/{C.Id}/{Doc.DoctorId}",
            new { timeSlot = "09:30:00", date = Later(7) }, PatientToken(p)));

        await using (var db = Db())
            (await db.FollowUps.SingleAsync(f => f.Id == followUpId)).Status.ShouldBe(FollowUpStatus.Cancelled);
        Rejected(await BookFollowUp(p, followUpId, "10:00:00", Later(7)));                       // cannot be booked again
    }

    // ---------- granting rules ----------

    [Fact]
    public async Task A_follow_up_needs_a_real_visit_of_this_doctor_and_no_other_pending_one()
    {
        var (p, original) = await FinishedVisitAsync();
        var (_, cancelledVisit) = await FinishedVisitAsync(AppointmentStatus.Cancelled, S0930);
        var other = await C.AddDoctorAsync();
        var otherToken = Token("Doctor", C.Id, other.UserId);

        Rejected(await DoctorAdd(p, original, Later(7), token: otherToken));                      // not their visit
        Rejected(await DoctorAdd(p, 999999, Later(7)));
        Rejected(await DoctorAdd(p, cancelledVisit, Later(7)));                                   // cancelled visit
        Rejected(await DoctorAdd(await C.AddPatientAsync(), original, Later(7)));                 // visit of another patient
        Rejected(await DoctorAdd(p, original, ClinicClock.Today.AddDays(-2).ToString("yyyy-MM-dd")));

        await Ok(await DoctorAdd(p, original, Later(7)));
        Rejected(await DoctorAdd(p, original, Later(9)));                                         // one pending follow-up per visit
        Rejected(await RecAdd(p, original, Later(9)));

        await using var db = Db();
        (await db.FollowUps.CountAsync(f => f.OriginalAppointmentId == original)).ShouldBe(1);
    }

    [Fact]
    public async Task A_pending_follow_up_can_be_moved_but_a_booked_one_cannot()
    {
        var (p, original) = await FinishedVisitAsync();
        await Ok(await DoctorAdd(p, original, Later(7)));
        var followUpId = await FollowUpIdAsync(original);

        await Ok(await PostAsync($"/FollowUp/doctor-update-followup/{C.Id}",
            new { followUpId, patientId = p.PatientId, allowFollowUpDate = Later(21) }, DoctorToken));
        await Ok(await PostAsync($"/FollowUp/receptionist-update-followup/{C.Id}",
            new { followUpId, patientId = p.PatientId, allowFollowUpDate = Later(28) }, RecToken));
        Rejected(await PostAsync($"/FollowUp/doctor-update-followup/{C.Id}",
            new { followUpId, patientId = p.PatientId, allowFollowUpDate = ClinicClock.Today.AddDays(-1).ToString("yyyy-MM-dd") }, DoctorToken));
        await using (var db0 = Db())
            (await db0.FollowUps.SingleAsync(f => f.Id == followUpId)).AllowFollowUpDate.ShouldBe(Date.AddDays(28));

        await Ok(await BookFollowUp(p, followUpId, "09:30:00", Later(7)));
        Rejected(await PostAsync($"/FollowUp/doctor-update-followup/{C.Id}",
            new { followUpId, patientId = p.PatientId, allowFollowUpDate = Later(40) }, DoctorToken));
        Rejected(await PostAsync($"/FollowUp/receptionist-update-followup/{C.Id}",
            new { followUpId, patientId = p.PatientId, allowFollowUpDate = Later(40) }, RecToken));

        await using var db = Db();
        (await db.FollowUps.SingleAsync(f => f.Id == followUpId)).AllowFollowUpDate.ShouldBe(Date.AddDays(28));
    }

    // ---------- families and privacy ----------

    [Fact]
    public async Task A_parent_sees_the_childs_follow_ups_and_a_stranger_sees_none()
    {
        var parent = await C.AddPatientAsync();
        var child = await C.AddSubPatientAsync(parent);
        var stranger = await C.AddPatientAsync();
        var original = await C.AddAppointmentAsync(Doc.DoctorId, child.PatientId, Date, S0900, AppointmentStatus.Completed);
        await Ok(await DoctorAdd(child, original, Later(14)));

        var childList = await OkJsonAsync(await GetAsync(
            $"/FollowUp/patient-get-followups/{C.Id}?PageNumber=1&PageSize=10&subPatientId={child.PatientId}", PatientToken(parent)));
        childList.GetProperty("items").GetArrayLength().ShouldBe(1);

        var own = await OkJsonAsync(await GetAsync($"/FollowUp/patient-get-followups/{C.Id}?PageNumber=1&PageSize=10", PatientToken(parent)));
        own.GetProperty("items").GetArrayLength().ShouldBe(0);

        var theirs = await OkJsonAsync(await GetAsync($"/FollowUp/patient-get-followups/{C.Id}?PageNumber=1&PageSize=10", PatientToken(stranger)));
        theirs.GetProperty("items").GetArrayLength().ShouldBe(0);
        Rejected(await GetAsync($"/FollowUp/patient-get-followups/{C.Id}?PageNumber=1&PageSize=10&subPatientId={child.PatientId}", PatientToken(stranger)));
    }

    // ---------- roles ----------

    [Fact]
    public async Task Each_follow_up_step_belongs_to_one_role()
    {
        var (p, original) = await FinishedVisitAsync();

        (await DoctorAdd(p, original, Later(7), token: PatientToken(p))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await DoctorAdd(p, original, Later(7), token: RecToken)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await RecAdd(p, original, Later(7), token: DoctorToken)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await RecAdd(p, original, Later(7), token: PatientToken(p))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await GetAsync($"/FollowUp/patient-get-followups/{C.Id}?PageNumber=1&PageSize=10", DoctorToken)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await GetAsync($"/FollowUp/doctor-get-followups/{C.Id}?PageNumber=1&PageSize=10", PatientToken(p))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await GetAsync($"/FollowUp/receptionist-get-followups/{C.Id}?PageNumber=1&PageSize=10")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        await using var db = Db();
        (await db.FollowUps.CountAsync()).ShouldBe(0);
    }
}
