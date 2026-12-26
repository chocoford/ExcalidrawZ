using System.Text.Json.Nodes;

namespace ExcalidrawZ.Storage.AI;

/// <summary>Client tool schemas. The domain-agent prompt is supplied by the service.</summary>
public static class AiToolCatalog
{
    public static JsonArray Create(bool edits, bool files)
    {
        JsonArray tools = [];
        Add("file_access_status", "Report the user's file and edit permissions.");
        Add("get_current_file", "Return the current file identity and canvas context.");
        Add("read_file", "Read elements in a drawing. Omit file_id to use the current canvas.", "file_id:string,query:string,ids:array,types:array,selected_only:boolean,frame_id:string,group_id:string,offset:integer,limit:integer");
        Add("read_canvas_image", "Read an image of the current drawing.", "scope:string");
        Add("list_libraries", "List available shape libraries.");
        Add("list_library_items", "List shapes in a library.", "library_id:string");
        Add("query_library_item", "Read an item to use in a drawing.", "library_id:string,item_id:string");
        Add("query_file_history", "List saved drawing checkpoints.", "file_id:string,limit:integer,ai_only:boolean");
        Add("datetime", "Get the current local date and time.");
        Add("calculator", "Evaluate an arithmetic expression with + - * / % ^ and parentheses.", "expression:string");
        Add("web_fetch", "Read a public HTTPS page after the user confirms its address.", "url:string", "url");
        Add("web_search", "Search the web for up-to-date information.", "query:string", "query");
        Add("final_answer", "Finish the turn with a user-facing answer.", "answer:string", "answer");
        if (files)
        {
            Add("list_groups", "List My Files folders and opaque identifiers.");
            Add("list_local_folders", "List linked storage folders.");
            Add("list_local_files", "List drawings in linked storage.", "folder_id:string");
            Add("list_all_files", "List drawings the user allowed this conversation to access.");
        }
        if (edits)
        {
            Add("adjust_elements", "Apply an atomic batch. Ops: add(elements), addLabeledShape(text,shape,x,y,width,height,style), update(id,patch), move(id,dx,dy), resize(id,width,height), delete(id), wrap(targetIds), createFrame(targetIds,name), setFrame(targetIds,frameId), connect(from,to), mermaid(definition), latex(latex,color).", "ops:array", "ops");
            Add("navigate_canvas", "Move the camera to elements or all elements.", "ids:array");
            Add("set_canvas_preferences", "Set drawing background, grid or view options.", "preferences:object", "preferences");
            Add("add_library_item_to_canvas", "Insert a saved shape library item.", "library_id:string,item_id:string", "library_id,item_id");
            Add("insert_math", "Insert a LaTeX formula.", "latex:string,color:string", "latex");
            Add("restore_file_history", "Restore a checkpoint after user confirmation.", "checkpoint_id:string", "checkpoint_id");
            Add("rename_file", "Rename the current drawing after user confirmation.", "name:string", "name");
            Add("export", "Open the native export sheet for the current drawing.", "format:string");
        }
        return tools;

        void Add(string name, string description, string properties = "", string required = "")
        {
            JsonObject fields = new();
            foreach (string pair in properties.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] parts = pair.Split(':'); JsonObject value = new() { ["type"] = parts[1] };
                if (parts[1] == "array") value["items"] = parts[0] == "ops" ? new JsonObject { ["type"] = "object" } : new JsonObject { ["type"] = "string" };
                fields[parts[0]] = value;
            }
            tools.Add(new JsonObject { ["name"] = name, ["description"] = description,
                ["parameters"] = new JsonObject { ["type"] = "object", ["properties"] = fields, ["required"] = new JsonArray(required.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()) } });
        }
    }
}
