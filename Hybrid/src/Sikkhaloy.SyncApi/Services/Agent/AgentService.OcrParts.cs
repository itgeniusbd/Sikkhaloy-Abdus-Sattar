using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using Sikkhaloy.Shared.Agent;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.SyncApi.Services.Agent.Llm;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>
/// Big routine photos: the first vision call of a file either returns every cell, or (above ~150 cells, when the answer
/// would be cut off, or when it timed out) only the routine's layout (dates x classes / class blocks x days). The file is
/// then read again in parts (a few dates x classes, or class blocks, per call; a few calls at a time; one retry per part)
/// and the parts are merged (exact duplicates are removed by the draft). Parts that still fail are listed in the reply and
/// on the card — nothing is dropped silently. Progress ("৩/৮ অংশ") is polled by the panel through api/agent/ocr/progress.
/// The same image is sent for every part (the model is told which part to read); no pixels are cut.
/// </summary>
public sealed partial class AgentService
{
    private const int OcrFullTimeoutSeconds = 150;
    private const int OcrLayoutTimeoutSeconds = 90;
    private const int OcrChunkTimeoutSeconds = 120;
    /// <summary>Cells asked for in one part (keeps every answer far below the output limit).</summary>
    private const int OcrChunkCells = 80;
    /// <summary>Abuse bound: parts per file.</summary>
    private const int MaxOcrChunks = 40;

    private sealed class OcrFileRead
    {
        public OcrPage Page { get; set; } = new() { No = 0 };
        public List<LlmResponse> Calls { get; } = [];
        public int Parts { get; set; }
        public List<string> FailedParts { get; } = [];
    }

    private sealed class OcrChunk
    {
        public string Hint { get; init; } = "";
        public string Label { get; init; } = "";
    }

