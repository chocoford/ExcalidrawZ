using System.Globalization;
using System.Text.Json.Nodes;

namespace ExcalidrawZ.App.ViewModels;

internal sealed record AIUsageTransaction(string Id, DateTimeOffset CreatedAt, double Amount, string Type, string? Reason, string? FileName, string? FileId)
{
    internal string FileLabel => !string.IsNullOrEmpty(FileName) ? FileName : !string.IsNullOrEmpty(FileId)
        ? AppText.Format("AiUsageFileId", FileId[..Math.Min(8, FileId.Length)])
        : AppText.Get("AiUsageUnknownFile");
    internal bool HasFileContext => !string.IsNullOrEmpty(FileName) || !string.IsNullOrEmpty(FileId);
    internal string Title => Type switch
    {
        "consume" => "AI Usage", "renewal" => "Renewal", "expiration" => "Expired",
        _ when !string.IsNullOrEmpty(Reason) => Reason,
        "purchase" => "Purchase", "promotion" => "Promotion", "refund" => "Refund",
        "subscribe" => "Subscription", "resubscribe" => "Resubscribed", "referral" => "Referral", "achievement" => "Achievement", _ => "AI Usage",
    };
}

internal sealed record AIUsagePage(IReadOnlyList<AIUsageTransaction> Transactions, int TotalCount)
{
    internal static AIUsagePage Parse(JsonObject response)
    {
        JsonObject data = response["data"] as JsonObject ?? response;
        var entries = data["transactions"] as JsonArray ?? response["data"] as JsonArray
            ?? throw new IOException(AppText.Get("TheAIActivityResponseContains_38f9aa1"));
        List<AIUsageTransaction> values = [];
        foreach (JsonObject row in entries.OfType<JsonObject>())
        {
            JsonObject? metadata = row["userMetadata"] as JsonObject;
            if (metadata is null && row["userMetadata"] is JsonValue encoded && encoded.TryGetValue<string>(out string? text))
            { try { metadata = JsonNode.Parse(text) as JsonObject; } catch (System.Text.Json.JsonException) { } }
            string? stamp = row["createdAt"]?.ToString();
            if (!DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var created)) throw new IOException(AppText.Get("TheAIActivityResponseContains_8184972"));
            if (!double.TryParse(row["amount"]?.ToString(), CultureInfo.InvariantCulture, out double amount) || !double.IsFinite(amount)) throw new IOException(AppText.Get("TheAIActivityResponseContains_65dc96f"));
            values.Add(new(row["id"]?.ToString() ?? $"{stamp}:{values.Count}", created, amount, row["type"]?.ToString() ?? "consume", row["reason"]?.ToString(), metadata?["fileName"]?.ToString(), metadata?["fileID"]?.ToString()));
        }
        int total = data["totalCount"]?.GetValue<int>() ?? response["totalCount"]?.GetValue<int>() ?? values.Count;
        return new(values, Math.Max(total, values.Count));
    }
}
