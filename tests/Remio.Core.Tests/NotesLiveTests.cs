using System.Text.Json;
using Remio.Core.Net;
using Remio.Core.Notes;
using Remio.Core.Sync;
using Xunit;

namespace Remio.Core.Tests;

/// Against the local test server only: runs when tests/local-server.example.json and the server are there.
public class NotesLiveTests
{
    private sealed class MemoryTokens : ITokenStore
    {
        private Tokens? _tokens;
        public Tokens? Load() => _tokens;
        public void Save(Tokens? tokens) => _tokens = tokens;
    }

    private static async Task<ApiClient?> SignIn()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "../../../../local-server.example.json");
        if (!File.Exists(file)) return null;
        var root = JsonDocument.Parse(File.ReadAllText(file)).RootElement;
        var api = new ApiClient(new Uri("http://localhost:3000"), new MemoryTokens());
        try
        {
            await api.LoginAsync(root.GetProperty("email").GetString()!, root.GetProperty("password").GetString()!,
                new DeviceInfo("test", "windows", "0.1.0"));
        }
        catch (ApiException e) when (e.Failure == ApiFailure.Network) { return null; }
        return api;
    }

    /// Runs the session's work one piece at a time, as the UI thread does in the app.
    private static Func<Action, Task> Serial(object gate) => work =>
    {
        lock (gate) work();
        return Task.CompletedTask;
    };

    private static async Task Until(object gate, Func<bool> done)
    {
        for (var i = 0; i < 200; i++)
        {
            lock (gate) if (done()) return;
            await Task.Delay(50);
        }
        Assert.Fail("timed out");
    }

    [Fact]
    public async Task TwoClientsShareANote()
    {
        if (await SignIn() is not { } api) return;
        var collection = Uuid7.New();
        var note = Uuid7.New();
        await api.CreateCollectionAsync(collection, "Test notes", null, "a0");
        try
        {
            await api.CreateNodeAsync(note, collection, null, "note", "Test", "a0");
            var tree = new NoteTree(await api.NotesTreeAsync());
            Assert.Contains(tree.Notes(collection), n => n.Id == note);

            var gate = new object();
            (HocuspocusSession, NoteSocket, YDoc) Open()
            {
                var doc = new YDoc();
                var socket = new NoteSocket(api, Serial(gate));
                var session = new HocuspocusSession(note, doc, new("Test", "#0067c0"), socket.Send);
                socket.Start(session);
                return (session, socket, doc);
            }

            var (a, socketA, docA) = Open();
            var (b, socketB, docB) = Open();
            await Until(gate, () => a.State.Synced && b.State.Synced);
            lock (gate)
            {
                docA.InsertElement([], 0, "paragraph");
                docA.InsertTextNode([0], 0);
                docA.InsertText([0, 0], 0, "Ahoj z Windows");
                a.Flush();
            }
            await Until(gate, () => docB.Read().Any(n => n.Text == "Ahoj z Windows") && !a.State.Saving && !a.State.Dirty);
            await socketA.StopAsync();
            await socketB.StopAsync();

            // the server kept it
            var (c, socketC, docC) = Open();
            await Until(gate, () => c.State.Synced);
            lock (gate) Assert.Equal("Ahoj z Windows", docC.Read()[0].Text);
            await socketC.StopAsync();
        }
        finally { await api.DeleteCollectionAsync(collection); }
    }
}
