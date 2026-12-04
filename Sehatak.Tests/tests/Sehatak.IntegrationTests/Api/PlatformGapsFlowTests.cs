using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sehatak.Application.Common;
using Sehatak.Domain.Enums;
using Sehatak.IntegrationTests.Infrastructure;
using Shouldly;

namespace Sehatak.IntegrationTests.Api;

/// <summary>
/// The last gaps of the API suite: the super admin's feature tools (FeactureController), replacing / removing profile and logo
/// pictures (the old file must be deleted from disk), a super admin calling tenant-only endpoints, and two salary requests racing.
/// </summary>
[Collection(SqlServerCollection.Name)]
public class PlatformGapsFlowTests(SqlServerFixture fx) : OnboardingFlowBase(fx)
{
    private static string Unique(string p) => $"{p} {Guid.NewGuid():N}"[..24];
    private static async Task Ok(HttpResponseMessage r) => r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
    private static void Bad(HttpResponseMessage r) => r.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

    // The controller class name is part of these routes (it is spelled "Feacture"), so the real route is read from the running app.
    private string FeatureUrl(string tail, int? centerId = null)
    {
        var raw = Api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(e => e.RoutePattern.RawText!).First(t => t.EndsWith(tail));
        var url = "/" + raw.TrimStart('/');
        return centerId is null ? url : url.Replace("{centerId}", centerId.Value.ToString());
    }

    private const string AddTail = "/superAdmin-add_feature";
    private const string ActiveTail = "/superAdmin-active-feature/{centerId}";
    private const string ToCenterTail = "/add-feature-to-center/{centerId}";
    private const string ListTail = "/superAdminOrAdmin-get-all-feature";
    private const string RemoveTail = "/superAdmin-remove-feature-from-center/{centerId}";

    private async Task<(int Id, string Name)> CreateFeatureAsync(string super)
    {
        var name = Unique("Feature");
        var json = await OkJsonAsync(await PostAsync(FeatureUrl(AddTail), new { Name = name, Description = "e2e feature" }, super));
        json.GetProperty("name").GetString().ShouldBe(name);
        return (json.GetProperty("id").GetInt32(), name);
    }

    private async Task<bool> FeatureIsListedAsync(string token, string name)
    {
        for (var page = 1; page <= 200; page++)
        {
            var json = await OkJsonAsync(await GetAsync($"{FeatureUrl(ListTail)}?PageNumber={page}&PageSize=50", token));
            if (JsonContains(json.GetProperty("items"), name)) return true;
            if (json.GetProperty("items").GetArrayLength() < 50) return false;
        }
        return false;
    }

    private async Task<bool?> LinkEnabledAsync(int featureId)
    {
        await using var shared = Fx.Harness.NewSharedDb();
        var link = await shared.CenterFeatures.AsNoTracking().SingleOrDefaultAsync(x => x.CenterId == C.Id && x.FeatureId == featureId);
        return link?.IsEnabled;
    }

    // ---------- features ----------

    [Fact]
    public async Task Super_admin_creates_a_feature_gives_it_to_a_center_and_switches_it_off_and_on()
    {
        var super = await SuperAdminLoginAsync();
        var (id, name) = await CreateFeatureAsync(super);

        (await FeatureIsListedAsync(super, name)).ShouldBeTrue();
        (await FeatureIsListedAsync(AdminToken, name)).ShouldBeTrue();          // a center admin may read the list too

        var give = new { featureId = id, featureName = name };
        (await LinkEnabledAsync(id)).ShouldBeNull();
        await Ok(await PostAsync(FeatureUrl(ToCenterTail, C.Id), give, super));
        (await LinkEnabledAsync(id)).ShouldBe(true);
        Bad(await PostAsync(FeatureUrl(ToCenterTail, C.Id), give, super));       // already has it

        await Ok(await SendAsync(HttpMethod.Delete, FeatureUrl(RemoveTail, C.Id), super, new { featureId = id }));
        (await LinkEnabledAsync(id)).ShouldBe(false);

        await Ok(await PostAsync(FeatureUrl(ActiveTail, C.Id), new { FetureId = id }, super));
        (await LinkEnabledAsync(id)).ShouldBe(true);
        Bad(await PostAsync(FeatureUrl(ActiveTail, C.Id), new { FetureId = id }, super));   // nothing switched off to activate

        // giving it again after it was switched off simply switches it back on
        await Ok(await SendAsync(HttpMethod.Delete, FeatureUrl(RemoveTail, C.Id), super, new { featureId = id }));
        await Ok(await PostAsync(FeatureUrl(ToCenterTail, C.Id), give, super));
        (await LinkEnabledAsync(id)).ShouldBe(true);
    }

