using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sehatak.Application.Common;
using Sehatak.Domain.Enums;
using Sehatak.IntegrationTests.Infrastructure;
using Shouldly;

namespace Sehatak.IntegrationTests.Api;

/// <summary>
/// E2E batch 9b: the shift week of the non-appointment staff (general doctor, nurse, lab technician):
/// the owner defines shifts and assigns people, the staff check in and out, and the receptionist registers
/// emergency cases against the general doctor who is on duty.
/// </summary>
[Collection(SqlServerCollection.Name)]
public class ShiftsAttendanceEmergencyFlowTests(SqlServerFixture fx) : FlowTestBase(fx)
{
    private static DateOnly Today => ClinicClock.Today;
    private string TodayStr => Today.ToString("yyyy-MM-dd");
    private int _receptionist;
    private string RecToken => ReceptionistToken(_receptionist);

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _receptionist = await C.AddReceptionistAsync();
    }

    private static async Task Ok(HttpResponseMessage r) => r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());

    // shift "A" is open the whole day, so a check-in is always "inside" it (and always late, since it started at 00:00)
    private async Task AddShiftAAsync() =>
        await Ok(await PostAsync($"/Shift/admin-add-shif-schedule/{C.Id}", new { shiftName = 1, startTime = "00:00:00", endTime = "23:59:00" }, AdminToken));

    private async Task AssignAsync(int userId, int shift = 1, DateOnly? date = null) =>
        await Ok(await PostAsync($"/Shift/admin-add-staff-shift/{C.Id}", new { userId, shiftName = shift, shiftDate = (date ?? Today).ToString("yyyy-MM-dd") }, AdminToken));

    private string StaffToken(string role, int userId) => Token(role, C.Id, userId);

    private async Task<int> StaffOnShiftTodayAsync(userRole role)
    {
        var (id, _) = await AddLoginUserAsync(role);
        await AssignAsync(id);
        return id;
    }

    private Task<HttpResponseMessage> CheckIn(string token, DateOnly? date = null) =>
        PostAsync($"/StaffAttendance/StaffShift-chickin-time/{C.Id}", new { attendanceDate = (date ?? Today).ToString("yyyy-MM-dd"), checkTime = DateTime.UtcNow }, token);

    private Task<HttpResponseMessage> CheckOut(string token) =>
        PostAsync($"/StaffAttendance/StaffShift-chickout-time/{C.Id}", new { attendanceDate = TodayStr, checkTime = DateTime.UtcNow }, token);

    // ---------- shift definitions and assignments ----------

    [Fact]
    public async Task The_owner_defines_a_shift_assigns_staff_and_the_staff_is_notified()
    {
        await AddShiftAAsync();
        var (nurse, _) = await AddLoginUserAsync(userRole.Nurse);

        // the same shift name twice is refused
        ((int)(await PostAsync($"/Shift/admin-add-shif-schedule/{C.Id}", new { shiftName = 1, startTime = "08:00:00", endTime = "16:00:00" }, AdminToken)).StatusCode).ShouldBe(400);

        var shifts = await OkJsonAsync(await GetAsync($"/Shift/admin-get-shifts/{C.Id}", AdminToken));
        JsonContains(shifts, "00:00").ShouldBeTrue(shifts.ToString());

        await AssignAsync(nurse);

        // the nurse got the shift as a notification
        await using (var db = Db())
            (await db.Notifications.CountAsync(n => n.UserId == nurse && n.Type == NotificationType.Shift)).ShouldBe(1);

        // assigned twice on the same day: refused, still one row
        ((int)(await PostAsync($"/Shift/admin-add-staff-shift/{C.Id}", new { userId = nurse, shiftName = 1, shiftDate = TodayStr }, AdminToken)).StatusCode).ShouldBe(400);
        await using (var db = Db())
            (await db.StaffShifts.CountAsync(s => s.UserId == nurse && s.ShiftDate == Today)).ShouldBe(1);

        // the schedule view of the day lists him
        var day = await OkJsonAsync(await GetAsync($"/Shift/admin-get-staffs-schedule/{C.Id}?shift=1&PageNumber=1&PageSize=10&year={Today.Year}&month={Today.Month}", AdminToken));
        day.GetProperty("totalCount").GetInt32().ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task Only_nurses_lab_technicians_and_general_doctors_get_shifts_and_the_shift_must_exist()
    {
        await AddShiftAAsync();
        var rec = await C.AddReceptionistAsync();
        var (nurse, _) = await AddLoginUserAsync(userRole.Nurse);

        ((int)(await PostAsync($"/Shift/admin-add-staff-shift/{C.Id}", new { userId = rec, shiftName = 1, shiftDate = TodayStr }, AdminToken)).StatusCode).ShouldBe(400);
        ((int)(await PostAsync($"/Shift/admin-add-staff-shift/{C.Id}", new { userId = Doc.UserId, shiftName = 1, shiftDate = TodayStr }, AdminToken)).StatusCode).ShouldBe(400);
        ((int)(await PostAsync($"/Shift/admin-add-staff-shift/{C.Id}", new { userId = 99999999, shiftName = 1, shiftDate = TodayStr }, AdminToken)).StatusCode).ShouldBe(400);
        ((int)(await PostAsync($"/Shift/admin-add-staff-shift/{C.Id}", new { userId = nurse, shiftName = 2, shiftDate = TodayStr }, AdminToken)).StatusCode).ShouldBe(400);   // shift B was never defined
    }

    [Fact]
    public async Task A_shift_definition_can_be_changed_and_an_unused_one_deleted()
    {
        await AddShiftAAsync();
        await Ok(await PostAsync($"/Shift/admin-add-shif-schedule/{C.Id}", new { shiftName = 2, startTime = "16:00:00", endTime = "23:00:00" }, AdminToken));

        int idA, idB;
        await using (var db = Db())
        {
            idA = await db.shiftSchedules.Where(s => (int)s.ShiftName == 1).Select(s => s.Id).SingleAsync();
            idB = await db.shiftSchedules.Where(s => (int)s.ShiftName == 2).Select(s => s.Id).SingleAsync();
        }

        await Ok(await PostAsync($"/Shift/admin-update-shift-schedule/{C.Id}", new { shiftId = idA, startTime = "07:00:00", endTime = "15:00:00" }, AdminToken));
        await using (var db = Db()) (await db.shiftSchedules.SingleAsync(s => s.Id == idA)).StartTime.ShouldBe(new TimeOnly(7, 0));

        // renaming A to B must not create two shifts with the same name
        ((int)(await PostAsync($"/Shift/admin-update-shift-schedule/{C.Id}", new { shiftId = idA, shiftName = 2 }, AdminToken)).StatusCode).ShouldBe(400);

        await Ok(await SendAsync(HttpMethod.Delete, $"/Shift/admin-delete-shift-schedule/{C.Id}/{idB}", AdminToken));
        await using (var db = Db()) (await db.shiftSchedules.AnyAsync(s => s.Id == idB)).ShouldBeFalse();

        ((int)(await SendAsync(HttpMethod.Delete, $"/Shift/admin-delete-shift-schedule/{C.Id}/99999999", AdminToken)).StatusCode).ShouldBe(400);
    }

    [Fact]
    public async Task The_owner_lists_all_staff_who_can_be_scheduled()
    {
        await AddLoginUserAsync(userRole.Nurse);
        await AddLoginUserAsync(userRole.LabTechnician);

        var all = await OkJsonAsync(await GetAsync($"/Shift/admin-get-all-staffs/{C.Id}?PageNumber=1&PageSize=20", AdminToken));

        all.GetProperty("totalCount").GetInt32().ShouldBeGreaterThanOrEqualTo(2);
    }

    // ---------- attendance ----------

    [Fact]
    public async Task A_staff_member_checks_in_and_out_and_the_day_is_recorded_once()
    {
        await AddShiftAAsync();
        var nurse = await StaffOnShiftTodayAsync(userRole.Nurse);
        var token = StaffToken("Nurse", nurse);

        await Ok(await CheckIn(token));
        await using (var db = Db())
        {
            var row = await db.StaffAttendances.SingleAsync(a => a.UserId == nurse && a.AttendanceDate == Today);
            row.CheckInTime.ShouldNotBeNull();
            row.attendanceStatus.ShouldBe(AttendanceStatus.Late);          // the shift started at 00:00
        }

        ((int)(await CheckIn(token)).StatusCode).ShouldBe(400);            // not twice

        await Ok(await CheckOut(token));
        await using (var db = Db())
            (await db.StaffAttendances.SingleAsync(a => a.UserId == nurse && a.AttendanceDate == Today)).CheckOutTime.ShouldNotBeNull();

        ((int)(await CheckOut(token)).StatusCode).ShouldBe(400);           // not twice
    }

    [Fact]
    public async Task Checking_out_without_checking_in_or_without_a_shift_is_refused()
    {
        await AddShiftAAsync();
        var nurse = await StaffOnShiftTodayAsync(userRole.Nurse);
        var (noShift, _) = await AddLoginUserAsync(userRole.LabTechnician);

        ((int)(await CheckOut(StaffToken("Nurse", nurse))).StatusCode).ShouldBe(400);                 // never checked in
        ((int)(await CheckIn(StaffToken("LabTechnician", noShift))).StatusCode).ShouldBe(400);        // no shift today
        ((int)(await CheckOut(StaffToken("LabTechnician", noShift))).StatusCode).ShouldBe(400);
    }

    [Fact]
    public async Task Only_today_and_a_finished_overnight_shift_of_yesterday_are_valid_attendance_dates()
    {
        await AddShiftAAsync();
        var nurse = await StaffOnShiftTodayAsync(userRole.Nurse);

        ((int)(await CheckIn(StaffToken("Nurse", nurse), Today.AddDays(3))).StatusCode).ShouldBe(400);
        ((int)(await CheckIn(StaffToken("Nurse", nurse), Today.AddDays(-5))).StatusCode).ShouldBe(400);
        ((int)(await CheckIn(StaffToken("Nurse", nurse), Today.AddDays(-1))).StatusCode).ShouldBe(400);   // a 00:00-23:59 shift does not cross midnight
    }

    [Fact]
    public async Task The_owner_marks_an_absence_and_the_person_cannot_check_in_afterwards()
    {
        await AddShiftAAsync();
        var lab = await StaffOnShiftTodayAsync(userRole.LabTechnician);

        await Ok(await PostAsync($"/StaffAttendance/admin-absent/{C.Id}", new { userId = lab, attendanceDate = TodayStr }, AdminToken));

        await using (var db = Db())
            (await db.StaffAttendances.SingleAsync(a => a.UserId == lab && a.AttendanceDate == Today)).attendanceStatus.ShouldBe(AttendanceStatus.Absent);

        ((int)(await CheckIn(StaffToken("LabTechnician", lab))).StatusCode).ShouldBe(400);
        ((int)(await PostAsync($"/StaffAttendance/admin-absent/{C.Id}", new { userId = lab, attendanceDate = TodayStr }, AdminToken)).StatusCode).ShouldBe(400);   // marked twice
    }

    [Fact]
    public async Task A_staff_member_can_take_the_day_as_leave()
    {
        await AddShiftAAsync();
        var nurse = await StaffOnShiftTodayAsync(userRole.Nurse);

        var res = await PostAsync($"/StaffAttendance/StaffShift-onleave/{C.Id}", new { attendanceDate = TodayStr }, StaffToken("Nurse", nurse));
        await Ok(res);

        await using var db = Db();
        (await db.StaffAttendances.SingleAsync(a => a.UserId == nurse && a.AttendanceDate == Today)).attendanceStatus.ShouldBe(AttendanceStatus.OnLeave);
    }

    [Fact]
    public async Task Attendance_doors_belong_to_the_right_roles()
    {
        var body = new { attendanceDate = TodayStr, checkTime = DateTime.UtcNow };

        foreach (var role in new[] { "Admin", "Doctor", "Patient" })
        {
            (await PostAsync($"/StaffAttendance/StaffShift-chickin-time/{C.Id}", body, Token(role, C.Id, 1))).StatusCode.ShouldBe(HttpStatusCode.Forbidden, role);
            (await PostAsync($"/StaffAttendance/StaffShift-onleave/{C.Id}", body, Token(role, C.Id, 1))).StatusCode.ShouldBe(HttpStatusCode.Forbidden, role);
        }
        foreach (var role in new[] { "Doctor", "Receptionist", "Nurse", "Patient" })
            (await PostAsync($"/StaffAttendance/admin-absent/{C.Id}", new { userId = 1, attendanceDate = TodayStr }, Token(role, C.Id, 1))).StatusCode.ShouldBe(HttpStatusCode.Forbidden, role);
        foreach (var role in new[] { "Doctor", "Receptionist", "Nurse", "Patient" })
            (await PostAsync($"/Shift/admin-add-shif-schedule/{C.Id}", new { shiftName = 1, startTime = "08:00:00", endTime = "16:00:00" }, Token(role, C.Id, 1))).StatusCode.ShouldBe(HttpStatusCode.Forbidden, role);
        (await GetAsync($"/Shift/admin-get-shifts/{C.Id}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ---------- emergency ----------

    [Fact]
    public async Task An_emergency_case_is_registered_against_the_general_doctor_on_duty_listed_and_corrected()
    {
        await AddShiftAAsync();
        var gd = await StaffOnShiftTodayAsync(userRole.GeneralDoctor);
        await Ok(await CheckIn(StaffToken("GeneralDoctor", gd)));

        // the receptionist sees who is on duty
        var duty = await OkJsonAsync(await GetAsync($"/Emergency/receptionist-get-general-doctor/{C.Id}?PageNumber=1&PageSize=10", RecToken));
        duty.GetProperty("totalCount").GetInt32().ShouldBeGreaterThan(0);

        var add = await PostAsync($"/Emergency/receptionist-add-patient-emergency/{C.Id}", new { patientName = "Ali Hassan", doctorUserId = gd, isInsurance = false, amountPaid = 120m }, RecToken);
        await Ok(add);

        var list = await OkJsonAsync(await GetAsync($"/Emergency/receptionist-get-patient-emergency/{C.Id}?PageNumber=1&PageSize=10", RecToken));
        JsonContains(list, "Ali Hassan").ShouldBeTrue(list.ToString());
        JsonContains(await OkJsonAsync(await GetAsync($"/Emergency/receptionist-get-patient-emergency/{C.Id}?PageNumber=1&PageSize=10", AdminToken)), "Ali Hassan").ShouldBeTrue();

        int id;
        await using (var db = Db())
        {
            var row = await db.EmergencyCases.SingleAsync();
            row.DoctorUserId.ShouldBe(gd);
            row.AmountPaid.ShouldBe(120m);
            id = row.Id;
        }

        // the receptionist corrects the amount and the insurance flag
        await Ok(await PostAsync($"/Emergency/receptionist-update-patient-emergency/{C.Id}", new { emergencyId = id, amountPaid = 0m, isInsurance = true }, RecToken));
        await using (var db = Db())
        {
            var row = await db.EmergencyCases.SingleAsync(e => e.Id == id);
            row.AmountPaid.ShouldBe(0m);
            row.IsInsurance.ShouldBeTrue();
            row.PatientName.ShouldBe("Ali Hassan");          // untouched fields stay
        }

        ((int)(await PostAsync($"/Emergency/receptionist-update-patient-emergency/{C.Id}", new { emergencyId = 99999999, amountPaid = 1m }, RecToken)).StatusCode).ShouldBe(400);
    }

    [Fact]
    public async Task An_emergency_needs_a_general_doctor_who_actually_checked_in_today()
    {
        await AddShiftAAsync();
        var gd = await StaffOnShiftTodayAsync(userRole.GeneralDoctor);               // has a shift, did not check in
        var absent = await StaffOnShiftTodayAsync(userRole.GeneralDoctor);
        await PostAsync($"/StaffAttendance/admin-absent/{C.Id}", new { userId = absent, attendanceDate = TodayStr }, AdminToken);

        Task<HttpResponseMessage> Add(int doctor) =>
            PostAsync($"/Emergency/receptionist-add-patient-emergency/{C.Id}", new { patientName = "Sara", doctorUserId = doctor, isInsurance = false, amountPaid = 10m }, RecToken);

        ((int)(await Add(gd)).StatusCode).ShouldBe(400);              // no attendance yet
        ((int)(await Add(absent)).StatusCode).ShouldBe(400);          // marked absent
        ((int)(await Add(Doc.UserId)).StatusCode).ShouldBe(400);      // a specialist is not a general doctor
        ((int)(await Add(99999999)).StatusCode).ShouldBe(400);

        await using var db = Db();
        (await db.EmergencyCases.AnyAsync()).ShouldBeFalse();
    }

    [Fact]
    public async Task Emergency_doors_belong_to_the_receptionist_and_the_owner()
    {
        var body = new { patientName = "X", doctorUserId = 1, isInsurance = false, amountPaid = 1m };

        foreach (var role in new[] { "Admin", "Doctor", "Patient", "Nurse", "LabTechnician" })
            (await PostAsync($"/Emergency/receptionist-add-patient-emergency/{C.Id}", body, Token(role, C.Id, 1))).StatusCode.ShouldBe(HttpStatusCode.Forbidden, role);
        foreach (var role in new[] { "Doctor", "Patient", "Nurse", "LabTechnician" })
            (await GetAsync($"/Emergency/receptionist-get-patient-emergency/{C.Id}?PageNumber=1&PageSize=10", Token(role, C.Id, 1))).StatusCode.ShouldBe(HttpStatusCode.Forbidden, role);
        (await GetAsync($"/Emergency/receptionist-get-patient-emergency/{C.Id}?PageNumber=1&PageSize=10")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
