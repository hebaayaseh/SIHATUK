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
/// Change-email / change-password codes die after five wrong guesses (patient and staff), even if the right code comes next.
/// </summary>
[Collection(SqlServerCollection.Name)]
public class CodeAttemptLimitFlowTests(SqlServerFixture fx) : FlowTestBase(fx)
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

    [Fact]
    public async Task Patient_email_code_dies_after_five_wrong_guesses()
    {
        var p = await RegisterVerifyLoginAsync();
        var newEmail = $"lim.{Guid.NewGuid():N}@test.local";
        (await FormAsync(HttpMethod.Post, $"/EditPatientProfile/patient-edit-patient-email/{C.Id}", p.Token, new() { ["Email"] = newEmail })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var code = await TenantCodeAsync(p.UserId, "change-email");
        var confirm = $"/EditPatientProfile/patient-confirm-edit-patient-email/{C.Id}";

        for (var i = 0; i < 5; i++)
            (await FormAsync(HttpMethod.Post, confirm, p.Token, new() { ["Code"] = WrongCode(code) })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await FormAsync(HttpMethod.Post, confirm, p.Token, new() { ["Code"] = code })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        (await PatientLoginAsync(p.Email, Pwd)).StatusCode.ShouldBe(HttpStatusCode.OK);       // e-mail unchanged
        (await PatientLoginAsync(newEmail, Pwd)).StatusCode.ShouldNotBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Patient_password_code_dies_after_five_wrong_guesses()
    {
        var p = await RegisterVerifyLoginAsync();
        (await FormAsync(HttpMethod.Post, $"/EditPatientProfile/patient-edit-patient-password/{C.Id}", p.Token, new() { ["PasswordHash"] = NewPwd, ["ConfirmPassword"] = NewPwd })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var code = await TenantCodeAsync(p.UserId, "change-password");
        var confirm = $"/EditPatientProfile/patient-confirm-edit-patient-password/{C.Id}";

        for (var i = 0; i < 5; i++)
            (await FormAsync(HttpMethod.Post, confirm, p.Token, new() { ["Code"] = WrongCode(code) })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await FormAsync(HttpMethod.Post, confirm, p.Token, new() { ["Code"] = code })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        (await PatientLoginAsync(p.Email, Pwd)).StatusCode.ShouldBe(HttpStatusCode.OK);       // old password still works
        (await PatientLoginAsync(p.Email, NewPwd)).StatusCode.ShouldNotBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Staff_email_code_dies_after_five_wrong_guesses()
    {
        var (id, email) = await AddLoginUserAsync(userRole.Receptionist);
        var token = ReceptionistToken(id);
        var newEmail = $"staff.lim.{Guid.NewGuid():N}@test.local";
        (await PostAsync($"/EditStaffProfile/MedicalStaff-edit-staff-email/{C.Id}", new { Email = newEmail }, token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var code = await TenantCodeAsync(id, "change-email");
        var confirm = $"/EditStaffProfile/MedicalStaff-edit-staff-confirm-email-code/{C.Id}";

        for (var i = 0; i < 5; i++)
            (await PostAsync(confirm, new { Code = WrongCode(code) }, token)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync(confirm, new { Code = code }, token)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        (await StaffLogin(email, Pwd)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await StaffLogin(newEmail, Pwd)).StatusCode.ShouldNotBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Staff_password_code_dies_after_five_wrong_guesses()
    {
        var (id, email) = await AddLoginUserAsync(userRole.Receptionist);
        var token = ReceptionistToken(id);
        (await PostAsync($"/EditStaffProfile/MedicalStaff-edit-staff-password/{C.Id}", new { PasswordHash = NewPwd, ConfirmPassword = NewPwd }, token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var code = await TenantCodeAsync(id, "change-password");
        var confirm = $"/EditStaffProfile/MedicalStaff-edit-staff-confirm-password-code/{C.Id}";

        for (var i = 0; i < 5; i++)
            (await PostAsync(confirm, new { Code = WrongCode(code) }, token)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync(confirm, new { Code = code }, token)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        (await StaffLogin(email, Pwd)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await StaffLogin(email, NewPwd)).StatusCode.ShouldNotBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Four_wrong_guesses_do_not_kill_the_code()
    {
        var (id, email) = await AddLoginUserAsync(userRole.Receptionist);
        var token = ReceptionistToken(id);
        var newEmail = $"staff.four.{Guid.NewGuid():N}@test.local";
        (await PostAsync($"/EditStaffProfile/MedicalStaff-edit-staff-email/{C.Id}", new { Email = newEmail }, token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var code = await TenantCodeAsync(id, "change-email");
        var confirm = $"/EditStaffProfile/MedicalStaff-edit-staff-confirm-email-code/{C.Id}";

        for (var i = 0; i < 4; i++)
            (await PostAsync(confirm, new { Code = WrongCode(code) }, token)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync(confirm, new { Code = code }, token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await StaffLogin(newEmail, Pwd)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
