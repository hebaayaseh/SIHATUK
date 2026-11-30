using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Sehatak.Application.Common;
using Sehatak.Domain.Enums;
using Sehatak.Domain.Enums.SharedEnums;
using Sehatak.IntegrationTests.Infrastructure;
using Shouldly;

namespace Sehatak.IntegrationTests.Api;

/// <summary>
/// Audit trail and failed-login history (admin and super admin views), the lock-out after repeated wrong passwords,
/// the public doctor search of a center and the admin's view of a center's patients by appointment status.
/// </summary>
[Collection(SqlServerCollection.Name)]
public class AuditAndLookupFlowTests(SqlServerFixture fx) : OnboardingFlowBase(fx)
{
    private string Paged => "PageNumber=1&PageSize=50";

    private Task<HttpResponseMessage> StaffLogin(string email, string password) =>
        PostAsync($"/Auth/staff-login/{C.Id}", new { Email = email, Password = password });

    private async Task<JsonElement> ListAsync(string url, string token) => await OkJsonAsync(await GetAsync(url, token));

    // ---------- audit log ----------

    [Fact]
    public async Task An_admin_action_is_written_to_the_audit_log_with_who_did_it_and_it_can_be_filtered_by_entity()
    {
        (await PostAsync($"/Shift/admin-add-shif-schedule/{C.Id}", new { shiftName = 1, startTime = "08:00:00", endTime = "16:00:00" }, AdminToken))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        var logs = await ListAsync($"/AuditLog/admin-get-audit-logs/{C.Id}?EntityType=ShiftSchedule&{Paged}", AdminToken);
        logs.GetProperty("totalCount").GetInt32().ShouldBe(1, logs.ToString());
        var row = logs.GetProperty("items")[0];
        row.GetProperty("action").GetString().ShouldBe("AddShiftSchedule");
        row.GetProperty("entityName").GetString().ShouldBe("ShiftSchedule");
        row.GetProperty("userId").GetInt32().ShouldBe(C.AdminUserId);

        (await ListAsync($"/AuditLog/admin-get-audit-logs/{C.Id}?EntityType=NoSuchEntity&{Paged}", AdminToken))
            .GetProperty("totalCount").GetInt32().ShouldBe(0);
        (await ListAsync($"/AuditLog/admin-get-audit-logs/{C.Id}?{Paged}", AdminToken))
            .GetProperty("totalCount").GetInt32().ShouldBeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task The_audit_log_and_the_login_history_are_for_admins_and_the_super_admin_only()
    {
        var rec = ReceptionistToken(await C.AddReceptionistAsync());
        var super = await SuperAdminLoginAsync();
        var p = await RegisterVerifyLoginAsync();

        foreach (var url in new[]
        {
            $"/AuditLog/admin-get-audit-logs/{C.Id}", $"/AuditLog/admin-get-failed-login-attempts/{C.Id}",
            $"/AuditLog/admin-get-failed-staff-login-attempts/{C.Id}"
        })
        {
            (await GetAsync(url)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await GetAsync(url, rec)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await GetAsync(url, p.Token)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await GetAsync(url, AdminToken)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        (await GetAsync("/AuditLog/superAdmin-get-failed-login-attempts", AdminToken)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await GetAsync("/AuditLog/superAdmin-get-failed-login-attempts")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await GetAsync("/AuditLog/superAdmin-get-failed-login-attempts", super)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    // ---------- failed logins and lock-out ----------

    [Fact]
    public async Task Wrong_passwords_are_recorded_per_role_and_a_good_login_is_not_listed()
    {
        var (_, staffEmail) = await AddLoginUserAsync(userRole.Receptionist);
        var patient = await RegisterVerifyLoginAsync();

        for (var i = 0; i < 2; i++) (await StaffLogin(staffEmail, "Wrong!Pass9")).StatusCode.ShouldNotBe(HttpStatusCode.OK);
        (await PostAsync($"/Auth/patient-login-patient/{C.Id}", new { email = patient.Email, password = "Wrong!Pass9" })).StatusCode.ShouldNotBe(HttpStatusCode.OK);
        (await StaffLogin(staffEmail, Pwd)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var all = await ListAsync($"/AuditLog/admin-get-failed-login-attempts/{C.Id}?{Paged}", AdminToken);
        all.GetProperty("totalCount").GetInt32().ShouldBe(3, all.ToString());

        var staffOnly = await ListAsync($"/AuditLog/admin-get-failed-staff-login-attempts/{C.Id}?{Paged}", AdminToken);
        staffOnly.GetProperty("totalCount").GetInt32().ShouldBe(2, staffOnly.ToString());
        JsonContains(staffOnly, staffEmail).ShouldBeTrue(staffOnly.ToString());
        JsonContains(staffOnly, patient.Email).ShouldBeFalse(staffOnly.ToString());

        // the super admin sees the same rows, narrowed to one center
        var super = await SuperAdminLoginAsync();
        var seen = await ListAsync($"/AuditLog/superAdmin-get-failed-login-attempts?centerId={C.Id}&{Paged}", super);
        seen.GetProperty("totalCount").GetInt32().ShouldBe(3, seen.ToString());
        JsonContains(seen, patient.Email).ShouldBeTrue(seen.ToString());
    }

    [Fact]
    public async Task Five_wrong_passwords_lock_the_account_even_for_the_right_password_and_an_unknown_email_is_recorded_too()
    {
        var (_, email) = await AddLoginUserAsync(userRole.Receptionist);
        for (var i = 0; i < 5; i++) (await StaffLogin(email, "Wrong!Pass9")).StatusCode.ShouldNotBe(HttpStatusCode.OK);

        var locked = await StaffLogin(email, Pwd);
        locked.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await locked.Content.ReadAsStringAsync());

        // another account is not affected
        var (_, other) = await AddLoginUserAsync(userRole.Receptionist);
        (await StaffLogin(other, Pwd)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var ghost = $"ghost.{Guid.NewGuid():N}@test.local";
        (await StaffLogin(ghost, Pwd)).StatusCode.ShouldNotBe(HttpStatusCode.OK);
        var list = await ListAsync($"/AuditLog/admin-get-failed-staff-login-attempts/{C.Id}?{Paged}", AdminToken);
        JsonContains(list, ghost).ShouldBeTrue(list.ToString());
        list.GetProperty("totalCount").GetInt32().ShouldBe(6, list.ToString());   // 5 + the unknown e-mail; the blocked attempt is not recorded
    }

    private async Task SetCenterStatusAsync(CenterStatus status)
    {
        await using var shared = Fx.Harness.NewSharedDb();
        (await shared.MedicalCenters.SingleAsync(c => c.Id == C.Id)).CenterStatus = status;
        await shared.SaveChangesAsync();
    }

    // The controller class name is part of this route, so it is read from the running app instead of being typed here.
    private string SearchUrl(int centerId)
    {
        var raw = Api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(e => e.RoutePattern.RawText!).First(t => t.EndsWith("/search-doctor/{centerId}"));
        return "/" + raw.TrimStart('/').Replace("{centerId}", centerId.ToString());
    }

    // ---------- public doctor search ----------

    private async Task<(int DoctorId, string First)> SecondDoctorAsync(string specialization)
    {
        var d = await C.AddDoctorAsync();
        await using var db = Db();
        var doctor = await db.Doctors.Include(x => x.user).SingleAsync(x => x.Id == d.DoctorId);
        doctor.Specialization = specialization;
        doctor.user.firstName = $"Zuhair{Guid.NewGuid():N}"[..14];
        await db.SaveChangesAsync();
        return (d.DoctorId, doctor.user.firstName);
    }

    [Fact]
    public async Task Anyone_can_search_the_doctors_of_a_center_by_name_and_specialization_and_see_the_active_schedule()
    {
        var (second, first) = await SecondDoctorAsync("Dermatology");
        await C.AddScheduleAsync(second, DayOfWeek.Monday, new TimeOnly(9, 0), new TimeOnly(13, 0));
        await C.AddScheduleAsync(second, DayOfWeek.Tuesday, new TimeOnly(9, 0), new TimeOnly(13, 0), isActive: false);
        var url = SearchUrl(C.Id);

        var all = await ListAsync($"{url}?PageNumber=1&PageSize=50", token: null!);
        all.GetProperty("totalCount").GetInt32().ShouldBe(2, all.ToString());   // the base doctor and the new one

        var byName = await ListAsync($"{url}?doctorName={first.ToLower()}&PageNumber=1&PageSize=10", null!);
        byName.GetProperty("totalCount").GetInt32().ShouldBe(1, byName.ToString());
        var item = byName.GetProperty("items")[0];
        item.GetProperty("specialization").GetString().ShouldBe("Dermatology");
        item.GetProperty("doctorSchedule").GetArrayLength().ShouldBe(1);   // the inactive day is hidden

        (await ListAsync($"{url}?Specialization=dermat&PageNumber=1&PageSize=10", null!)).GetProperty("totalCount").GetInt32().ShouldBe(1);
        (await ListAsync($"{url}?doctorName=nobodyhasthisname&PageNumber=1&PageSize=10", null!)).GetProperty("totalCount").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task Doctor_search_hides_switched_off_doctors_filters_by_department_and_refuses_an_unavailable_center()
    {
        var (second, first) = await SecondDoctorAsync("Cardiology");
        var url = SearchUrl(C.Id);

        await using (var db = Db())
        {
            (await db.Doctors.Include(d => d.user).SingleAsync(d => d.Id == second)).user.isActive = false;
            await db.SaveChangesAsync();
        }
        (await ListAsync($"{url}?doctorName={first}&PageNumber=1&PageSize=10", null!)).GetProperty("totalCount").GetInt32().ShouldBe(0);

        (await ListAsync($"{url}?departmentId={C.DepartmentId}&PageNumber=1&PageSize=10", null!)).GetProperty("totalCount").GetInt32().ShouldBe(1);
        (await ListAsync($"{url}?departmentId=99999&PageNumber=1&PageSize=10", null!)).GetProperty("totalCount").GetInt32().ShouldBe(0);

        await SetCenterStatusAsync(CenterStatus.Suspended);
        (await GetAsync($"{url}?PageNumber=1&PageSize=10")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await GetAsync($"{SearchUrl(99999999)}?PageNumber=1&PageSize=10")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    // ---------- the admin's patients-by-status view ----------

    [Fact]
    public async Task The_admin_lists_the_patients_who_have_appointments_in_a_status_and_opens_one_patient()
    {
        var a = await C.AddPatientAsync();
        var b = await C.AddPatientAsync();
        var child = await C.AddSubPatientAsync(a);
        var date = ClinicClock.Today.AddDays(3);
        await C.AddAppointmentAsync(Doc.DoctorId, a.PatientId, date, new TimeOnly(9, 0), AppointmentStatus.Completed);
        await C.AddAppointmentAsync(Doc.DoctorId, a.PatientId, date.AddDays(1), new TimeOnly(9, 0), AppointmentStatus.Pending);
        await C.AddAppointmentAsync(Doc.DoctorId, child.PatientId, date, new TimeOnly(9, 30), AppointmentStatus.Completed);
        await C.AddAppointmentAsync(Doc.DoctorId, b.PatientId, date, new TimeOnly(10, 0), AppointmentStatus.Pending);

        var done = await ListAsync($"/GetPatientCenter/admin-get-patients-from-center/{C.Id}?status={(int)AppointmentStatus.Completed}&{Paged}", AdminToken);
        done.GetProperty("totalCount").GetInt32().ShouldBe(2, done.ToString());   // the parent and his child, not b
        done.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetInt32()).ShouldBe(new[] { a.PatientId, child.PatientId }, ignoreOrder: true);

        var pending = await ListAsync($"/GetPatientCenter/admin-get-patients-from-center/{C.Id}?status={(int)AppointmentStatus.Pending}&{Paged}", AdminToken);
        pending.GetProperty("totalCount").GetInt32().ShouldBe(2, pending.ToString());   // a and b

        var one = await ListAsync($"/GetPatientCenter/admin-get-patient-from-center/{C.Id}?patientId={a.PatientId}&status={(int)AppointmentStatus.Completed}", AdminToken);
        one.GetProperty("id").GetInt32().ShouldBe(a.PatientId);
        one.GetProperty("appointments").GetArrayLength().ShouldBe(1);     // only the completed one, not the pending one
        one.GetProperty("appointments")[0].GetProperty("timeSlot").GetString().ShouldStartWith("09:00");

        (await ListAsync($"/GetPatientCenter/admin-get-patients-from-center/{C.Id}?status={(int)AppointmentStatus.NoShow}&{Paged}", AdminToken))
            .GetProperty("totalCount").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task The_patients_view_refuses_unknown_patients_bad_statuses_and_other_roles()
    {
        var a = await C.AddPatientAsync();
        var one = $"/GetPatientCenter/admin-get-patient-from-center/{C.Id}";
        var many = $"/GetPatientCenter/admin-get-patients-from-center/{C.Id}";

        (await GetAsync($"{one}?patientId=99999999&status=1", AdminToken)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await GetAsync($"{one}?patientId={a.PatientId}&status=0", AdminToken)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await GetAsync($"{one}?patientId=0&status=1", AdminToken)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        (await GetAsync($"{many}?status=1")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await GetAsync($"{many}?status=1", ReceptionistToken(await C.AddReceptionistAsync()))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await GetAsync($"{one}?patientId={a.PatientId}&status=1", DoctorToken)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
