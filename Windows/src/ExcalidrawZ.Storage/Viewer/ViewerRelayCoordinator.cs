using System.Text.Json;
using System.Text.RegularExpressions;

namespace ExcalidrawZ.Storage.Viewer;

/// <summary>App-wide most-recent editor selection, independent of any editor's process lifetime.</summary>
public sealed partial class ViewerRelayCoordinator
{
    private sealed class Editor(IViewerPeer peer)
    {
        internal IViewerPeer Peer { get; } = peer;
        internal string? Context;
        internal bool HasDrawing, Ready, Locked;
        internal long Focus;
    }
    private readonly List<Editor> editors = [];
    private Editor? active;
    private string? boundContext;
    private string availability = "";
    private bool ready;
    public string SessionId { get; } = Guid.NewGuid().ToString();
    public event Action<ViewerMessage>? Audience;
    public JsonElement Options { get; private set; } = JsonSerializer.SerializeToElement(new { followCamera = true, pointerVisible = true, pointerColor = "#ffa8a8" });
    public void SetAudienceReady(bool value)
    {
        ready = value; active?.Peer.Send(ViewerMessage.Create("stop", new { sessionId = SessionId }));
        boundContext = null; availability = "";
        if (ready) { Audience?.Invoke(new("options", Options)); Bind(); }
    }
    public void Receive(IViewerPeer peer, ViewerMessage message)
    {
        if (message.Kind == "activate") { Audience?.Invoke(ViewerMessage.Create("activate", new { })); peer.Send(ViewerMessage.Create("received", new { })); return; }
        Editor? editor = editors.FirstOrDefault(editor => ReferenceEquals(editor.Peer, peer));
        if (message.Kind == "hello")
        {
            if (editor is null)
            {
                editor = new(peer) { Focus = message.Payload.TryGetProperty("focusedAt", out var focus) && focus.TryGetInt64(out long ticks) ? ticks : 0 };
                if (editors.Count == 0 && message.Payload.TryGetProperty("options", out var options)) SetOptions(options);
                editors.Add(editor);
            }
            peer.Send(ViewerMessage.Create("welcome", new { sessionId = SessionId })); peer.Send(new("options", Options)); return;
        }
        if (editor is null) return;
        switch (message.Kind)
        {
            case "focus":
                editor.Focus = message.Payload.GetProperty("focusedAt").GetInt64(); Bind(); return;
            case "availability":
                editor.HasDrawing = message.Payload.GetProperty("hasDrawing").GetBoolean(); editor.Ready = message.Payload.GetProperty("ready").GetBoolean();
                editor.Context = message.Payload.GetProperty("contextId").GetString();
                editor.Locked = message.Payload.TryGetProperty("locked", out var locked) && locked.GetBoolean(); Bind(); return;
            case "options":
                SetOptions(message.Payload);
                foreach (var other in editors.Where(other => !ReferenceEquals(other.Peer, peer))) other.Peer.Send(new("options", Options)); return;
        }
        if (!ReferenceEquals(active, editor) || !ready || !editor.Ready || editor.Locked || boundContext is null) return;
        if (!Matches(message.Payload)) return;
        if (message.Kind is "scene" or "pointer" or "failed") Audience?.Invoke(message);
    }
    private void SetOptions(JsonElement value)
    {
        _ = value.GetProperty("followCamera").GetBoolean(); _ = value.GetProperty("pointerVisible").GetBoolean();
        if (!ColorPattern().IsMatch(value.GetProperty("pointerColor").GetString() ?? "")) throw new InvalidDataException("Invalid Viewer pointer color.");
        Options = value.Clone(); if (ready) Audience?.Invoke(new("options", Options));
    }
    public void Acknowledge(JsonElement frame) { if (Matches(frame)) active?.Peer.Send(new("ack", frame)); }
    private bool Matches(JsonElement value) => value.TryGetProperty("sessionId", out var session) && session.GetString() == SessionId &&
        value.TryGetProperty("contextId", out var context) && context.GetString() == boundContext;
    public void Disconnect(IViewerPeer peer)
    {
        editors.RemoveAll(editor => ReferenceEquals(editor.Peer, peer));
        if (ReferenceEquals(active?.Peer, peer)) { active = null; boundContext = null; availability = ""; }
        Bind();
    }
    private void Bind()
    {
        if (!ready) return;
        Editor? next = editors.OrderByDescending(editor => editor.Focus).FirstOrDefault();
        string? context = next is { HasDrawing: true, Ready: true, Locked: false } ? next.Context : null;
        string state = next?.Locked == true ? "locked" : context is not null ? "ready" : next?.HasDrawing == true ? "connecting" : "waiting";
        if (ReferenceEquals(active, next) && boundContext == context && availability == state) return;
        active?.Peer.Send(ViewerMessage.Create("stop", new { sessionId = SessionId }));
        active = next; boundContext = context; availability = state;
        Audience?.Invoke(ViewerMessage.Create("availability", new { state, contextId = context }));
        if (next is not null && context is not null) next.Peer.Send(ViewerMessage.Create("start", new { sessionId = SessionId, contextId = context }));
    }
    [GeneratedRegex("^#[0-9a-fA-F]{6}$", RegexOptions.CultureInvariant)] private static partial Regex ColorPattern();
}