    [Fact]
    public async Task Feature_requests_with_bad_or_unknown_values_are_refused()
    {
        var super = await SuperAdminLoginAsync();
        var (id, name) = await CreateFeatureAsync(super);
        const int Unknown = 99_999_999;

        Bad(await PostAsync(FeatureUrl(AddTail), new { Name = "", Description = "x" }, super));
        Bad(await PostAsync(FeatureUrl(AddTail), new { Name = new string('n', 101), Description = "x" }, super));

        Bad(await PostAsync(FeatureUrl(ToCenterTail, C.Id), new { featureId = 0, featureName = name }, super));
        Bad(await PostAsync(FeatureUrl(ToCenterTail, C.Id), new { featureId = id, featureName = "" }, super));
        Bad(await PostAsync(FeatureUrl(ToCenterTail, C.Id), new { featureId = Unknown, featureName = name }, super));
        Bad(await PostAsync(FeatureUrl(ToCenterTail, Unknown), new { featureId = id, featureName = name }, super));

        Bad(await PostAsync(FeatureUrl(ActiveTail, C.Id), new { FetureId = 0 }, super));
        Bad(await PostAsync(FeatureUrl(ActiveTail, C.Id), new { FetureId = Unknown }, super));
        Bad(await PostAsync(FeatureUrl(ActiveTail, Unknown), new { FetureId = id }, super));
        Bad(await PostAsync(FeatureUrl(ActiveTail, C.Id), new { FetureId = id }, super));    // never given to this center

        Bad(await SendAsync(HttpMethod.Delete, FeatureUrl(RemoveTail, C.Id), super, new { featureId = 0 }));
        Bad(await SendAsync(HttpMethod.Delete, FeatureUrl(RemoveTail, C.Id), super, new { featureId = Unknown }));
        Bad(await SendAsync(HttpMethod.Delete, FeatureUrl(RemoveTail, Unknown), super, new { featureId = id }));
        Bad(await SendAsync(HttpMethod.Delete, FeatureUrl(RemoveTail, C.Id), super, new { featureId = id }));   // never given

        (await LinkEnabledAsync(id)).ShouldBeNull();
    }

