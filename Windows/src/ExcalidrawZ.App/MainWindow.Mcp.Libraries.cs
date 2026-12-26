using System.Text.Json;
using System.Text.Json.Nodes;
using ExcalidrawZ.Domain.Libraries;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private JsonObject ReadMcpLibraries(string tool, JsonObject args)
    {
        var libraries = canvasLibraryStore.Load();
        if (tool == "list_libraries")
        {
            int limit = Math.Clamp(args["limit"]?.GetValue<int>() ?? 100, 1, 200);
            JsonArray entries = new(libraries.Take(limit).Select(library => (JsonNode)new JsonObject
            {
                ["id"] = library.Id.ToString(), ["name"] = library.Name, ["item_count"] = library.Document.Items.Count,
            }).ToArray());
            return new() { ["libraries"] = entries, ["returned"] = entries.Count };
        }

        Guid libraryId = Guid.Parse(RequiredAi(args, "library_id"));
        var source = libraries.FirstOrDefault(library => library.Id == libraryId) ?? throw new ArgumentException("Unknown library.");
        var items = source.Document.Items.Select((item, rank) => (Item: item, Rank: rank));
        if (tool == "query_library_item")
        {
            string id = RequiredAi(args, "item_id");
            var match = items.FirstOrDefault(entry => entry.Item.Id == id);
            if (match.Item is null) throw new ArgumentException("Unknown library item.");
            var result = McpLibraryItem(match.Item, match.Rank, verbose: true);
            result["library_id"] = libraryId.ToString();
            return result;
        }

        if (args["named_only"]?.GetValue<bool>() == true)
            items = items.Where(entry => entry.Item.Root.TryGetProperty("name", out var name) &&
                name.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(name.GetString()));
        int start = Math.Max(0, args["start_index"]?.GetValue<int>() ?? 0);
        int end = Math.Max(start, args["end_index"]?.GetValue<int>() ?? source.Document.Items.Count);
        bool verbose = args["verbose"]?.GetValue<bool>() ?? false;
        JsonArray resultItems = new(items.Skip(start).Take(end - start)
            .Select(entry => (JsonNode)McpLibraryItem(entry.Item, entry.Rank, verbose)).ToArray());
        return new()
        {
            ["library_id"] = libraryId.ToString(), ["library_name"] = source.Name,
            ["items"] = resultItems, ["returned"] = resultItems.Count,
        };
    }

    private static JsonObject McpLibraryItem(ExcalidrawLibraryItem item, int rank, bool verbose)
    {
        JsonObject result = new() { ["id"] = item.Id, ["name"] = item.Name, ["rank"] = rank };
        if (item.Root.TryGetProperty("status", out var status)) result["status"] = JsonNode.Parse(status.GetRawText());
        if (item.Root.TryGetProperty("created", out var created) && created.ValueKind == JsonValueKind.Number && created.TryGetInt64(out long milliseconds) &&
            milliseconds is >= -62135596800000 and <= 253402300799999)
            result["created_at"] = DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).ToString("O");
        if (verbose) result["elements"] = JsonNode.Parse(item.Elements.GetRawText());
        return result;
    }
}