    private async Task<LlmResponse> VisionAsync(ILlmProvider provider, AiModelRow model, string text, (byte[] Bytes, string Mime) f, int timeoutSeconds, CancellationToken ct)
    {
        var llmRequest = new LlmRequest
        {
            SystemPrompt = OcrPrompt,
            Messages = [new LlmMessage { Role = "user", Text = text, ImageBytes = f.Bytes, ImageMimeType = f.Mime }],
            MaxOutputTokens = 16384,
            Temperature = 0,
            JsonOutput = true,
            TimeoutSeconds = timeoutSeconds
        };
        try
        {
            return await provider.GenerateAsync(model.ProviderModelId, llmRequest, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new LlmResponse { Ok = false, ErrorKind = LlmErrorKind.Other, Error = ex.GetType().Name };
        }
        finally
        {
            llmRequest.Messages.Clear();
        }
    }

    private static bool LooksLikeRoutine(string? text) =>
        !string.IsNullOrEmpty(text) && (text.Contains("\"exam_routine\"", StringComparison.Ordinal) || text.Contains("\"class_routine\"", StringComparison.Ordinal));

    private static bool OcrFlag(JsonNode? n) =>
        n is JsonValue v && ((v.TryGetValue<bool>(out var b) && b) || (v.TryGetValue<string>(out var t) && string.Equals(t?.Trim(), "true", StringComparison.OrdinalIgnoreCase)));

    private async Task<OcrFileRead> ReadFileAsync(ILlmProvider provider, AiModelRow model, string baseHint, (byte[] Bytes, string Mime) f,
        int i, int count, SemaphoreSlim chunkSlots, OcrProgressState? progress, CancellationToken ct)
    {
        var read = new OcrFileRead();
        var fileHint = baseHint + (count > 1 ? $"This is file {i + 1} of {count} sent together.\n" : "");
        var first = await VisionAsync(provider, model, fileHint, f, OcrFullTimeoutSeconds, ct);
        read.Calls.Add(first);
        var page = first.Ok ? ParsePage(first.Text, i + 1) : new OcrPage { No = i + 1 };
        JsonObject? layout = null;
        var layoutKind = "";
        if (first.Ok && page.Routine is { } r && OcrFlag(r["too_big"]))
        {
            layout = r;
            layoutKind = page.Kind;
        }
        else if ((first.Ok && page.Kind == KindOther && page.Text.Length == 0 && LooksLikeRoutine(first.Text))
                 || (!first.Ok && first.ErrorKind == LlmErrorKind.Timeout))
        {
            // the full answer was cut off (too many cells) or took too long: ask for the layout only, then read in parts
            var lay = await VisionAsync(provider, model, fileHint + LayoutOnlyHint, f, OcrLayoutTimeoutSeconds, ct);
            read.Calls.Add(lay);
            if (lay.Ok)
            {
                var lp = ParsePage(lay.Text, i + 1);
                if (lp.Routine is { } lr && lp.Kind is KindExamRoutine or KindClassRoutine)
                {
                    page = lp;
                    if (OcrFlag(lr["too_big"]))
                    {
                        layout = lr;
                        layoutKind = lp.Kind;
                    }
                }
                else if (!first.Ok)
                {
                    page = lp;
                }
            }
        }
        progress?.Step();
        read.Page = page;
        if (layout is null)
            return read;

        var (chunks, tooBig) = PlanChunks(layoutKind, layout);
        if (tooBig is not null)
        {
            page.Ok = false;
            page.FailNote = tooBig;
            return read;
        }
        read.Parts = chunks.Count;
        progress?.AddTotal(chunks.Count);
        var parts = new JsonObject?[chunks.Count];
        await Task.WhenAll(chunks.Select(async (c, k) =>
        {
            await chunkSlots.WaitAsync(ct);
            try
            {
                for (var attempt = 0; attempt < 2 && parts[k] is null; attempt++)
                {
                    var res = await VisionAsync(provider, model, fileHint + c.Hint, f, OcrChunkTimeoutSeconds, ct);
                    lock (read.Calls)
                        read.Calls.Add(res);
                    if (!res.Ok)
                        continue;
                    var cp = ParsePage(res.Text, i + 1);
                    if (cp.Kind == layoutKind && cp.Routine is { } cr)
                        parts[k] = cr;
                }
            }
            finally
            {
                chunkSlots.Release();
                progress?.Step();
            }
        }));

        // merge the parts into one routine object (the draft removes exact duplicates and checks clashes)
        var merged = (JsonObject)layout.DeepClone();
        merged.Remove("too_big");
        merged.Remove("layout");
        var listName = layoutKind == KindExamRoutine ? "entries" : "cells";
        var items = new JsonArray();
        for (var k = 0; k < chunks.Count; k++)
        {
            if (parts[k] is not { } part)
            {
                read.FailedParts.Add(chunks[k].Label);
                continue;
            }
            if (layoutKind == KindClassRoutine && (merged["periods"] is not JsonArray mp || mp.Count == 0) && part["periods"] is JsonArray pp && pp.Count > 0)
                merged["periods"] = pp.DeepClone();
            if (part[listName] is JsonArray list)
            {
                foreach (var item in list.OfType<JsonObject>())
                {
                    if (items.Count > AgentTools.MaxPhotoCells)
                        break;
                    items.Add(item.DeepClone());
                }
            }
        }
        merged[listName] = items;
        page.Kind = layoutKind;
        page.Routine = merged;
        page.Ok = true;
        if (read.FailedParts.Count > 0)
            page.Warnings.Add($"{read.FailedParts.Count}টি অংশ পড়া যায়নি ({string.Join("; ", read.FailedParts.Take(4))}) — ওই অংশের ঘর কার্ডে নেই।");
        if (items.Count == 0)
        {
            page.Ok = false;
            page.FailNote = "বড় রুটিনের কোনো অংশই পড়া যায়নি (AI উত্তর দেয়নি)। কিছুক্ষণ পরে আবার পাঠান, অথবা রুটিনটি কয়েক ভাগে ছবি তুলে পাঠান।";
        }
        return read;
    }

    private static List<string> LayoutList(JsonObject layout, string name) =>
        layout["layout"] is JsonObject l && l[name] is JsonArray a
            ? a.Select(Str).Select(x => x.Trim()).Where(x => x.Length > 0).Take(400).ToList()
            : [];

    private static List<List<string>> Groups(List<string> items, int size)
    {
        var list = new List<List<string>>();
        size = Math.Max(1, size);
        for (var i = 0; i < items.Count; i += size)
            list.Add(items.Skip(i).Take(size).ToList());
        return list;
    }

    private static string Few(List<string> items) =>
        items.Count <= 3 ? string.Join(", ", items) : $"{items[0]} … {items[^1]} ({items.Count}টি)";

    /// <summary>Splits a big routine into parts of about <see cref="OcrChunkCells"/> cells; null tooBig = fine.</summary>
    private static (List<OcrChunk> Chunks, string? TooBig) PlanChunks(string kind, JsonObject layout)
    {
        var chunks = new List<OcrChunk>();
        const string common = "Return the normal JSON (same kind and shape) and list EVERY entry/cell of this part that has a subject. Never set too_big. Do not include anything outside this part.";
        if (kind == KindExamRoutine)
        {
            var dates = LayoutList(layout, "dates");
            var classes = LayoutList(layout, "classes");
            if (dates.Count > 0 && classes.Count > 0 && dates.Count * classes.Count > AgentTools.MaxPhotoCells)
                return ([], $"ছবির পরীক্ষার রুটিনে আনুমানিক {dates.Count * classes.Count}টি ঘর ({dates.Count} তারিখ × {classes.Count} শ্রেণি); একটি কার্ডে সর্বোচ্চ {AgentTools.MaxPhotoCells}টি। রুটিনটি কয়েক ভাগে (যেমন শ্রেণি অনুযায়ী) আলাদা ছবিতে পাঠান।");
            if (dates.Count == 0 && classes.Count == 0)
            {
                // no layout: horizontal bands of the table
                const int bands = 6;
                for (var k = 1; k <= bands; k++)
                    chunks.Add(new OcrChunk
                    {
                        Hint = $"PART {k}/{bands}. This exam routine is large and is read in parts. Read ONLY the table rows in band {k} of {bands} (split the table into {bands} equal horizontal bands from the top; include a row if most of it is in this band). " + common,
                        Label = $"সারির অংশ {k}/{bands}"
                    });
                return (chunks, null);
            }
            var classSize = classes.Count == 0 ? 1 : Math.Min(classes.Count, 40);
            var dateSize = Math.Max(1, OcrChunkCells / Math.Max(1, classSize));
            List<List<string>> dateGroups, classGroups;
            while (true)
            {
                dateGroups = dates.Count == 0 ? new List<List<string>> { new() } : Groups(dates, dateSize);
                classGroups = classes.Count == 0 ? new List<List<string>> { new() } : Groups(classes, classSize);
                if (dateGroups.Count * classGroups.Count <= MaxOcrChunks)
                    break;
                if (dateSize < dates.Count)
                    dateSize++;
                else if (classSize < classes.Count)
                    classSize++;
                else
                    break;
            }
            var n = dateGroups.Count * classGroups.Count;
            var k2 = 0;
            foreach (var dg in dateGroups)
            {
                foreach (var cg in classGroups)
                {
                    k2++;
                    var datePart = dg.Count > 0 ? $"these dates: {string.Join("; ", dg)}" : "all dates";
                    var classPart = cg.Count > 0 ? $"these classes: {string.Join("; ", cg)}" : "all classes";
                    chunks.Add(new OcrChunk
                    {
                        Hint = $"PART {k2}/{n}. This exam routine is large and is read in parts. Read ONLY the entries for {datePart} and {classPart}. " + common,
                        Label = string.Join(", ", new[] { dg.Count > 0 ? "তারিখ " + Few(dg) : "", cg.Count > 0 ? "শ্রেণি " + Few(cg) : "" }.Where(x => x.Length > 0))
                    });
                }
            }
            return (chunks, null);
        }

        // class routine: class/section blocks (all days), else days (all classes), else bands
        var blocks = LayoutList(layout, "blocks");
        var days = LayoutList(layout, "days");
        var periods = layout["periods"] is JsonArray ps ? Math.Max(1, ps.OfType<JsonObject>().Count(p => !OcrFlag(p["break"]))) : 8;
        var perBlock = Math.Max(1, days.Count == 0 ? 6 : days.Count) * periods;
        if (blocks.Count > 0 && blocks.Count * perBlock > AgentTools.MaxPhotoCells)
            return ([], $"ছবির ক্লাস রুটিনে আনুমানিক {blocks.Count * perBlock}টি ঘর ({blocks.Count}টি শ্রেণি/শাখা); একটি কার্ডে সর্বোচ্চ {AgentTools.MaxPhotoCells}টি। রুটিনটি কয়েক ভাগে আলাদা ছবিতে পাঠান।");
        if (blocks.Count > 0)
        {
            var size = Math.Max(1, OcrChunkCells / perBlock);
            while (Groups(blocks, size).Count > MaxOcrChunks)
                size++;
            var groups = Groups(blocks, size);
            for (var k = 0; k < groups.Count; k++)
                chunks.Add(new OcrChunk
                {
                    Hint = $"PART {k + 1}/{groups.Count}. This class routine is large and is read in parts. Read ONLY these class/section blocks (all days, all periods): {string.Join("; ", groups[k])}. Put \"class\" and \"section\" in every cell and include \"periods\" as usual. " + common,
                    Label = "শ্রেণি/শাখা " + Few(groups[k])
                });
            return (chunks, null);
        }
        if (days.Count > 0)
        {
            foreach (var (d, k) in days.Select((d, k) => (d, k)))
                chunks.Add(new OcrChunk
                {
                    Hint = $"PART {k + 1}/{days.Count}. This class routine is large and is read in parts. Read ONLY the cells of this day (all classes, all periods): {d}. Put \"class\" and \"section\" in every cell and include \"periods\" as usual. " + common,
                    Label = "বার " + d
                });
            return (chunks, null);
        }
        const int b = 6;
        for (var k = 1; k <= b; k++)
            chunks.Add(new OcrChunk
            {
                Hint = $"PART {k}/{b}. This class routine is large and is read in parts. Read ONLY the timetable rows in band {k} of {b} (split the timetable into {b} equal horizontal bands from the top). Put \"class\" and \"section\" in every cell and include \"periods\" as usual. " + common,
                Label = $"সারির অংশ {k}/{b}"
            });
        return (chunks, null);
    }

    private const string LayoutOnlyHint = "LAYOUT ONLY: this file is large. If it is an exam_routine or class_routine, return it with \"too_big\": true and its \"layout\" (and \"periods\" for a class routine) — do NOT list entries or cells. Otherwise return the normal JSON.\n";

    // ------------------------------------------------------------------ progress (polled by the panel)

    private sealed class OcrProgressState
    {
        private int _done;
        private int _total;
        public int SchoolId { get; init; }
        public int RegId { get; init; }
        public DateTime Touched { get; private set; } = DateTime.UtcNow;
        public string Stage { get; set; } = "reading";
        public OcrProgressState(int total) => _total = total;
        public int Done => Volatile.Read(ref _done);
        public int Total => Volatile.Read(ref _total);
        public void Step()
        {
            Interlocked.Increment(ref _done);
            Touched = DateTime.UtcNow;
        }
        public void AddTotal(int n)
        {
            Interlocked.Add(ref _total, n);
            Touched = DateTime.UtcNow;
        }
    }

    private static readonly ConcurrentDictionary<string, OcrProgressState> OcrProgress = new();

    private static string? ProgressKey(string? id) => Guid.TryParse(id, out var g) ? g.ToString("N", CultureInfo.InvariantCulture) : null;

    private static OcrProgressState? OcrProgressStart(SessionSnapshot s, string? id, int files)
    {
        var key = ProgressKey(id);
        if (key is null)
            return null;
        var old = DateTime.UtcNow.AddMinutes(-20);
        foreach (var kv in OcrProgress)
        {
            if (kv.Value.Touched < old)
                OcrProgress.TryRemove(kv.Key, out _);
        }
        if (OcrProgress.Count > 5000)
            return null;
        var state = new OcrProgressState(files) { SchoolId = s.SchoolID, RegId = s.RegistrationID };
        OcrProgress[key] = state;
        return state;
    }

    private static void OcrProgressEnd(string? id)
    {
        if (ProgressKey(id) is { } key)
            OcrProgress.TryRemove(key, out _);
    }

    /// <summary>Reading progress of the caller's own photo request (other users' ids return nothing).</summary>
    public AgentOcrProgressDto OcrProgressOf(SessionSnapshot s, string? id)
    {
        if (ProgressKey(id) is not { } key || !OcrProgress.TryGetValue(key, out var st) || st.SchoolId != s.SchoolID || st.RegId != s.RegistrationID)
            return new AgentOcrProgressDto();
        return new AgentOcrProgressDto { Found = true, Done = Math.Min(st.Done, st.Total), Total = st.Total, Stage = st.Stage };
    }
}
