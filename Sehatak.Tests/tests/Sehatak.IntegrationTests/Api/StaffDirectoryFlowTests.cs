using System.Net;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sehatak.Application.Common;
using Sehatak.Domain.Entities.TenantEntities;
using Sehatak.Domain.Enums;
using Sehatak.IntegrationTests.Infrastructure;
using Shouldly;

namespace Sehatak.IntegrationTests.Api;

/// <summary>
/// The admin's staff directory: departments with their doctors and ratings, and one doctor's card with the
/// days he is blocked in a month.
/// </summary>
[Collection(SqlServerCollection.Name)]
public class StaffDirectoryFlowTests(SqlServerFixture fx) : FlowTestBase(fx)
{
    // the controller class name is part of the route, so it is read from the running app
    private string Route(string suffix) =>
        "/" + Api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(e => e.RoutePattern.RawText!).First(t => t.Contains(suffix)).TrimStart('/');

    private string Doctors(int centerId) => Route("admin-get-doctors/{centerId}").Replace("{centerId}", centerId.ToString());
    private string DoctorCard(int centerId, int doctorId) =>
        Route("admin-get-doctor/{centerId}/{doctorId}").Replace("{centerId}", centerId.ToString()).Replace("{doctorId}", doctorId.ToString());

    [Fact]
    public async Task The_admin_sees_each_department_with_its_doctors_their_average_rating_and_written_reviews()
    {
        var patient = await C.AddPatientAsync();
        var appt1 = await C.AddAppointmentAsync(Doc.DoctorId, patient.PatientId, ClinicClock.Today.AddDays(-3), new TimeOnly(9, 0), AppointmentStatus.Completed);
        var appt2 = await C.AddAppointmentAsync(Doc.DoctorId, patient.PatientId, ClinicClock.Today.AddDays(-2), new TimeOnly(9, 0), AppointmentStatus.Completed);
        await using (var db = Db())
        {
            db.DoctorRatings.Add(new DoctorRating { DoctorId = Doc.DoctorId, PatientId = patient.PatientId, AppointmentId = appt1, Rating = 5, Review = "Very kind" });
            db.DoctorRatings.Add(new DoctorRating { DoctorId = Doc.DoctorId, PatientId = patient.PatientId, AppointmentId = appt2, Rating = 3, Review = "" });
            await db.SaveChangesAsync();
        }

        var json = await OkJsonAsync(await GetAsync($"{Doctors(C.Id)}?PageNumber=1&PageSize=10", AdminToken));
        var dept = json.GetProperty("items").EnumerateArray().Single(d => d.GetProperty("departmentId").GetInt32() == C.DepartmentId);
        dept.GetProperty("departmentName").GetString().ShouldBe("General");

        var doctor = dept.GetProperty("doctors").EnumerateArray().Single(d => d.GetProperty("doctorId").GetInt32() == Doc.DoctorId);
        doctor.GetProperty("avrageRating").GetDouble().ShouldBe(4.0, 0.001);
        var reviews = doctor.GetProperty("reviews").EnumerateArray().Select(r => r.GetString()).ToList();
        reviews.ShouldBe(new[] { "Very kind" });          // the empty review is not listed
    }

