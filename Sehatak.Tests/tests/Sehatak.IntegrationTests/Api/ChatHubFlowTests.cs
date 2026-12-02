using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Threading.Channels;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Sehatak.Domain.Enums;
using Sehatak.IntegrationTests.Infrastructure;
using Shouldly;

namespace Sehatak.IntegrationTests.Api;

/// <summary>
/// The staff chat over a REAL SignalR connection (negotiate, token in the query string, long polling through the in-memory
/// server) together with the REST history endpoints. The older hub tests call the hub class directly with a fake context;
/// these go through the whole pipeline: authentication, the policy, the user-id provider and the JSON protocol.
/// The client side is a small hand-written implementation of the SignalR JSON protocol over long polling, so the tests
/// do not depend on the version of the Microsoft.AspNetCore.SignalR.Client package (the API pins SignalR.Common 10.x on net8).
/// </summary>
[Collection(SqlServerCollection.Name)]
public class ChatHubFlowTests(SqlServerFixture fx) : FlowTestBase(fx)
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(800);

    private readonly List<Probe> _probes = new();
    private readonly List<int> _otherCenters = new();
    private int _a, _b, _c;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _a = await C.AddReceptionistAsync();
        _b = await C.AddReceptionistAsync();
        _c = await C.AddLabTechnicianAsync();
    }

    public override async Task DisposeAsync()
    {
        foreach (var p in _probes) await p.DisposeAsync();
        foreach (var id in _otherCenters) await Fx.Harness.DropTenantAsync(id);
        await base.DisposeAsync();
    }

    /// <summary>
    /// A minimal SignalR client: negotiate, long polling, JSON protocol (messages end with 0x1E).
    /// Invocation = type 1, completion = type 3 (with "error" when the hub threw), close = type 7, ping = type 6.
    /// </summary>
    private sealed class RawHubConnection(HttpClient http, string token) : IAsyncDisposable
    {
        private const char Sep = '\u001e';
        private readonly Dictionary<string, Action<JsonElement>> _handlers = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _pending = new();
        private readonly TaskCompletionSource _handshake = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationTokenSource _cts = new();
        private string _id = "";
        private int _next;
        private Task? _poller;
        private volatile bool _closed;
        private string? _closeReason;

        private string Url() => $"/hubs/chat?id={Uri.EscapeDataString(_id)}&access_token={Uri.EscapeDataString(token)}";

        public void On(string name, Action<JsonElement> handler) => _handlers[name] = handler;

        public async Task StartAsync()
        {
            var neg = await http.PostAsync($"/hubs/chat/negotiate?negotiateVersion=1&access_token={Uri.EscapeDataString(token)}", null);
            if (!neg.IsSuccessStatusCode) throw new HttpRequestException($"Negotiate refused: {(int)neg.StatusCode}", null, neg.StatusCode);
            using var doc = JsonDocument.Parse(await neg.Content.ReadAsStringAsync());
            _id = doc.RootElement.TryGetProperty("connectionToken", out var t) ? t.GetString()! : doc.RootElement.GetProperty("connectionId").GetString()!;

            // the first poll of a new connection is answered at once (200, no content)
            var first = await http.GetAsync(Url());
            first.EnsureSuccessStatusCode();
            Handle(await first.Content.ReadAsStringAsync());

            var hs = await http.PostAsync(Url(), new StringContent("{\"protocol\":\"json\",\"version\":1}" + Sep, Encoding.UTF8, "text/plain"));
            hs.EnsureSuccessStatusCode();
            _poller = Task.Run(PollLoop);
            await _handshake.Task.WaitAsync(Wait);
        }

        private async Task PollLoop()
        {
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    var res = await http.GetAsync(Url(), _cts.Token);
                    if (res.StatusCode == HttpStatusCode.NoContent || !res.IsSuccessStatusCode) break;
                    Handle(await res.Content.ReadAsStringAsync(_cts.Token));
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _closeReason = ex.Message; }
            finally { Fail(_closeReason ?? "Connection closed."); }
        }

        private void Fail(string reason)
        {
            _closed = true;
            _handshake.TrySetException(new HubException(reason));
            foreach (var p in _pending.Values) p.TrySetException(new HubException(reason));
        }

        private void Handle(string body)
        {
            foreach (var frame in body.Split(Sep, StringSplitOptions.RemoveEmptyEntries))
            {
                using var doc = JsonDocument.Parse(frame);
                var root = doc.RootElement;
                if (!_handshake.Task.IsCompleted)
                {
                    if (root.TryGetProperty("error", out var he)) _handshake.TrySetException(new HubException("Handshake refused: " + he.GetString()));
                    else _handshake.TrySetResult();
                    continue;
                }
                switch (root.GetProperty("type").GetInt32())
                {
                    case 1:
                        if (_handlers.TryGetValue(root.GetProperty("target").GetString()!, out var handler))
                            handler(root.GetProperty("arguments")[0].Clone());
                        break;
                    case 3:
                        if (_pending.TryRemove(root.GetProperty("invocationId").GetString()!, out var tcs))
                        {
                            if (root.TryGetProperty("error", out var err)) tcs.TrySetException(new HubException(err.GetString()));
                            else tcs.TrySetResult(root.TryGetProperty("result", out var r) ? r.Clone() : default);
                        }
                        break;
                    case 7:
                        _closeReason = "The server closed the connection: " + (root.TryGetProperty("error", out var ce) ? ce.GetString() : "no reason");
                        Fail(_closeReason);
                        break;
                }
            }
        }

        public async Task InvokeAsync(string target, params object[] args)
        {
            if (_closed) throw new InvalidOperationException("The connection is not active. " + _closeReason);
            var id = Interlocked.Increment(ref _next).ToString();
            var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = tcs;
            var message = JsonSerializer.Serialize(new { type = 1, invocationId = id, target, arguments = args }) + Sep;
            (await http.PostAsync(Url(), new StringContent(message, Encoding.UTF8, "text/plain"))).EnsureSuccessStatusCode();
            await tcs.Task.WaitAsync(Wait);
        }

        public async Task StopAsync()
        {
            if (_id.Length == 0) return;
            try { await http.DeleteAsync(Url()); } catch { /* already gone */ }
            _cts.Cancel();
            _closed = true;
            if (_poller != null) { try { await _poller.WaitAsync(TimeSpan.FromSeconds(5)); } catch { } }
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync();
            http.Dispose();
        }
    }

    /// <summary>One connected client that records every event it receives.</summary>
    private sealed class Probe(RawHubConnection connection) : IAsyncDisposable
    {
        public RawHubConnection Connection { get; } = connection;
        private readonly Channel<(string Name, JsonElement Payload)> _events = Channel.CreateUnbounded<(string, JsonElement)>();
        public readonly ConcurrentQueue<string> Seen = new();

        public static readonly string[] Names =
            { "ReceiveMessage", "MessageSent", "UserTyping", "UserStoppedTyping", "MessageRead", "MessageDeleted", "UserOnline", "UserOffline" };

        public void Listen()
        {
            foreach (var name in Names)
                Connection.On(name, payload => { Seen.Enqueue(name); _events.Writer.TryWrite((name, payload)); });
        }

        /// <summary>The next event with this name (other events are skipped).</summary>
        public async Task<JsonElement> NextAsync(string name)
        {
            using var cts = new CancellationTokenSource(Wait);
            try
            {
                while (true)
                {
                    var e = await _events.Reader.ReadAsync(cts.Token);
                    if (e.Name == name) return e.Payload.Clone();
                }
            }
            catch (OperationCanceledException)
            {
                throw new ShouldAssertException($"No '{name}' event arrived within {Wait.TotalSeconds}s. Seen: {string.Join(", ", Seen)}");
            }
        }

        /// <summary>True when no event with this name arrives during a short quiet period.</summary>
        public async Task<bool> StaysQuietAsync(string name)
        {
            using var cts = new CancellationTokenSource(Quiet);
            try
            {
                while (true)
                {
                    var e = await _events.Reader.ReadAsync(cts.Token);
                    if (e.Name == name) return false;
                }
            }
            catch (OperationCanceledException) { return true; }
        }

        public async ValueTask DisposeAsync()
        {
            try { await Connection.DisposeAsync(); } catch { /* already closed */ }
        }
    }

    private RawHubConnection Build(string token) => new(Api.NewClient(), token);

    private async Task<Probe> ConnectAsync(string token)
    {
        var probe = new Probe(Build(token));
        probe.Listen();
        _probes.Add(probe);
        await probe.Connection.StartAsync();
        return probe;
    }

    private async Task<TestCenter> NewOtherCenterAsync()
    {
        var other = await Fx.Harness.CreateCenterAsync();
        _otherCenters.Add(other.Id);
        return other;
    }

    private string Rec(int id) => ReceptionistToken(id);
    private string Lab(int id) => Token("LabTechnician", C.Id, id);

    private async Task<List<(int Id, string Message, bool IsDeleted, bool IsRead)>> ConversationAsync(string token, int me, int other)
    {
        var json = await OkJsonAsync(await GetAsync($"/Chat/conversation/{C.Id}/{other}", token));
        return json.EnumerateArray().Select(m => (m.GetProperty("id").GetInt32(), m.GetProperty("message").GetString()!,
            m.GetProperty("isDeleted").GetBoolean(), m.GetProperty("isRead").GetBoolean())).ToList();
    }

    // ---------- the whole life of one message ----------

    [Fact]
    public async Task A_message_is_delivered_live_stored_read_and_deleted_and_the_history_follows()
    {
        var a = await ConnectAsync(Rec(_a));
        var b = await ConnectAsync(Rec(_b));

        await a.Connection.InvokeAsync("SendMessage", _b, "  Hello Basel  ");

        var received = await b.NextAsync("ReceiveMessage");
        received.GetProperty("message").GetString().ShouldBe("Hello Basel");      // trimmed
        received.GetProperty("senderId").GetInt32().ShouldBe(_a);
        received.GetProperty("receiverId").GetInt32().ShouldBe(_b);
        var id = received.GetProperty("id").GetInt32();
        (await a.NextAsync("MessageSent")).GetProperty("id").GetInt32().ShouldBe(id);

        // stored, unread
        await using (var db = Db())
        {
            var row = await db.Chats.AsNoTracking().SingleAsync(c => c.Id == id);
            row.SenderId.ShouldBe(_a);
            row.IsRead.ShouldBeFalse();
        }

        // the receiver's inbox shows it with one unread
        var inbox = await OkJsonAsync(await GetAsync($"/Chat/inbox/{C.Id}", Rec(_b)));
        var entry = inbox.EnumerateArray().Single(x => x.GetProperty("otherUserId").GetInt32() == _a);
        entry.GetProperty("unreadCount").GetInt32().ShouldBe(1);
        entry.GetProperty("lastMessage").GetString().ShouldBe("Hello Basel");

        // read: only the sender is told, and the unread count drops to zero
        await b.Connection.InvokeAsync("MarkAsRead", id);
        (await a.NextAsync("MessageRead")).GetProperty("messageId").GetInt32().ShouldBe(id);
        var afterRead = await OkJsonAsync(await GetAsync($"/Chat/inbox/{C.Id}", Rec(_b)));
        afterRead.EnumerateArray().Single(x => x.GetProperty("otherUserId").GetInt32() == _a).GetProperty("unreadCount").GetInt32().ShouldBe(0);
        (await ConversationAsync(Rec(_a), _a, _b)).Single().IsRead.ShouldBeTrue();

        // delete: both are told, and the history shows the deleted placeholder instead of the text
        await a.Connection.InvokeAsync("DeleteMessage", id);
        (await a.NextAsync("MessageDeleted")).GetProperty("messageId").GetInt32().ShouldBe(id);
        (await b.NextAsync("MessageDeleted")).GetProperty("messageId").GetInt32().ShouldBe(id);
        var history = await ConversationAsync(Rec(_b), _b, _a);
        history.Single().IsDeleted.ShouldBeTrue();
        history.Single().Message.ShouldNotContain("Hello Basel");
    }

    [Fact]
    public async Task A_message_to_a_person_who_is_offline_waits_for_him_in_the_history()
    {
        var a = await ConnectAsync(Rec(_a));
        await a.Connection.InvokeAsync("SendMessage", _b, "See you tomorrow");
        await a.NextAsync("MessageSent");

        var history = await ConversationAsync(Rec(_b), _b, _a);
        history.Single().Message.ShouldBe("See you tomorrow");
        history.Single().IsRead.ShouldBeFalse();

        // when he comes online later he can read it
        var b = await ConnectAsync(Rec(_b));
        await b.Connection.InvokeAsync("MarkAsRead", history.Single().Id);
        (await a.NextAsync("MessageRead")).GetProperty("messageId").GetInt32().ShouldBe(history.Single().Id);
    }

    [Fact]
    public async Task Different_staff_roles_can_talk_to_each_other()
    {
        var doctor = await ConnectAsync(DoctorToken);
        var lab = await ConnectAsync(Lab(_c));
        await lab.Connection.InvokeAsync("SendMessage", Doc.UserId, "Results are ready");
        (await doctor.NextAsync("ReceiveMessage")).GetProperty("message").GetString().ShouldBe("Results are ready");

        var admin = await ConnectAsync(AdminToken);
        await doctor.Connection.InvokeAsync("SendMessage", C.AdminUserId, "Need the report");
        (await admin.NextAsync("ReceiveMessage")).GetProperty("senderId").GetInt32().ShouldBe(Doc.UserId);
    }

    // ---------- typing ----------

    [Fact]
    public async Task Typing_signals_reach_only_the_person_they_are_for()
    {
        var a = await ConnectAsync(Rec(_a));
        var b = await ConnectAsync(Rec(_b));
        var other = await ConnectAsync(Lab(_c));

        await a.Connection.InvokeAsync("Typing", _b);
        (await b.NextAsync("UserTyping")).GetProperty("userId").GetString().ShouldBe(_a.ToString());
        await a.Connection.InvokeAsync("StopTyping", _b);
        (await b.NextAsync("UserStoppedTyping")).GetProperty("userId").GetString().ShouldBe(_a.ToString());

        (await other.StaysQuietAsync("UserTyping")).ShouldBeTrue();
        (await a.StaysQuietAsync("UserTyping")).ShouldBeTrue();
    }

    // ---------- refusals ----------

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task An_empty_message_is_refused_and_nothing_is_stored(string text)
    {
        var a = await ConnectAsync(Rec(_a));
        var ex = await Should.ThrowAsync<HubException>(() => a.Connection.InvokeAsync("SendMessage", _b, text));
        ex.Message.ShouldContain("Message is empty");
        await using var db = Db();
        (await db.Chats.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task A_message_over_two_thousand_characters_to_yourself_or_to_a_stranger_is_refused()
    {
        var a = await ConnectAsync(Rec(_a));
        (await Should.ThrowAsync<HubException>(() => a.Connection.InvokeAsync("SendMessage", _b, new string('x', 2001)))).Message.ShouldContain("too long");
        await a.Connection.InvokeAsync("SendMessage", _b, new string('x', 2000));               // exactly the limit is fine
        (await Should.ThrowAsync<HubException>(() => a.Connection.InvokeAsync("SendMessage", _a, "me"))).Message.ShouldContain("yourself");
        (await Should.ThrowAsync<HubException>(() => a.Connection.InvokeAsync("SendMessage", 99999999, "who?"))).Message.ShouldContain("Receiver not found");

        // a switched-off colleague cannot be written to either
        var off = await C.AddReceptionistAsync(active: false);
        (await Should.ThrowAsync<HubException>(() => a.Connection.InvokeAsync("SendMessage", off, "hi"))).Message.ShouldContain("Receiver not found");
    }

    [Fact]
    public async Task Only_the_receiver_can_mark_as_read_and_only_the_sender_can_delete()
    {
        var a = await ConnectAsync(Rec(_a));
        var b = await ConnectAsync(Rec(_b));
        await a.Connection.InvokeAsync("SendMessage", _b, "private");
        var id = (await b.NextAsync("ReceiveMessage")).GetProperty("id").GetInt32();

        (await Should.ThrowAsync<HubException>(() => a.Connection.InvokeAsync("MarkAsRead", id))).Message.ShouldContain("Message not found");
        (await Should.ThrowAsync<HubException>(() => b.Connection.InvokeAsync("DeleteMessage", id))).Message.ShouldContain("Message not found");
        (await Should.ThrowAsync<HubException>(() => b.Connection.InvokeAsync("MarkAsRead", 99999999))).Message.ShouldContain("Message not found");

        await using var db = Db();
        var row = await db.Chats.AsNoTracking().SingleAsync(c => c.Id == id);
        row.IsRead.ShouldBeFalse();
        row.IsDeleted.ShouldBeFalse();
    }

    // ---------- who may connect ----------

    [Fact]
    public async Task Patients_and_anonymous_callers_cannot_open_the_chat()
    {
        var patient = await RegisterVerifyLoginAsync();
        var noToken = new Probe(Build(""));
        var asPatient = new Probe(Build(patient.Token));
        _probes.Add(noToken);
        _probes.Add(asPatient);

        await Should.ThrowAsync<HttpRequestException>(() => noToken.Connection.StartAsync());
        await Should.ThrowAsync<HttpRequestException>(() => asPatient.Connection.StartAsync());
    }

    // ---------- presence ----------

    [Fact]
    public async Task Online_is_announced_for_the_first_connection_and_offline_only_after_the_last_one_closes()
    {
        var watcher = await ConnectAsync(Rec(_b));

        var first = await ConnectAsync(Rec(_a));
        (await watcher.NextAsync("UserOnline")).GetString().ShouldBe(_a.ToString());

        var second = await ConnectAsync(Rec(_a));                                   // a second tab of the same user
        (await watcher.StaysQuietAsync("UserOnline")).ShouldBeTrue();

        await first.Connection.StopAsync();                                         // one tab closes: still online
        (await watcher.StaysQuietAsync("UserOffline")).ShouldBeTrue();

        await second.Connection.StopAsync();                                        // the last one closes
        (await watcher.NextAsync("UserOffline")).GetString().ShouldBe(_a.ToString());
    }

    // ---------- center isolation ----------

    [Fact]
    public async Task A_user_of_another_center_with_the_same_id_never_receives_this_centers_messages()
    {
        var other = await NewOtherCenterAsync();

        // a real sender in the other center, whose numeric id is made equal to this center's "_a" when possible
        var otherSender = await other.AddReceptionistAsync();
        for (var i = 0; i < 30 && otherSender < _a; i++) otherSender = await other.AddReceptionistAsync();
        var otherPeer = await other.AddReceptionistAsync();

        var mine = await ConnectAsync(Rec(_a));
        var stranger = await ConnectAsync(Token("Receptionist", other.Id, otherSender));
        var strangerPeer = await ConnectAsync(Token("Receptionist", other.Id, otherPeer));

        await stranger.Connection.InvokeAsync("SendMessage", otherPeer, "other center only");
        (await strangerPeer.NextAsync("ReceiveMessage")).GetProperty("message").GetString().ShouldBe("other center only");

        // nobody of this center hears anything, even if one of them has the very same numeric id as the sender
        (await mine.StaysQuietAsync("ReceiveMessage")).ShouldBeTrue();
        (await mine.StaysQuietAsync("MessageSent")).ShouldBeTrue();

        // and this center's history has nothing of it
        await using var db = Db();
        (await db.Chats.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task A_message_written_in_this_center_is_not_visible_in_the_other_centers_history()
    {
        var other = await NewOtherCenterAsync();
        var a = await ConnectAsync(Rec(_a));
        await a.Connection.InvokeAsync("SendMessage", _b, "inside only");
        await a.NextAsync("MessageSent");

        await using var otherDb = Fx.Harness.Tenant(other.Id);
        (await otherDb.Chats.CountAsync()).ShouldBe(0);
    }

    // ---------- the REST side: search and roles ----------

    [Fact]
    public async Task Staff_search_finds_active_colleagues_by_name_and_never_the_caller_or_switched_off_users()
    {
        var off = await C.AddReceptionistAsync(active: false);
        await using (var db = Db())
        {
            (await db.Users.SingleAsync(u => u.Id == _b)).firstName = "Basel" + Guid.NewGuid().ToString("N")[..6];
            (await db.Users.SingleAsync(u => u.Id == off)).firstName = "Basel" + Guid.NewGuid().ToString("N")[..6];
            await db.SaveChangesAsync();
        }

        var json = await OkJsonAsync(await GetAsync($"/Chat/search/{C.Id}?term=Basel", Rec(_a)));
        var ids = json.EnumerateArray().Select(x => x.GetProperty("userId").GetInt32()).ToList();
        ids.ShouldContain(_b);
        ids.ShouldNotContain(off);
        ids.ShouldNotContain(_a);

        // the term is required by the endpoint: an empty one is refused (the service itself would list everyone)
        (await GetAsync($"/Chat/search/{C.Id}?term=", Rec(_a))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_chat_history_endpoints_are_for_medical_staff_only()
    {
        var p = await RegisterVerifyLoginAsync();
        foreach (var url in new[] { $"/Chat/inbox/{C.Id}", $"/Chat/conversation/{C.Id}/{_b}", $"/Chat/search/{C.Id}?term=a" })
        {
            (await GetAsync(url)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await GetAsync(url, p.Token)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await GetAsync(url, Rec(_a))).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
    }
}
