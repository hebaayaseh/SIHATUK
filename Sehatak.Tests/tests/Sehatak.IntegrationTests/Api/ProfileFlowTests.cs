using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sehatak.Domain.Entities.SharedEntities;
using Sehatak.Domain.Enums;
using Sehatak.Domain.Enums.SharedEnums;
using Sehatak.IntegrationTests.Infrastructure;
using Shouldly;

namespace Sehatak.IntegrationTests.Api;

/// <summary>
/// Profile flows over real HTTP: patient / staff / doctor / super admin view and edit their data, change e-mail and
/// password through a 6-digit code (read from the DB because the e-mail sender is a fake), and the forgot-password flow.
/// </summary>
[Collection(SqlServerCollection.Name)]
public class ProfileFlowTests(SqlServerFixture fx) : FlowTestBase(fx)
{
    private const string NewPwd = "N3w!Passw0rd";

    // ---------- helpers ----------

    private async Task<HttpResponseMessage> FormAsync(HttpMethod method, string url, string? token, Dictionary<string, string> fields)
    {
        var form = new MultipartFormDataContent();
        foreach (var (k, v) in fields) form.Add(new StringContent(v), k);
        var req = new HttpRequestMessage(method, url) { Content = form };
        if (token != null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await Http.SendAsync(req);
    }

    private async Task<string> TenantCodeAsync(int userId, string purpose)
    {
        await using var db = Db();
        return await db.EmailVerificationCodes
            .Where(c => c.UserId == userId && c.Purpose == purpose && !c.IsUsed)
            .OrderByDescending(c => c.Id).Select(c => c.Code).FirstAsync();
    }

    private async Task ExpireTenantCodesAsync(int userId)
    {
        await using var db = Db();
        foreach (var c in await db.EmailVerificationCodes.Where(x => x.UserId == userId).ToListAsync())
            c.ExpiresAt = DateTime.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync();
    }

    private static string WrongCode(string real) => real == "111111" ? "222222" : "111111";

    private Task<HttpResponseMessage> PatientLoginAsync(string email, string password) =>
        PostAsync($"/Auth/patient-login-patient/{C.Id}", new { email, password });

    private Task<HttpResponseMessage> StaffLogin(string email, string password) =>
        PostAsync($"/Auth/staff-login/{C.Id}", new { Email = email, Password = password });

    private async Task<(int Id, string Email, string Token)> SuperAsync()
    {
        var email = $"super.prof.{Guid.NewGuid():N}@test.local";
        int id;
        await using (var shared = Fx.Harness.NewSharedDb())
        {
            var sa = new SuperAdmin
            {
                Name = "Super Profile", Email = email, phone = $"057{Random.Shared.Next(1_000_000, 9_999_999)}",
                role = userRole.SuperAdmin, PasswordHash = BCrypt.Net.BCrypt.HashPassword(Pwd), IsActive = true, CreateAt = DateTime.UtcNow
            };
            shared.SuperAdmins.Add(sa);
            await shared.SaveChangesAsync();
            id = sa.Id;
        }
        var token = (await OkJsonAsync(await PostAsync("/Auth/superAdmin_login", new { email, password = Pwd }))).GetProperty("accessToken").GetString()!;
        return (id, email, token);
    }

    private async Task<string> SuperCodeAsync(int id, string purpose)
    {
        await using var shared = Fx.Harness.NewSharedDb();
        return await shared.emailVerificationCodes
            .Where(c => c.SuperAdminId == id && c.Purpose == purpose && !c.IsUsed)
            .OrderByDescending(c => c.Id).Select(c => c.Code).FirstAsync();
    }

    private async Task<bool> RefreshWorksAsync(string refresh) =>
        (await PostAsync("/Token/refresh", new { refreshToken = refresh })).StatusCode == HttpStatusCode.OK;

    // ---------- patient: information ----------

    [Fact]
    public async Task Patient_edits_his_information_and_sees_it_in_both_profile_views()
    {
        var p = await RegisterVerifyLoginAsync();
        var edit = await OkJsonAsync(await FormAsync(HttpMethod.Put, $"/EditPatientProfile/patient-edit-patient-information/{C.Id}", p.Token,
            new() { ["firstNmae"] = "Huda", ["lastNmae"] = "Zaid", ["city"] = "Nablus", ["address"] = "New street 5" }));
        edit.GetProperty("city").GetString().ShouldBe("Nablus");

        var info = await OkJsonAsync(await GetAsync($"/EditPatientProfile/patient-view-patient-information/{C.Id}", p.Token));
        info.GetProperty("fullName").GetString()!.ShouldContain("Huda");
        info.GetProperty("address").GetString().ShouldBe("New street 5");

        var profile = await OkJsonAsync(await GetAsync($"/ViewProfile/patient-view-profile/{C.Id}", p.Token));
        profile.GetProperty("firstName").GetString().ShouldBe("Huda");
        profile.GetProperty("lastName").GetString().ShouldBe("Zaid");
        profile.GetProperty("city").GetString().ShouldBe("Nablus");
        profile.GetProperty("email").GetString().ShouldBe(p.Email);
    }

    [Fact]
    public async Task Patient_information_edit_rejects_an_empty_request_and_a_bad_phone()
    {
        var p = await RegisterVerifyLoginAsync();
        var url = $"/EditPatientProfile/patient-edit-patient-information/{C.Id}";
        (await FormAsync(HttpMethod.Put, url, p.Token, new()))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await FormAsync(HttpMethod.Put, url, p.Token, new() { ["phoneNumber"] = "abc" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Patient_profile_endpoints_need_a_patient_token()
    {
        var url = $"/EditPatientProfile/patient-view-patient-information/{C.Id}";
        (await GetAsync(url)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await GetAsync(url, AdminToken)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await GetAsync($"/ViewProfile/patient-view-profile/{C.Id}", DoctorToken)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // ---------- patient: e-mail ----------

    [Fact]
    public async Task Patient_changes_his_email_with_a_code_and_logs_in_with_the_new_one()
    {
        var p = await RegisterVerifyLoginAsync();
        var newEmail = $"new.{Guid.NewGuid():N}@test.local";

        (await FormAsync(HttpMethod.Post, $"/EditPatientProfile/patient-edit-patient-email/{C.Id}", p.Token, new() { ["Email"] = newEmail }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        var code = await TenantCodeAsync(p.UserId, "change-email");

        // nothing changes before the code is confirmed
        (await PatientLoginAsync(p.Email, Pwd)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var confirmUrl = $"/EditPatientProfile/patient-confirm-edit-patient-email/{C.Id}";
        (await FormAsync(HttpMethod.Post, confirmUrl, p.Token, new() { ["Code"] = WrongCode(code) })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await FormAsync(HttpMethod.Post, confirmUrl, p.Token, new() { ["Code"] = code })).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await PatientLoginAsync(newEmail, Pwd)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PatientLoginAsync(p.Email, Pwd)).StatusCode.ShouldNotBe(HttpStatusCode.OK);

        // the code is single-use
        (await FormAsync(HttpMethod.Post, confirmUrl, p.Token, new() { ["Code"] = code })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var profile = await OkJsonAsync(await GetAsync($"/ViewProfile/patient-view-profile/{C.Id}", p.Token));
        profile.GetProperty("email").GetString().ShouldBe(newEmail);
    }

    [Fact]
    public async Task Patient_cannot_take_an_email_that_is_already_used_or_use_an_expired_code()
    {
        var a = await RegisterVerifyLoginAsync("Amal");
        var b = await RegisterVerifyLoginAsync("Basel");
        var url = $"/EditPatientProfile/patient-edit-patient-email/{C.Id}";

        (await FormAsync(HttpMethod.Post, url, a.Token, new() { ["Email"] = b.Email })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await FormAsync(HttpMethod.Post, url, a.Token, new() { ["Email"] = "not-an-email" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var fresh = $"fresh.{Guid.NewGuid():N}@test.local";
        (await FormAsync(HttpMethod.Post, url, a.Token, new() { ["Email"] = fresh })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var code = await TenantCodeAsync(a.UserId, "change-email");
        await ExpireTenantCodesAsync(a.UserId);
        (await FormAsync(HttpMethod.Post, $"/EditPatientProfile/patient-confirm-edit-patient-email/{C.Id}", a.Token, new() { ["Code"] = code }))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await FormAsync(HttpMethod.Post, $"/EditPatientProfile/patient-confirm-edit-patient-email/{C.Id}", a.Token, new() { ["Code"] = "12ab56" }))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    // ---------- patient: password ----------

    [Fact]
    public async Task Patient_changes_his_password_with_a_code_and_the_old_password_stops_working()
    {
        var p = await RegisterVerifyLoginAsync();
        var url = $"/EditPatientProfile/patient-edit-patient-password/{C.Id}";

        (await FormAsync(HttpMethod.Post, url, p.Token, new() { ["PasswordHash"] = NewPwd, ["ConfirmPassword"] = "Other!Pass1" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await FormAsync(HttpMethod.Post, url, p.Token, new() { ["PasswordHash"] = "short", ["ConfirmPassword"] = "short" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await FormAsync(HttpMethod.Post, url, p.Token, new() { ["PasswordHash"] = Pwd, ["ConfirmPassword"] = Pwd })).StatusCode.ShouldBe(HttpStatusCode.BadRequest); // same as current

        (await FormAsync(HttpMethod.Post, url, p.Token, new() { ["PasswordHash"] = NewPwd, ["ConfirmPassword"] = NewPwd })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var code = await TenantCodeAsync(p.UserId, "change-password");

        // still the old password until the code is confirmed
        var oldRefresh = (await OkJsonAsync(await PatientLoginAsync(p.Email, Pwd))).GetProperty("refreshToken").GetString()!;
        var confirm = $"/EditPatientProfile/patient-confirm-edit-patient-password/{C.Id}";
        (await FormAsync(HttpMethod.Post, confirm, p.Token, new() { ["Code"] = WrongCode(code) })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await FormAsync(HttpMethod.Post, confirm, p.Token, new() { ["Code"] = code })).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await PatientLoginAsync(p.Email, NewPwd)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PatientLoginAsync(p.Email, Pwd)).StatusCode.ShouldNotBe(HttpStatusCode.OK);
        (await RefreshWorksAsync(oldRefresh)).ShouldBeFalse();     // the session opened before the change is closed
    }

    // ---------- forgot password ----------

    [Fact]
    public async Task Forgot_password_resets_the_password_and_kills_every_old_session()
    {
        var p = await RegisterVerifyLoginAsync();
        var login = await OkJsonAsync(await PatientLoginAsync(p.Email, Pwd));
        var refresh = login.GetProperty("refreshToken").GetString()!;
        (await RefreshWorksAsync(refresh)).ShouldBeTrue();   // rotates: take the new one
        var live = (await OkJsonAsync(await PatientLoginAsync(p.Email, Pwd))).GetProperty("refreshToken").GetString()!;

        (await PostAsync($"/EditPatientProfile/forget-password/{C.Id}", new { Email = p.Email, newPassword = NewPwd, confirmPassword = NewPwd }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        var code = await TenantCodeAsync(p.UserId, "change-password");

        var confirmUrl = $"/EditPatientProfile/confirm-forget-password/{C.Id}";
        (await PostAsync(confirmUrl, new { Email = p.Email, Code = WrongCode(code) })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync(confirmUrl, new { Email = p.Email, Code = code })).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await PatientLoginAsync(p.Email, NewPwd)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PatientLoginAsync(p.Email, Pwd)).StatusCode.ShouldNotBe(HttpStatusCode.OK);
        (await RefreshWorksAsync(live)).ShouldBeFalse();     // the session opened before the reset is dead
        (await PostAsync(confirmUrl, new { Email = p.Email, Code = code })).StatusCode.ShouldBe(HttpStatusCode.BadRequest); // single use
    }

    [Fact]
    public async Task Forgot_password_gives_the_same_answer_for_unknown_emails_and_creates_no_code()
    {
        var p = await RegisterVerifyLoginAsync();
        var known = await PostAsync($"/EditPatientProfile/forget-password/{C.Id}", new { Email = p.Email, newPassword = NewPwd, confirmPassword = NewPwd });
        var unknown = await PostAsync($"/EditPatientProfile/forget-password/{C.Id}",
            new { Email = $"ghost.{Guid.NewGuid():N}@test.local", newPassword = NewPwd, confirmPassword = NewPwd });
        known.StatusCode.ShouldBe(HttpStatusCode.OK);
        unknown.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await known.Content.ReadAsStringAsync()).ShouldBe(await unknown.Content.ReadAsStringAsync());

        // same password as now: same answer, still no new code
        var same = await PostAsync($"/EditPatientProfile/forget-password/{C.Id}", new { Email = p.Email, newPassword = Pwd, confirmPassword = Pwd });
        same.StatusCode.ShouldBe(HttpStatusCode.OK);
        await using var db = Db();
        (await db.EmailVerificationCodes.CountAsync(c => c.UserId == p.UserId && c.Purpose == "change-password")).ShouldBe(1);

        // confirming for an unknown e-mail is refused
        (await PostAsync($"/EditPatientProfile/confirm-forget-password/{C.Id}", new { Email = $"ghost.{Guid.NewGuid():N}@test.local", Code = "123456" }))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Forgot_password_validates_input_and_throttles_requests()
    {
        var p = await RegisterVerifyLoginAsync();
        var url = $"/EditPatientProfile/forget-password/{C.Id}";
        (await PostAsync(url, new { Email = p.Email, newPassword = NewPwd, confirmPassword = "Different1!" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync(url, new { Email = "nope", newPassword = NewPwd, confirmPassword = NewPwd })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync(url, new { Email = p.Email, newPassword = "weakpass", confirmPassword = "weakpass" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        for (var i = 0; i < 6; i++)
            (await PostAsync(url, new { Email = p.Email, newPassword = NewPwd, confirmPassword = NewPwd })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await using var db = Db();
        (await db.EmailVerificationCodes.CountAsync(c => c.UserId == p.UserId && c.Purpose == "change-password")).ShouldBe(3);
    }

    [Fact]
    public async Task A_reset_code_dies_after_five_wrong_guesses_even_if_the_right_one_comes_next()
    {
        var p = await RegisterVerifyLoginAsync();
        (await PostAsync($"/EditPatientProfile/forget-password/{C.Id}", new { Email = p.Email, newPassword = NewPwd, confirmPassword = NewPwd })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var code = await TenantCodeAsync(p.UserId, "change-password");
        var confirmUrl = $"/EditPatientProfile/confirm-forget-password/{C.Id}";

        for (var i = 0; i < 5; i++)
            (await PostAsync(confirmUrl, new { Email = p.Email, Code = WrongCode(code) })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync(confirmUrl, new { Email = p.Email, Code = code })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PatientLoginAsync(p.Email, Pwd)).StatusCode.ShouldBe(HttpStatusCode.OK);   // password unchanged
    }

    // ---------- staff / doctor ----------

    [Fact]
    public async Task Receptionist_edits_her_information_and_views_it()
    {
        var (id, email) = await AddLoginUserAsync(userRole.Receptionist);
        var token = ReceptionistToken(id);
        var res = await FormAsync(HttpMethod.Put, $"/EditStaffProfile/MedicalStaff-edit-staff-information/{C.Id}", token,
            new() { ["firstNmae"] = "Salma", ["city"] = "Jenin", ["phoneNumber"] = "0591234567" });
        res.StatusCode.ShouldBe(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());

        var view = await OkJsonAsync(await GetAsync($"/ViewProfile/staff-view-profile/{C.Id}", token));
        JsonContains(view, "Salma").ShouldBeTrue(view.ToString());
        JsonContains(view, "Jenin").ShouldBeTrue(view.ToString());

        (await FormAsync(HttpMethod.Put, $"/EditStaffProfile/MedicalStaff-edit-staff-information/{C.Id}", token, new() { ["phoneNumber"] = "x" }))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Doctor_edits_bio_and_specialization_and_the_doctor_profile_shows_it()
    {
        var res = await FormAsync(HttpMethod.Put, $"/EditStaffProfile/MedicalStaff-edit-staff-information/{C.Id}", DoctorToken,
            new() { ["Specialization"] = "Pediatrics", ["Bio"] = "Loves children", ["OnlineEnabled"] = "true" });
        res.StatusCode.ShouldBe(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());

        var view = await OkJsonAsync(await GetAsync($"/ViewProfile/doctor-view-profile/{C.Id}", DoctorToken));
        view.GetProperty("specialization").GetString().ShouldBe("Pediatrics");
        view.GetProperty("bio").GetString().ShouldBe("Loves children");
        view.GetProperty("onlineEnabled").GetBoolean().ShouldBeTrue();

        // an empty edit and an over-long bio are refused
        (await FormAsync(HttpMethod.Put, $"/EditStaffProfile/MedicalStaff-edit-staff-information/{C.Id}", DoctorToken, new()))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await FormAsync(HttpMethod.Put, $"/EditStaffProfile/MedicalStaff-edit-staff-information/{C.Id}", DoctorToken, new() { ["Bio"] = new string('b', 1001) }))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Staff_changes_email_then_password_with_codes_and_logs_in_with_the_new_credentials()
    {
        var (id, email) = await AddLoginUserAsync(userRole.Receptionist);
        var token = ReceptionistToken(id);
        var newEmail = $"staff.new.{Guid.NewGuid():N}@test.local";

        (await PostAsync($"/EditStaffProfile/MedicalStaff-edit-staff-email/{C.Id}", new { Email = newEmail }, token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var emailCode = await TenantCodeAsync(id, "change-email");
        var confirmEmail = $"/EditStaffProfile/MedicalStaff-edit-staff-confirm-email-code/{C.Id}";
        (await PostAsync(confirmEmail, new { Code = WrongCode(emailCode) }, token)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync(confirmEmail, new { Code = emailCode }, token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await StaffLogin(newEmail, Pwd)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await StaffLogin(email, Pwd)).StatusCode.ShouldNotBe(HttpStatusCode.OK);

        var oldRefresh = (await OkJsonAsync(await StaffLogin(newEmail, Pwd))).GetProperty("refreshToken").GetString()!;
        var pwdUrl = $"/EditStaffProfile/MedicalStaff-edit-staff-password/{C.Id}";
        (await PostAsync(pwdUrl, new { PasswordHash = NewPwd, ConfirmPassword = "Mismatch1!" }, token)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync(pwdUrl, new { PasswordHash = Pwd, ConfirmPassword = Pwd }, token)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync(pwdUrl, new { PasswordHash = NewPwd, ConfirmPassword = NewPwd }, token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var pwdCode = await TenantCodeAsync(id, "change-password");
        var confirmPwd = $"/EditStaffProfile/MedicalStaff-edit-staff-confirm-password-code/{C.Id}";
        (await PostAsync(confirmPwd, new { Code = WrongCode(pwdCode) }, token)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync(confirmPwd, new { Code = pwdCode }, token)).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await StaffLogin(newEmail, NewPwd)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await StaffLogin(newEmail, Pwd)).StatusCode.ShouldNotBe(HttpStatusCode.OK);
        (await RefreshWorksAsync(oldRefresh)).ShouldBeFalse();
    }

    [Fact]
    public async Task Staff_cannot_take_a_used_email()
    {
        var (id, _) = await AddLoginUserAsync(userRole.Receptionist);
        var (_, other) = await AddLoginUserAsync(userRole.LabTechnician);
        (await PostAsync($"/EditStaffProfile/MedicalStaff-edit-staff-email/{C.Id}", new { Email = other }, ReceptionistToken(id)))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Staff_profile_endpoints_refuse_patients_and_anonymous_callers()
    {
        var p = await RegisterVerifyLoginAsync();
        var url = $"/EditStaffProfile/MedicalStaff-edit-staff-email/{C.Id}";
        (await PostAsync(url, new { Email = "a@test.local" })).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await PostAsync(url, new { Email = "a@test.local" }, p.Token)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await GetAsync($"/ViewProfile/staff-view-profile/{C.Id}", p.Token)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await GetAsync($"/ViewProfile/doctor-view-profile/{C.Id}", ReceptionistToken(1))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // ---------- center information (admin) ----------

    [Fact]
    public async Task Admin_edits_the_center_information_and_the_policy_is_stored()
    {
        var url = $"/EditStaffProfile/admin-edit-center-information/{C.Id}";
        var res = await FormAsync(HttpMethod.Post, url, AdminToken, new()
        {
            ["RequiresPrepayment"] = "true", ["PrepaymentAmount"] = "25", ["RefundPolicyHours"] = "12",
            ["PartialRefundPercent"] = "50", ["Phone"] = "0599999999", ["Address"] = "Clinic street 1"
        });
        res.StatusCode.ShouldBe(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());

        await using var shared = Fx.Harness.NewSharedDb();
        var center = await shared.MedicalCenters.AsNoTracking().SingleAsync(c => c.Id == C.Id);
        center.RequiresPrepayment.ShouldBeTrue();
        center.PrepaymentAmount.ShouldBe(25m);
        center.RefundPolicyHours.ShouldBe(12);
        center.PartialRefundPercent.ShouldBe(50m);
        center.Address.ShouldBe("Clinic street 1");
    }

    [Fact]
    public async Task Center_information_rejects_bad_values_and_non_admins()
    {
        var url = $"/EditStaffProfile/admin-edit-center-information/{C.Id}";
        (await FormAsync(HttpMethod.Post, url, AdminToken, new() { ["RequiresPrepayment"] = "true", ["PrepaymentAmount"] = "0" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await FormAsync(HttpMethod.Post, url, AdminToken, new() { ["PartialRefundPercent"] = "150" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await FormAsync(HttpMethod.Post, url, AdminToken, new() { ["RefundPolicyHours"] = "-1" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await FormAsync(HttpMethod.Post, url, ReceptionistToken(1), new() { ["Phone"] = "0599999999" })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await FormAsync(HttpMethod.Post, url, null, new() { ["Phone"] = "0599999999" })).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ---------- super admin ----------

    [Fact]
    public async Task Super_admin_views_and_renames_his_profile()
    {
        var (id, email, token) = await SuperAsync();
        var view = await OkJsonAsync(await GetAsync($"/EditSuperAdminProfile/superAdmin--view-profile/{id}", token));
        view.GetProperty("email").GetString().ShouldBe(email);
        view.GetProperty("name").GetString().ShouldBe("Super Profile");

        var url = $"/EditSuperAdminProfile/superAdmin--edit-name/{id}";
        (await SendAsync(HttpMethod.Put, url, token, new { Name = "Super Renamed" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await OkJsonAsync(await GetAsync($"/EditSuperAdminProfile/superAdmin--view-profile/{id}", token))).GetProperty("name").GetString().ShouldBe("Super Renamed");

        // same name again and an empty name are refused
        (await SendAsync(HttpMethod.Put, url, token, new { Name = "Super Renamed" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await SendAsync(HttpMethod.Put, url, token, new { Name = "" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Super_admin_changes_email_with_a_code_and_logs_in_with_the_new_one()
    {
        var (id, email, token) = await SuperAsync();
        var other = await SuperAsync();
        var newEmail = $"super.new.{Guid.NewGuid():N}@test.local";
        var req = $"/EditSuperAdminProfile/superAdmin--edit-email/{id}";

        (await PostAsync(req, new { Email = other.Email }, token)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync(req, new { Email = newEmail }, token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var code = await SuperCodeAsync(id, "change-email");

        var confirm = $"/EditSuperAdminProfile/superAdmin--confirm-edit-email/{id}";
        (await PostAsync(confirm, new { Code = WrongCode(code) }, token)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync(confirm, new { Code = code }, token)).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await PostAsync("/Auth/superAdmin_login", new { email = newEmail, password = Pwd })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PostAsync("/Auth/superAdmin_login", new { email, password = Pwd })).StatusCode.ShouldNotBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Super_admin_password_change_needs_the_code_and_closes_his_other_sessions()
    {
        var (id, email, token) = await SuperAsync();
        var refresh = (await OkJsonAsync(await PostAsync("/Auth/superAdmin_login", new { email, password = Pwd }))).GetProperty("refreshToken").GetString()!;

        var req = $"/EditSuperAdminProfile/superAdmin--edit-password/{id}";
        (await PostAsync(req, new { PasswordHash = NewPwd, ConfirmPassword = "Mismatch1!" }, token)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync(req, new { PasswordHash = Pwd, ConfirmPassword = Pwd }, token)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync(req, new { PasswordHash = NewPwd, ConfirmPassword = NewPwd }, token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var code = await SuperCodeAsync(id, "change-password");

        var confirm = $"/EditSuperAdminProfile/superAdmin--confirm-edit-password/{id}";
        (await PostAsync(confirm, new { Code = WrongCode(code) }, token)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await RefreshWorksAsync(refresh)).ShouldBeTrue();   // nothing closed yet (this rotates the token)
        var live = (await OkJsonAsync(await PostAsync("/Auth/superAdmin_login", new { email, password = Pwd }))).GetProperty("refreshToken").GetString()!;

        (await PostAsync(confirm, new { Code = code }, token)).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await PostAsync("/Auth/superAdmin_login", new { email, password = NewPwd })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PostAsync("/Auth/superAdmin_login", new { email, password = Pwd })).StatusCode.ShouldNotBe(HttpStatusCode.OK);
        (await RefreshWorksAsync(live)).ShouldBeFalse();
    }

    [Fact]
    public async Task Super_admin_image_upload_refuses_a_non_image_and_all_super_endpoints_are_for_super_admins_only()
    {
        var (id, _, token) = await SuperAsync();
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent("this is not an image"u8.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        form.Add(file, "ImageFile", "note.txt");
        var req = new HttpRequestMessage(HttpMethod.Put, $"/EditSuperAdminProfile/superAdmin--edit-profile-image/{id}") { Content = form };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        (await Http.SendAsync(req)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var view = $"/EditSuperAdminProfile/superAdmin--view-profile/{id}";
        (await GetAsync(view)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await GetAsync(view, AdminToken)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await PostAsync($"/EditSuperAdminProfile/superAdmin--edit-email/{id}", new { Email = "a@test.local" }, DoctorToken)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