    [Fact]
    public async Task A_doctor_without_ratings_has_a_zero_average_and_a_switched_off_doctor_is_flagged()
    {
        var other = await C.AddDoctorAsync(active: false);
        var json = await OkJsonAsync(await GetAsync($"{Doctors(C.Id)}?PageNumber=1&PageSize=10", AdminToken));
        var doctors = json.GetProperty("items").EnumerateArray().SelectMany(d => d.GetProperty("doctors").EnumerateArray()).ToList();

        var mine = doctors.Single(d => d.GetProperty("doctorId").GetInt32() == Doc.DoctorId);
        mine.GetProperty("avrageRating").GetDouble().ShouldBe(0);
        mine.GetProperty("isActive").GetBoolean().ShouldBeTrue();
        doctors.Single(d => d.GetProperty("doctorId").GetInt32() == other.DoctorId).GetProperty("isActive").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task One_doctor_card_shows_contact_details_active_schedule_and_the_blocked_days_of_the_month()
    {
        // the test doctor may already come with schedules, so only the difference is checked
        var before = (await OkJsonAsync(await GetAsync(DoctorCard(C.Id, Doc.DoctorId), AdminToken))).GetProperty("doctorSchedule").GetArrayLength();
        await C.AddScheduleAsync(Doc.DoctorId, DayOfWeek.Monday, new TimeOnly(9, 0), new TimeOnly(13, 0));
        await C.AddScheduleAsync(Doc.DoctorId, DayOfWeek.Tuesday, new TimeOnly(9, 0), new TimeOnly(13, 0), isActive: false);

        var firstOfNextMonth = new DateOnly(ClinicClock.Today.Year, ClinicClock.Today.Month, 1).AddMonths(1);
        await using (var db = Db())
        {
            // a full-day block next month, a block this month, one single slot (not a full day) and an un-block row
            db.DoctorBlockedDays.AddRange(
                new DoctorBlockedDay { doctorId = Doc.DoctorId, date = firstOfNextMonth.AddDays(4), isBlocked = true, Reason = "Conference" },
                new DoctorBlockedDay { doctorId = Doc.DoctorId, date = ClinicClock.Today, isBlocked = true },
                new DoctorBlockedDay { doctorId = Doc.DoctorId, date = firstOfNextMonth.AddDays(6), timeSlot = new TimeOnly(10, 0), isBlocked = true },
                new DoctorBlockedDay { doctorId = Doc.DoctorId, date = firstOfNextMonth.AddDays(8), isBlocked = false });
            await db.SaveChangesAsync();
        }

        var card = await OkJsonAsync(await GetAsync(DoctorCard(C.Id, Doc.DoctorId), AdminToken));
        card.GetProperty("doctorId").GetInt32().ShouldBe(Doc.DoctorId);
        card.GetProperty("email").GetString().ShouldNotBeNullOrWhiteSpace();
        card.GetProperty("specialization").GetString().ShouldBe("GP");
        card.GetProperty("doctorSchedule").GetArrayLength().ShouldBe(before + 1);   // the inactive day is hidden
        card.GetProperty("blockedDates").GetArrayLength().ShouldBe(1);                 // this month: only today
        var next = await OkJsonAsync(await GetAsync($"{DoctorCard(C.Id, Doc.DoctorId)}?year={firstOfNextMonth.Year}&month={firstOfNextMonth.Month}", AdminToken));
        var blocked = next.GetProperty("blockedDates").EnumerateArray().Select(x => x.GetString()).ToList();
        blocked.ShouldBe(new[] { firstOfNextMonth.AddDays(4).ToString("yyyy-MM-dd") });
    }

    [Theory]
    [InlineData("year=1999&month=1")]
    [InlineData("year=2101&month=1")]
    [InlineData("year=2026&month=13")]
    [InlineData("year=2026&month=0")]
    public async Task The_doctor_card_refuses_an_impossible_period(string query)
    {
        (await GetAsync($"{DoctorCard(C.Id, Doc.DoctorId)}?{query}", AdminToken)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_doctor_card_refuses_unknown_and_switched_off_doctors_and_unavailable_centers()
    {
        var off = await C.AddDoctorAsync(active: false);
        (await GetAsync(DoctorCard(C.Id, 99999999), AdminToken)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await GetAsync(DoctorCard(C.Id, off.DoctorId), AdminToken)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        await using (var shared = Fx.Harness.NewSharedDb())
        {
            (await shared.MedicalCenters.SingleAsync(c => c.Id == C.Id)).CenterStatus = Sehatak.Domain.Enums.SharedEnums.CenterStatus.Suspended;
            await shared.SaveChangesAsync();
        }
        (await GetAsync(DoctorCard(C.Id, Doc.DoctorId), AdminToken)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await GetAsync(Doctors(C.Id), AdminToken)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_staff_directory_is_for_the_admin_only()
    {
        var p = await RegisterVerifyLoginAsync();
        foreach (var url in new[] { Doctors(C.Id), DoctorCard(C.Id, Doc.DoctorId) })
        {
            (await GetAsync(url)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await GetAsync(url, p.Token)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await GetAsync(url, DoctorToken)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await GetAsync(url, ReceptionistToken(await C.AddReceptionistAsync()))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }
    }
}
