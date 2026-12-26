using ExcalidrawZ.Canvas.Bridge;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class CanvasInspectorBridgeTests
{
    [TestMethod]
    public void CanvasPreferenceCommandsUseNativeToJavaScriptDirection()
    {
        BridgeMessage request = BridgeMessage.Create(
            BridgeEvents.RequestCanvasPreferences,
            new { });
        BridgeMessage update = BridgeMessage.Create(
            BridgeEvents.SetCanvasPreferences,
            new { preferences = new { gridModeEnabled = true } });

        Assert.IsNotNull(BridgeJsonCodec.Serialize(request, BridgeDirection.NativeToJavaScript));
        Assert.IsNotNull(BridgeJsonCodec.Serialize(update, BridgeDirection.NativeToJavaScript));
        Assert.ThrowsExactly<ArgumentException>(() =>
            BridgeJsonCodec.Serialize(update, BridgeDirection.JavaScriptToNative));
    }

    [TestMethod]
    public void CanvasPreferencesChangedRequiresObjectPayload()
    {
        BridgeMessage valid = BridgeMessage.Create(
            BridgeEvents.CanvasPreferencesChanged,
            new { preferences = new { viewBackgroundColor = "#ffffff" } });
        BridgeMessage invalid = BridgeMessage.Create(
            BridgeEvents.CanvasPreferencesChanged,
            new { preferences = "invalid" });

        Assert.IsNotNull(BridgeJsonCodec.Serialize(valid, BridgeDirection.JavaScriptToNative));
        Assert.ThrowsExactly<ArgumentException>(() =>
            BridgeJsonCodec.Serialize(invalid, BridgeDirection.JavaScriptToNative));
    }

    [TestMethod]
    public void DrawingSettingsRoundTripUsesObjectPayloads()
    {
        BridgeMessage update = BridgeMessage.Create(
            BridgeEvents.SetDrawingSettings,
            new { settings = new { currentItemStrokeColor = "#e03131" } });
        BridgeMessage changed = BridgeMessage.Create(
            BridgeEvents.DrawingSettingsChanged,
            new { settings = new { currentItemBackgroundColor = "transparent" } });

        Assert.IsNotNull(BridgeJsonCodec.Serialize(update, BridgeDirection.NativeToJavaScript));
        Assert.IsNotNull(BridgeJsonCodec.Serialize(changed, BridgeDirection.JavaScriptToNative));
        Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(
            BridgeMessage.Create(BridgeEvents.SetDrawingSettings, new { settings = "invalid" }),
            BridgeDirection.NativeToJavaScript));
    }

    [TestMethod]
    public void CanvasSearchRoundTripRequiresCorrelation()
    {
        BridgeMessage request = BridgeMessage.Create(
            BridgeEvents.Search,
            new { query = "frame", caseSensitive = true });
        BridgeMessage response = BridgeMessage.Create(
            BridgeEvents.SearchResults,
            new { results = Array.Empty<object>() },
            request.MessageId);
        BridgeMessage missingCorrelation = BridgeMessage.Create(
            BridgeEvents.SearchResults,
            new { results = Array.Empty<object>() });

        Assert.IsNotNull(BridgeJsonCodec.Serialize(request, BridgeDirection.NativeToJavaScript));
        Assert.IsNotNull(BridgeJsonCodec.Serialize(response, BridgeDirection.JavaScriptToNative));
        Assert.ThrowsExactly<ArgumentException>(() =>
            BridgeJsonCodec.Serialize(missingCorrelation, BridgeDirection.JavaScriptToNative));
    }

    [TestMethod]
    public void SearchFocusAndClearCommandsValidate()
    {
        Assert.IsNotNull(BridgeJsonCodec.Serialize(
            BridgeMessage.Create(BridgeEvents.FocusSearchResult, new { elementId = "element-1" }),
            BridgeDirection.NativeToJavaScript));
        Assert.IsNotNull(BridgeJsonCodec.Serialize(
            BridgeMessage.Create(BridgeEvents.ClearSearch, new { }),
            BridgeDirection.NativeToJavaScript));
    }

    [TestMethod]
    public void SearchRequestedOnlyTravelsFromJavaScriptToNative()
    {
        BridgeMessage message = BridgeMessage.Create(BridgeEvents.SearchRequested, new { });
        Assert.IsNotNull(BridgeJsonCodec.Serialize(message, BridgeDirection.JavaScriptToNative));
        Assert.ThrowsExactly<ArgumentException>(() =>
            BridgeJsonCodec.Serialize(message, BridgeDirection.NativeToJavaScript));
    }
}
