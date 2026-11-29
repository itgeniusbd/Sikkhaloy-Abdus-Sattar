using System.Text.Json.Nodes;

namespace Sikkhaloy.Shared.Agent;

/// <summary>
/// Turns an inline-edited photo routine (<see cref="AgentRoutineEditor"/>) back into draft arguments. Used by the
/// server (to store the normalized arguments of a card) and by the panel (to re-propose after an edit), so both always
/// agree on the format. The server validates every id again on re-propose.
/// </summary>
public static class AgentRoutineArgs
{
    public const string PhotoSource = "photo";

    public static string Build(AgentRoutineEditor editor) => BuildObject(editor).ToJsonString();

    public static JsonObject BuildObject(AgentRoutineEditor editor)
    {
        JsonObject args;
        try
        {
            args = JsonNode.Parse(string.IsNullOrWhiteSpace(editor.BaseArgsJson) ? "{}" : editor.BaseArgsJson) as JsonObject ?? new JsonObject();
        }
        catch (System.Text.Json.JsonException)
        {
            args = new JsonObject();
        }
        args["source"] = PhotoSource;
        if (!string.IsNullOrWhiteSpace(editor.Name))
            args["name"] = editor.Name.Trim();
        args.Remove("entries");
        args.Remove("cells");
        if (string.Equals(editor.Kind, "exam", StringComparison.OrdinalIgnoreCase))
        {
            var entries = new JsonArray();
            foreach (var it in editor.Items)
            {
                var o = new JsonObject
                {
                    ["date"] = it.Date ?? "",
                    ["start"] = it.Start ?? "",
                    ["end"] = it.End ?? "",
                    ["class"] = it.ClassText ?? "",
                    ["subject"] = it.SubjectText ?? ""
                };
                if (!string.IsNullOrWhiteSpace(it.Day))
                    o["day"] = it.Day;
                if (it.ClassId > 0)
                    o["class_id"] = it.ClassId;
                if (it.SubjectId > 0)
                    o["subject_id"] = it.SubjectId;
                if (it.Low)
                    o["low"] = true;
                if (it.Note == EndGuessNote)
                    o["end_guess"] = true;
                entries.Add(o);
            }
            args["entries"] = entries;
        }
        else
        {
            var periods = new JsonArray();
            foreach (var p in editor.Periods)
            {
                periods.Add(new JsonObject
                {
                    ["no"] = p.Break ? 0 : p.No,
                    ["start"] = p.Start ?? "",
                    ["end"] = p.End ?? "",
                    ["break"] = p.Break
                });
            }
            if (periods.Count > 0)
                args["periods"] = periods;
            var cells = new JsonArray();
            foreach (var it in editor.Items)
            {
                var o = new JsonObject
                {
                    ["day"] = it.Day ?? "",
                    ["period"] = it.Period,
                    ["class"] = it.ClassText ?? "",
                    ["section"] = it.SectionText ?? "",
                    ["section_id"] = it.SectionId,
                    ["shift"] = it.ShiftText ?? "",
                    ["shift_id"] = it.ShiftId,
                    ["subject"] = it.SubjectText ?? "",
                    ["teacher"] = it.TeacherText ?? ""
                };
                if (it.ClassId > 0)
                    o["class_id"] = it.ClassId;
                if (it.SubjectId > 0)
                    o["subject_id"] = it.SubjectId;
                if (it.TeacherId > 0)
                    o["teacher_id"] = it.TeacherId;
                if (it.Low)
                    o["low"] = true;
                cells.Add(o);
            }
            args["cells"] = cells;
        }
        return args;
    }

    /// <summary>Exam item note set by the server when the end time was not printed (3 hours assumed).</summary>
    public const string EndGuessNote = "শেষের সময় ছবিতে নেই — ৩ ঘণ্টা ধরা হয়েছে";
}