    [Fact]
    public async Task Only_the_super_admin_manages_features_and_only_admins_read_the_list()
    {
        var body = new { Name = Unique("Nope"), Description = "x" };
        foreach (var role in new[] { "Admin", "Doctor", "Receptionist", "Patient" })
        {
            var token = Token(role, C.Id, 1);
            (await PostAsync(FeatureUrl(AddTail), body, token)).StatusCode.ShouldBe(HttpStatusCode.Forbidden, role);
            (await PostAsync(FeatureUrl(ToCenterTail, C.Id), new { featureId = 1, featureName = "x" }, token)).StatusCode.ShouldBe(HttpStatusCode.Forbidden, role);
            (await SendAsync(HttpMethod.Delete, FeatureUrl(RemoveTail, C.Id), token, new { featureId = 1 })).StatusCode.ShouldBe(HttpStatusCode.Forbidden, role);
        }
        (await PostAsync(FeatureUrl(AddTail), body)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        (await GetAsync($"{FeatureUrl(ListTail)}?PageNumber=1&PageSize=10", AdminToken)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await GetAsync($"{FeatureUrl(ListTail)}?PageNumber=1&PageSize=10", DoctorToken)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await GetAsync($"{FeatureUrl(ListTail)}?PageNumber=1&PageSize=10")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ---------- pictures ----------

    private static byte[] Png(int extra = 0) =>
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.Concat(new byte[16 + extra]).ToArray();

    private static string DiskPath(string url) =>
        Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", url.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));

    private async Task<HttpResponseMessage> FileFormAsync(HttpMethod method, string url, string token, Dictionary<string, string> fields,
        string? fileField = null, string fileName = "pic.png", byte[]? bytes = null, string contentType = "image/png")
    {
        var form = new MultipartFormDataContent();
        foreach (var (k, v) in fields) form.Add(new StringContent(v), k);
        if (fileField != null)
        {
            var file = new ByteArrayContent(bytes ?? Png());
            file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            form.Add(file, fileField, fileName);
        }
        var req = new HttpRequestMessage(method, url) { Content = form };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await Http.SendAsync(req);
    }

    private static void Cleanup(params string?[] urls)
    {
        foreach (var u in urls)
            if (!string.IsNullOrEmpty(u)) { try { File.Delete(DiskPath(u)); } catch { /* best effort */ } }
    }

    [Fact]
    public async Task A_new_center_logo_replaces_the_old_one_and_the_old_file_is_deleted()
    {
        var url = $"/EditStaffProfile/admin-edit-center-information/{C.Id}";
        string? first = null, second = null;
        try
        {
            var r1 = await OkJsonAsync(await FileFormAsync(HttpMethod.Post, url, AdminToken, new(), "LogoUrl", "logo1.png"));
            first = r1.GetProperty("logoUrl").GetString();
            first.ShouldNotBeNullOrEmpty();
            File.Exists(DiskPath(first!)).ShouldBeTrue();

            var r2 = await OkJsonAsync(await FileFormAsync(HttpMethod.Post, url, AdminToken, new(), "LogoUrl", "logo2.png"));
            second = r2.GetProperty("logoUrl").GetString();
            second.ShouldNotBe(first);
            File.Exists(DiskPath(second!)).ShouldBeTrue();
            File.Exists(DiskPath(first!)).ShouldBeFalse();                       // the old one is gone
        }
        finally { Cleanup(first, second); }
    }

    [Fact]
    public async Task Staff_picture_is_replaced_removed_and_refused_when_it_is_not_a_picture()
    {
        var (id, _) = await AddLoginUserAsync(userRole.Receptionist);
        var token = ReceptionistToken(id);
        var url = $"/EditStaffProfile/MedicalStaff-edit-staff-information/{C.Id}";
        string? first = null, second = null;
        try
        {
            var r1 = await OkJsonAsync(await FileFormAsync(HttpMethod.Put, url, token, new(), "profileImage", "me1.png"));
            first = r1.GetProperty("profileImageUrl").GetString();
            File.Exists(DiskPath(first!)).ShouldBeTrue();

            var r2 = await OkJsonAsync(await FileFormAsync(HttpMethod.Put, url, token, new(), "profileImage", "me2.png"));
            second = r2.GetProperty("profileImageUrl").GetString();
            second.ShouldNotBe(first);
            File.Exists(DiskPath(first!)).ShouldBeFalse();
            File.Exists(DiskPath(second!)).ShouldBeTrue();

            // not a picture, too big, and "upload and remove" in one request are all refused; nothing changes
            Bad(await FileFormAsync(HttpMethod.Put, url, token, new(), "profileImage", "note.txt", contentType: "text/plain"));
            Bad(await FileFormAsync(HttpMethod.Put, url, token, new(), "profileImage", "big.png", Png(5 * 1024 * 1024)));
            Bad(await FileFormAsync(HttpMethod.Put, url, token, new() { ["RemoveProfileImage"] = "true" }, "profileImage", "both.png"));
            File.Exists(DiskPath(second!)).ShouldBeTrue();

            var removed = await OkJsonAsync(await FileFormAsync(HttpMethod.Put, url, token, new() { ["RemoveProfileImage"] = "true" }));
            removed.GetProperty("profileImageUrl").ValueKind.ShouldBe(JsonValueKind.Null);
            File.Exists(DiskPath(second!)).ShouldBeFalse();
        }
        finally { Cleanup(first, second); }
    }

    [Fact]
    public async Task Patient_picture_is_replaced_and_removed_and_the_files_follow()
    {
        var p = await RegisterVerifyLoginAsync();
        var url = $"/EditPatientProfile/patient-edit-patient-information/{C.Id}";
        string? first = null, second = null;
        try
        {
            var r1 = await OkJsonAsync(await FileFormAsync(HttpMethod.Put, url, p.Token, new(), "profileImage", "kid1.png"));
            first = r1.GetProperty("profileImageUrl").GetString();
            File.Exists(DiskPath(first!)).ShouldBeTrue();

            var r2 = await OkJsonAsync(await FileFormAsync(HttpMethod.Put, url, p.Token, new(), "profileImage", "kid2.png"));
            second = r2.GetProperty("profileImageUrl").GetString();
            second.ShouldNotBe(first);
            File.Exists(DiskPath(first!)).ShouldBeFalse();

            Bad(await FileFormAsync(HttpMethod.Put, url, p.Token, new(), "profileImage", "note.txt", contentType: "text/plain"));

            var removed = await OkJsonAsync(await FileFormAsync(HttpMethod.Put, url, p.Token, new() { ["RemoveProfileImage"] = "true" }));
            removed.GetProperty("profileImageUrl").ValueKind.ShouldBe(JsonValueKind.Null);
            File.Exists(DiskPath(second!)).ShouldBeFalse();
        }
        finally { Cleanup(first, second); }
    }

    // ---------- a super admin on tenant-only endpoints ----------

    [Fact]
    public async Task A_super_admin_has_no_center_so_the_tenant_feedback_endpoints_say_unauthorized()
    {
        var super = await SuperAdminLoginAsync();
        (await GetAsync($"/Feedback/get-my-feedbacks/{C.Id}?PageNumber=1&PageSize=10", super)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await PostAsync($"/Feedback/submit-feedback/{C.Id}", new { type = 1, subject = "From a super admin", message = "He has no center." }, super)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ---------- two salary requests at the same time ----------

    [Fact]
    public async Task Salary_requests_racing_for_the_same_doctor_and_month_leave_one_row_with_one_of_the_amounts()
    {
        var today = ClinicClock.Today;
        var url = $"/Salary/admin-set-doctor-salary/{C.Id}";
        var amounts = Enumerable.Range(1, 8).Select(i => i * 100m).ToArray();

        var results = await Task.WhenAll(amounts.Select(a =>
            SendAsync(HttpMethod.Put, url, AdminToken, new { doctorId = Doc.DoctorId, year = today.Year, month = today.Month, amount = a })));
        foreach (var r in results) await Ok(r);

        await using var db = Db();
        var rows = await db.DoctorSalaries.AsNoTracking()
            .Where(s => s.DoctorId == Doc.DoctorId && s.Year == today.Year && s.Month == today.Month).ToListAsync();
        rows.Count.ShouldBe(1);
        amounts.ShouldContain(rows[0].Amount);
    }
}
