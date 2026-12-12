using System.Net;
using Microsoft.EntityFrameworkCore;
using Sehatak.Domain.Entities;
using Sehatak.Domain.Entities.TenantEntities;
using Sehatak.Domain.Enums;
using Sehatak.Domain.Enums.PaymentEnums;
using Sehatak.IntegrationTests.Infrastructure;
using Shouldly;

namespace Sehatak.IntegrationTests.Api;

/// <summary>
/// E2E batch 5 (part 1): online consultations over real HTTP.
/// patient requests -> doctor schedules it -> patient sends the transfer proof -> doctor confirms with a video link ->
/// the call happens -> doctor completes. Plus the ways it can be refused, rejected or cancelled.
/// </summary>
[Collection(SqlServerCollection.Name)]
public class ConsultationFlowTests(SqlServerFixture fx) : FlowTestBase(fx)
{
    private const string Link = "https://meet.example.com/room-4471";
    private int _receptionistId;
    private string PatientToken(PatientInfo p) => Token("Patient", C.Id, p.UserId);
    private static string InTwoDays => DateTime.UtcNow.AddDays(2).ToString("yyyy-MM-ddTHH:mm:ss");

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _receptionistId = await C.AddReceptionistAsync();
        await using var db = Db();
        await db.Doctors.Where(d => d.Id == Doc.DoctorId).ExecuteUpdateAsync(s => s.SetProperty(d => d.OnlineEnabled, true));
        db.ServicePrices.Add(new ServicePrice { ServiceName = "Online consultation", Price = 40m, Type = ServiceType.ConsultationCost });
        await db.SaveChangesAsync();
    }

    private static async Task Ok(HttpResponseMessage r) => r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
    private static void Rejected(HttpResponseMessage r) => ((int)r.StatusCode).ShouldBeInRange(400, 403);

    private Task<HttpResponseMessage> Request(PatientInfo p, int? subPatientId = null, int? doctorId = null) =>
        SendAsync(HttpMethod.Post, $"/Consultation/patient-request/{C.Id}/{doctorId ?? Doc.DoctorId}" + (subPatientId != null ? $"?subPatientId={subPatientId}" : ""), PatientToken(p));

    private Task<HttpResponseMessage> Schedule(int id, string? at = null, string? token = null) =>
        SendAsync(HttpMethod.Post, $"/Consultation/doctor-confirm-request/{C.Id}/{id}?scheduledAt={at ?? InTwoDays}", token ?? DoctorToken);

    private Task<HttpResponseMessage> PayProof(PatientInfo p, int id, object? body = null, int? subPatientId = null)
    {
        body ??= new { method = 3, type = 3, referenceNumber = "TRX-1001" };
        var form = new MultipartFormDataContent();
        foreach (var prop in body.GetType().GetProperties())
            form.Add(new StringContent(prop.GetValue(body)?.ToString() ?? ""), prop.Name);

        var url = $"/Consultation/patient-record-payment/{C.Id}/{id}" + (subPatientId != null ? $"?subPatientId={subPatientId}" : "");
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = form };
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", PatientToken(p));
        return Http.SendAsync(req);
    }
    private Task<HttpResponseMessage> Confirm(int paymentId, string? link = Link, string? token = null) =>
        SendAsync(HttpMethod.Post, $"/Consultation/doctor-confirm-payment/{C.Id}/{paymentId}", token ?? DoctorToken, new { videoLink = link });

    private Task<HttpResponseMessage> RejectPay(int paymentId, string? token = null) =>
        SendAsync(HttpMethod.Post, $"/Consultation/doctor-reject-payment/{C.Id}/{paymentId}", token ?? DoctorToken, new { reason = "reference not found" });

    private Task<HttpResponseMessage> Complete(int id, string? token = null) =>
        SendAsync(HttpMethod.Put, $"/Consultation/doctor-complete-consultation/{C.Id}/{id}", token ?? DoctorToken);

    private Task<HttpResponseMessage> PatientCancel(PatientInfo p, int id) =>
        SendAsync(HttpMethod.Put, $"/Consultation/patient-cancel/{C.Id}/{id}", PatientToken(p));

    private async Task<int> ConsultationIdAsync(PatientInfo p, int? doctorId = null)
    {
        await using var db = Db();
        return await db.Consultations.Where(c => c.PatientId == p.PatientId && c.DoctorId == (doctorId ?? Doc.DoctorId))
            .OrderByDescending(c => c.Id).Select(c => c.Id).FirstAsync();
    }

    private async Task<int> PaymentIdAsync(int consultationId)
    {
        await using var db = Db();
        return await db.Payments.Where(p => p.ConsultationId == consultationId).Select(p => p.Id).SingleAsync();
    }

    private async Task<ConsultationStatus> StatusAsync(int id)
    {
        await using var db = Db();
        return await db.Consultations.Where(c => c.Id == id).Select(c => c.Status).SingleAsync();
    }

    private async Task<int> ScheduledAsync(PatientInfo p)
    {
        await Ok(await Request(p));
        var id = await ConsultationIdAsync(p);
        await Ok(await Schedule(id));
        return id;
    }

    // ---------- the journey ----------

    [Fact]
    public async Task Request_schedule_pay_confirm_and_complete()
    {
        var p = await C.AddPatientAsync();

        await Ok(await Request(p));
        var id = await ConsultationIdAsync(p);
        (await StatusAsync(id)).ShouldBe(ConsultationStatus.Pending);

        await Ok(await Schedule(id));
        await using (var db1 = Db())
            (await db1.Consultations.SingleAsync(c => c.Id == id)).ScheduledAt.ShouldNotBeNull();
        (await db1Notifications(p)).ShouldBeGreaterThan(0);

        await Ok(await PayProof(p, id));
        var paymentId = await PaymentIdAsync(id);
        await using (var db2 = Db())
        {
            var pay = await db2.Payments.SingleAsync(x => x.Id == paymentId);
            pay.Status.ShouldBe(PaymentStatus.Pending);
            pay.Amount.ShouldBe(40m);
            pay.Type.ShouldBe(PaymentType.Consultation);
        }

        var pending = await OkJsonAsync(await GetAsync($"/Consultation/doctor-pending-payments/{C.Id}?PageNumber=1&PageSize=10", DoctorToken));
        JsonContains(pending, "TRX-1001").ShouldBeTrue(pending.ToString());
        (await GetAsync($"/Consultation/doctor-pending-payments/{C.Id}/{paymentId}", DoctorToken)).StatusCode.ShouldBe(HttpStatusCode.OK);

        await Ok(await Confirm(paymentId));
        (await StatusAsync(id)).ShouldBe(ConsultationStatus.Accepted);
        await using (var db3 = Db())
        {
            (await db3.Payments.SingleAsync(x => x.Id == paymentId)).Status.ShouldBe(PaymentStatus.Paid);
            (await db3.Notifications.AnyAsync(n => n.UserId == p.UserId && n.Message.Contains(Link))).ShouldBeTrue();
        }

        var scheduled = await OkJsonAsync(await GetAsync($"/Consultation/doctor-get-consultation/{C.Id}?PageNumber=1&PageSize=10", DoctorToken));
        scheduled.GetProperty("items").GetArrayLength().ShouldBe(1);

        var mine = await OkJsonAsync(await GetAsync($"/Consultation/patient-get-consultations/{C.Id}?status=Accepted&PageNumber=1&PageSize=10", PatientToken(p)));
        mine.GetProperty("items").GetArrayLength().ShouldBe(1);
        (await GetAsync($"/Consultation/patient-get-consultation/{C.Id}/{Doc.DoctorId}/{id}", PatientToken(p))).StatusCode.ShouldBe(HttpStatusCode.OK);

        await Ok(await Complete(id));
        (await StatusAsync(id)).ShouldBe(ConsultationStatus.Completed);
        Rejected(await Complete(id));                                              // once
    }

    private async Task<int> db1Notifications(PatientInfo p)
    {
        await using var db = Db();
        return await db.Notifications.CountAsync(n => n.UserId == p.UserId);
    }

    [Fact]
    public async Task A_rejected_payment_can_be_sent_again_and_then_confirmed()
    {
        var p = await C.AddPatientAsync();
        var id = await ScheduledAsync(p);
        await Ok(await PayProof(p, id, new { method = 3, type = 3, referenceNumber = "WRONG" }));
        var paymentId = await PaymentIdAsync(id);

        await Ok(await RejectPay(paymentId));
        await using (var db = Db())
            (await db.Payments.SingleAsync(x => x.Id == paymentId)).Status.ShouldBe(PaymentStatus.Failed);
        (await StatusAsync(id)).ShouldBe(ConsultationStatus.Pending);
        Rejected(await Confirm(paymentId));                                        // a failed payment cannot be confirmed

        await Ok(await PayProof(p, id, new { method = 3, type = 3, referenceNumber = "RIGHT" }));
        await Ok(await Confirm(paymentId));

        await using var db2 = Db();
        var pay = await db2.Payments.SingleAsync(x => x.ConsultationId == id);
        pay.Id.ShouldBe(paymentId);                                                // same row reused, no second payment
        pay.Status.ShouldBe(PaymentStatus.Paid);
        pay.ReferenceNumber.ShouldBe("RIGHT");
        (await StatusAsync(id)).ShouldBe(ConsultationStatus.Accepted);
    }

    [Fact]
    public async Task The_doctor_rejects_a_request_and_nothing_can_follow()
    {
        var p = await C.AddPatientAsync();
        await Ok(await Request(p));
        var id = await ConsultationIdAsync(p);

        await Ok(await SendAsync(HttpMethod.Post, $"/Consultation/doctor-reject-request/{C.Id}/{id}", DoctorToken, new { reason = "not available this week" }));

        (await StatusAsync(id)).ShouldBe(ConsultationStatus.Rejected);
        Rejected(await Schedule(id));
        Rejected(await PayProof(p, id));
        Rejected(await PatientCancel(p, id));
        Rejected(await SendAsync(HttpMethod.Post, $"/Consultation/doctor-reject-request/{C.Id}/{id}", DoctorToken, new { reason = "again" }));
        await Ok(await Request(p));                                                // a new request is allowed
    }

    // ---------- cancelling ----------

    [Fact]
    public async Task The_patient_cancels_only_before_paying()
    {
        var p = await C.AddPatientAsync();
        var q = await C.AddPatientAsync();
        var scheduled = await ScheduledAsync(p);                                   // scheduled but not paid yet: still cancellable

        Rejected(await PatientCancel(q, scheduled));                               // someone else's
        await Ok(await PatientCancel(p, scheduled));
        (await StatusAsync(scheduled)).ShouldBe(ConsultationStatus.Cancelled);
        Rejected(await PatientCancel(p, scheduled));                               // twice

        var paid = await ScheduledAsync(q);
        await Ok(await PayProof(q, paid));
        Rejected(await PatientCancel(q, paid));                                    // proof already sent
        (await StatusAsync(paid)).ShouldBe(ConsultationStatus.Pending);

        await Ok(await Confirm(await PaymentIdAsync(paid)));
        Rejected(await PatientCancel(q, paid));                                    // accepted
        (await StatusAsync(paid)).ShouldBe(ConsultationStatus.Accepted);
    }

    // ---------- rules ----------

    [Fact]
    public async Task A_request_needs_an_online_doctor_and_only_one_open_request()
    {
        var p = await C.AddPatientAsync();
        var offline = await C.AddDoctorAsync();                                    // OnlineEnabled is false by default

        Rejected(await Request(p, doctorId: offline.DoctorId));
        Rejected(await Request(p, doctorId: 99999));

        await Ok(await Request(p));
        Rejected(await Request(p));                                                // already has an open request with this doctor

        await using var db = Db();
        (await db.Consultations.CountAsync(c => c.PatientId == p.PatientId)).ShouldBe(1);
    }

    [Fact]
    public async Task Payment_needs_a_scheduled_consultation_a_reference_and_happens_once()
    {
        var p = await C.AddPatientAsync();
        await Ok(await Request(p));
        var id = await ConsultationIdAsync(p);

        Rejected(await PayProof(p, id));                                           // not scheduled yet
        await Ok(await Schedule(id));

        Rejected(await PayProof(p, id, new { method = 3, type = 3 }));             // a transfer without reference or receipt
        Rejected(await PayProof(p, id, new { method = 99, type = 3, referenceNumber = "X" }));
        await using (var db0 = Db())
            (await db0.Payments.CountAsync(x => x.ConsultationId == id)).ShouldBe(0);

        await Ok(await PayProof(p, id));
        Rejected(await PayProof(p, id));                                           // second proof while the first waits

        await using var db = Db();
        (await db.Payments.CountAsync(x => x.ConsultationId == id)).ShouldBe(1);
    }

    [Fact]
    public async Task Cash_needs_no_reference()
    {
        var p = await C.AddPatientAsync();
        var id = await ScheduledAsync(p);

        await Ok(await PayProof(p, id, new { method = 1, type = 3 }));
    }

    [Fact]
    public async Task Payment_cannot_be_taken_while_no_consultation_price_is_set()
    {
        var p = await C.AddPatientAsync();
        var id = await ScheduledAsync(p);
        await using (var db0 = Db())
            await db0.ServicePrices.Where(s => s.Type == ServiceType.ConsultationCost).ExecuteDeleteAsync();

        Rejected(await PayProof(p, id));
    }

    [Fact]
    public async Task Scheduling_rules()
    {
        var p = await C.AddPatientAsync();
        await Ok(await Request(p));
        var id = await ConsultationIdAsync(p);

        Rejected(await Schedule(id, at: DateTime.UtcNow.AddHours(-3).ToString("yyyy-MM-ddTHH:mm:ss")));   // in the past
        Rejected(await Schedule(999999));
        await Ok(await Schedule(id));
        Rejected(await Schedule(id));                                                                     // already scheduled
    }

    [Fact]
    public async Task Doctor_side_rules_confirm_link_owner_and_order()
    {
        var p = await C.AddPatientAsync();
        var id = await ScheduledAsync(p);
        await Ok(await PayProof(p, id));
        var paymentId = await PaymentIdAsync(id);
        var other = await C.AddDoctorAsync();
        var otherToken = Token("Doctor", C.Id, other.UserId);

        Rejected(await Complete(id));                                              // not accepted yet
        Rejected(await Confirm(paymentId, link: "javascript:alert(1)"));           // not a web link
        Rejected(await Confirm(paymentId, token: otherToken));                     // another doctor's consultation
        Rejected(await RejectPay(paymentId, token: otherToken));
        Rejected(await Confirm(999999));
        (await StatusAsync(id)).ShouldBe(ConsultationStatus.Pending);

        await Ok(await Confirm(paymentId));
        Rejected(await Confirm(paymentId));                                        // twice
        Rejected(await Complete(id, token: otherToken));                           // not the treating doctor
        (await StatusAsync(id)).ShouldBe(ConsultationStatus.Accepted);
    }

    // ---------- families and privacy ----------

    [Fact]
    public async Task A_parent_requests_for_a_child_and_a_stranger_cannot_see_or_pay_it()
    {
        var parent = await C.AddPatientAsync();
        var child = await C.AddSubPatientAsync(parent);
        var stranger = await C.AddPatientAsync();

        await Ok(await Request(parent, subPatientId: child.PatientId));
        var id = await ConsultationIdAsync(child);
        await Ok(await Schedule(id));

        Rejected(await Request(stranger, subPatientId: child.PatientId));
        Rejected(await PayProof(stranger, id));
        Rejected(await PayProof(parent, id));                                      // without naming the child it is not the parent's own
        var peek = await GetAsync($"/Consultation/patient-get-consultation/{C.Id}/{Doc.DoctorId}/{id}", PatientToken(stranger));
        if (peek.StatusCode == HttpStatusCode.OK)
            (await peek.Content.ReadAsStringAsync()).Trim().ShouldBeOneOf("", "null");   // nothing of the child's
        else if (peek.StatusCode == HttpStatusCode.NoContent)
            (await peek.Content.ReadAsStringAsync()).ShouldBeEmpty();                     // nothing at all
        else
            Rejected(peek);

        await Ok(await PayProof(parent, id, subPatientId: child.PatientId));

        var childList = await OkJsonAsync(await GetAsync(
            $"/Consultation/patient-get-consultations/{C.Id}?status=Pending&PageNumber=1&PageSize=10&subPatientId={child.PatientId}", PatientToken(parent)));
        childList.GetProperty("items").GetArrayLength().ShouldBe(1);
        var ownList = await OkJsonAsync(await GetAsync($"/Consultation/patient-get-consultations/{C.Id}?status=Pending&PageNumber=1&PageSize=10", PatientToken(parent)));
        ownList.GetProperty("items").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task Another_patient_never_sees_the_consultations_of_someone_else()
    {
        var p = await C.AddPatientAsync();
        var other = await C.AddPatientAsync();
        var id = await ScheduledAsync(p);

        var theirs = await OkJsonAsync(await GetAsync($"/Consultation/patient-get-consultations/{C.Id}?status=Pending&PageNumber=1&PageSize=10", PatientToken(other)));
        theirs.GetProperty("items").GetArrayLength().ShouldBe(0);
        Rejected(await PatientCancel(other, id));
    }

    // ---------- roles ----------

    [Fact]
    public async Task Each_consultation_step_belongs_to_one_role()
    {
        var p = await C.AddPatientAsync();
        await Ok(await Request(p));
        var id = await ConsultationIdAsync(p);
        var rec = ReceptionistToken(_receptionistId);

        (await SendAsync(HttpMethod.Post, $"/Consultation/patient-request/{C.Id}/{Doc.DoctorId}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await SendAsync(HttpMethod.Post, $"/Consultation/patient-request/{C.Id}/{Doc.DoctorId}", DoctorToken)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await SendAsync(HttpMethod.Post, $"/Consultation/patient-request/{C.Id}/{Doc.DoctorId}", rec)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        (await Schedule(id, token: PatientToken(p))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Schedule(id, token: rec)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Complete(id, token: PatientToken(p))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Confirm(1, token: PatientToken(p))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Confirm(1, token: rec)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await GetAsync($"/Consultation/doctor-pending-payments/{C.Id}?PageNumber=1&PageSize=10", PatientToken(p))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await PatientCancel(p, id)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
