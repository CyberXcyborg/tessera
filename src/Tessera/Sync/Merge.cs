using System.Text.Json.Nodes;
using Tessera.Model;

namespace Tessera.Sync;

/// <summary>
/// Combines two versions of a page that were both changed since their common base. Changes to different
/// blocks, fields or places in a text are all kept. When both changed the same value, the local one wins;
/// when both rewrote the same words, both versions stay in the text.
/// </summary>
public static class Merge
{
    static JsonNode? Copy(JsonNode? n) => n?.DeepClone();

    public static JsonObject Page(JsonObject? @base, JsonObject local, JsonObject remote)
    {
        var result = new JsonObject();
        foreach (var key in Keys(local, remote))
            result[key] = key switch
            {
                "content" => Blocks(@base?[key] as JsonArray ?? [], local[key] as JsonArray ?? [], remote[key] as JsonArray ?? []),
                "updated" => string.CompareOrdinal((string?)local[key], (string?)remote[key]) >= 0 ? Copy(local[key]) : Copy(remote[key]),
                _ => Node(@base?[key], local[key], remote[key]),
            };
        return result;
    }

    static IEnumerable<string> Keys(JsonObject a, JsonObject b) => a.Select(x => x.Key).Union(b.Select(x => x.Key)).ToList();

    public static JsonNode? Node(JsonNode? b, JsonNode? l, JsonNode? r)
    {
        if (JsonNode.DeepEquals(l, r) || JsonNode.DeepEquals(r, b)) return Copy(l);
        if (JsonNode.DeepEquals(l, b)) return Copy(r);
        if (l is JsonObject lo && r is JsonObject ro)
        {
            var bo = b as JsonObject ?? [];
            if (lo["Text"] is JsonValue && ro["Text"] is JsonValue)
                return JsonNode.Parse(Json.Write(Text(bo["Text"] is JsonValue ? Rich(bo) : new RichText(), Rich(lo), Rich(ro))));
            var result = new JsonObject();
            foreach (var key in Keys(lo, ro))
                if (Node(bo[key], lo[key], ro[key]) is { } v) result[key] = v;
            return result;
        }
        if (l is JsonArray la && r is JsonArray ra)
        {
            var ba = b as JsonArray ?? [];
            if (la.Concat(ra).All(x => Key(x) is not null)) return Keyed(ba, la, ra);
            if (la.Count == ra.Count && la.Count == ba.Count) return new JsonArray([.. la.Select((x, i) => Node(ba[i], x, ra[i]))]);
        }
        return Copy(l);
    }

    static RichText Rich(JsonObject o) => Json.Read<RichText>(o.ToJsonString());

    static string? Key(JsonNode? n) => n switch
    {
        JsonObject o => (string?)o["Id"],
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        _ => null,
    };

    static JsonArray Keyed(JsonArray b, JsonArray l, JsonArray r)
    {
        static Dictionary<string, JsonNode?> Map(JsonArray a) => a.Where(x => Key(x) is not null).DistinctBy(Key).ToDictionary(x => Key(x)!);
        var (bm, lm, rm) = (Map(b), Map(l), Map(r));
        var kept = lm.Keys.Union(rm.Keys).Where(k => Survives(bm.GetValueOrDefault(k), lm.GetValueOrDefault(k), rm.GetValueOrDefault(k))).ToHashSet();
        return new JsonArray([.. Order([.. bm.Keys], [.. lm.Keys], [.. rm.Keys], kept).Select(k =>
            !lm.TryGetValue(k, out var x) ? Copy(rm[k]) : !rm.TryGetValue(k, out var y) ? Copy(x) : Node(bm.GetValueOrDefault(k), x, y))]);
    }

    /// <summary>An item one side deleted stays deleted, unless the other side changed it in the meantime.</summary>
    static bool Survives(JsonNode? b, JsonNode? l, JsonNode? r) =>
        b is null || (l is not null && r is not null) || !JsonNode.DeepEquals(b, l ?? r);

    /// <summary>Takes the order of the side that rearranged things and slots in what only the other side has.</summary>
    static List<string> Order(List<string> b, List<string> l, List<string> r, HashSet<string> kept)
    {
        var common = b.Intersect(l).ToHashSet();
        bool localMoved = !b.Where(common.Contains).SequenceEqual(l.Where(common.Contains));
        var (main, other) = localMoved ? (l, r) : (r, l);
        var result = main.Where(kept.Contains).ToList();
        for (int i = 0; i < other.Count; i++)
        {
            if (!kept.Contains(other[i]) || result.Contains(other[i])) continue;
            int at = i == 0 ? -1 : result.IndexOf(other.Take(i).LastOrDefault(result.Contains) ?? "");
            result.Insert(at + 1, other[i]);
        }
        result.AddRange(kept.Except(result));
        return result;
    }

    // ---- block trees, compared as a flat set so that a block can move and change at the same time

    sealed class Tree
    {
        public readonly Dictionary<string, (JsonObject Fields, string Parent)> Nodes = [];
        public readonly Dictionary<string, List<string>> Lists = [];
        public Tree(JsonArray blocks) => Add(blocks, "");

        void Add(JsonArray blocks, string parent)
        {
            var list = Lists[parent] = [];
            foreach (var b in blocks.OfType<JsonObject>())
            {
                string id = (string?)b["Id"] ?? "";
                var fields = (JsonObject)b.DeepClone();
                fields.Remove("Children");
                if (!Nodes.TryAdd(id, (fields, parent))) continue;
                list.Add(id);
                Add(b["Children"] as JsonArray ?? [], id);
            }
        }
        public List<string> List(string parent) => Lists.GetValueOrDefault(parent, []);
    }

    public static JsonArray Blocks(JsonArray @base, JsonArray local, JsonArray remote)
    {
        if (JsonNode.DeepEquals(local, remote) || JsonNode.DeepEquals(remote, @base)) return (JsonArray)local.DeepClone();
        if (JsonNode.DeepEquals(local, @base)) return (JsonArray)remote.DeepClone();
        var (b, l, r) = (new Tree(@base), new Tree(local), new Tree(remote));
        var nodes = new Dictionary<string, (JsonObject Fields, string Parent)>();
        foreach (var id in l.Nodes.Keys.Union(r.Nodes.Keys))
        {
            bool inB = b.Nodes.TryGetValue(id, out var bn), inL = l.Nodes.TryGetValue(id, out var ln), inR = r.Nodes.TryGetValue(id, out var rn);
            if (!Survives(inB ? bn.Fields : null, inL ? ln.Fields : null, inR ? rn.Fields : null)) continue;
            if (!inL) nodes[id] = rn;
            else if (!inR) nodes[id] = ln;
            else nodes[id] = ((JsonObject)Node(bn.Fields, ln.Fields, rn.Fields)!, inB && ln.Parent == bn.Parent ? rn.Parent : ln.Parent);
        }
        foreach (var (id, n) in nodes.ToList())
            if (n.Parent != "" && !nodes.ContainsKey(n.Parent)) nodes[id] = (n.Fields, "");
        // Each side may have moved one block into the other; then the local arrangement counts.
        bool Loops(string id)
        {
            var seen = new HashSet<string>();
            for (string p = id; p != ""; p = nodes[p].Parent) if (!seen.Add(p)) return true;
            return false;
        }
        if (nodes.Keys.Any(Loops))
            foreach (var (id, n) in nodes.ToList())
                nodes[id] = (n.Fields, l.Nodes.TryGetValue(id, out var ln) && (ln.Parent == "" || nodes.ContainsKey(ln.Parent)) ? ln.Parent : "");

        JsonArray Build(string parent)
        {
            var kept = nodes.Where(n => n.Value.Parent == parent).Select(n => n.Key).ToHashSet();
            return new JsonArray([.. Order(b.List(parent), l.List(parent), r.List(parent), kept).Select(id =>
            {
                var block = (JsonObject)nodes[id].Fields.DeepClone();
                block["Children"] = Build(id);
                return (JsonNode)block;
            })]);
        }
        return Build("");
    }

    // ---- text

    /// <summary>The one stretch that differs: base[Start..BaseEnd] became other[Start..OtherEnd].</summary>
    static (int Start, int BaseEnd, int OtherEnd) Difference(string b, string o)
    {
        int start = 0, be = b.Length, oe = o.Length;
        while (start < be && start < oe && b[start] == o[start]) start++;
        while (be > start && oe > start && b[be - 1] == o[oe - 1]) { be--; oe--; }
        return (start, be, oe);
    }

    public static RichText Text(RichText b, RichText l, RichText r)
    {
        if (b.Text == r.Text || l.Text == r.Text || b.Text == l.Text)
        {
            var result = new RichText(b.Text == l.Text ? r.Text : l.Text);
            result.Marks = result.Text == l.Text && result.Text == r.Text
                ? [.. l.Marks.Union(r.Marks.Except(b.Marks)).Except(b.Marks.Except(r.Marks))]
                : [.. (result.Text == l.Text ? l : r).Marks];
            return result;
        }
        var (ls, lbe, loe) = Difference(b.Text, l.Text);
        var (rs, rbe, roe) = Difference(b.Text, r.Text);
        var merged = l.Clone();
        var theirs = r.Slice(rs, roe - rs);
        if (rs >= lbe) // their change comes after ours
        {
            int shift = loe - lbe;
            merged.Delete(rs + shift, rbe - rs);
            merged.Insert(rs + shift, theirs);
        }
        else if (rbe <= ls)
        {
            merged.Delete(rs, rbe - rs);
            merged.Insert(rs, theirs);
        }
        else if (theirs.Length > 0) merged.Insert(loe, theirs);
        return merged;
    }

    /// <summary>Where a caret at the given place ends up after the text changed.</summary>
    public static int Caret(string before, string after, int caret)
    {
        var (start, be, oe) = Difference(before, after);
        return Math.Clamp(caret <= start ? caret : caret >= be ? caret + oe - be : oe, 0, after.Length);
    }
}
