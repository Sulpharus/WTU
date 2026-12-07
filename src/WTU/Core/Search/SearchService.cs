using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace WTU.Core.Search;

public sealed record SearchHit(ToolManifest Tool, double Score, double Semantic, double Lexical);

/// <summary>
/// Hybrid search over the catalog: 0.6 × semantic similarity (local MiniLM embeddings) + 0.4 × lexical match
/// (name/tags/keywords/description, prefixes, small typo tolerance, synonyms). Without the model it is lexical only.
/// Tool embeddings are cached in Data\index.bin, keyed by a hash of each tool's search text.
/// </summary>
public sealed class SearchService(AppPaths paths, Settings settings, Catalog catalog) : IDisposable
{
    private Embedder? _embedder;
    private Dictionary<string, (string hash, float[] vec)> _index = [];
    private readonly SemaphoreSlim _build = new(1, 1);

    public bool SemanticReady => _embedder != null && _index.Count > 0;
    public string? SemanticError { get; private set; }
    public event Action? StatusChanged;

    /// <summary>Loads the model (if downloaded and enabled) and embeds new/changed tools.</summary>
    public async Task BuildAsync(CancellationToken ct = default)
    {
        if (settings.SemanticSearch != true || !Embedder.IsDownloaded(paths)) return;
        await _build.WaitAsync(ct);
        try
        {
            await Task.Run(() =>
            {
                try
                {
                    _embedder ??= new Embedder(paths);
                    var cached = LoadIndex();
                    var fresh = new Dictionary<string, (string, float[])>();
                    foreach (var t in catalog.Tools)
                    {
                        var h = Hash(t.SearchText);
                        fresh[t.Id] = cached.TryGetValue(t.Id, out var c) && c.hash == h ? c : (h, _embedder.Embed(t.SearchText));
                    }
                    _index = fresh;
                    SaveIndex();
                    SemanticError = null;
                }
                catch (Exception ex) { SemanticError = ex.Message; _embedder?.Dispose(); _embedder = null; }
            }, ct);
        }
        finally { _build.Release(); StatusChanged?.Invoke(); }
    }

    public bool Downloading { get; private set; }

    public async Task DownloadModelAsync(IProgress<double>? progress, CancellationToken ct = default)
    {
        Downloading = true;
        StatusChanged?.Invoke();
        try
        {
            await Embedder.DownloadAsync(paths, progress, ct);
            settings.SemanticSearch = true;
            settings.Save();
        }
        finally { Downloading = false; }
        await BuildAsync(ct);
    }

    public IReadOnlyList<SearchHit> Query(string text, IEnumerable<ToolManifest> pool)
    {
        var tools = pool.ToList();
        text = text.Trim();
        if (text.Length == 0)
            return tools.Select(t => new SearchHit(t, 0, 0, 0)).ToList();

        var qTokens = Expand(Tokens(text));
        float[]? qv = null;
        if (SemanticReady)
        {
            try { qv = _embedder!.Embed(text); } catch { qv = null; }
        }
        var hits = new List<SearchHit>();
        foreach (var t in tools)
        {
            double lex = Lexical(qTokens, text, t);
            double sem = qv != null && _index.TryGetValue(t.Id, out var e) ? Math.Max(0, Embedder.Dot(qv, e.vec)) : 0;
            double score = qv != null ? 0.6 * Rescale(sem) + 0.4 * lex : lex;
            // keep only plausible matches
            bool keep = lex > 0.05 || (qv != null && sem >= 0.30);
            if (keep) hits.Add(new SearchHit(t, score, sem, lex));
        }
        return hits.OrderByDescending(h => h.Score).ThenBy(h => h.Tool.Name).ToList();
    }

    /// <summary>MiniLM cosine for related short texts sits around 0.2–0.7; stretch that to 0..1.</summary>
    private static double Rescale(double cos) => Math.Clamp((cos - 0.15) / 0.55, 0, 1);

    // ---------- lexical ----------

    private static readonly Dictionary<string, string[]> Synonyms = new(StringComparer.OrdinalIgnoreCase)
    {
        ["big"] = ["large", "size", "space"], ["large"] = ["big", "size"], ["space"] = ["disk", "storage", "size"],
        ["disk"] = ["drive", "storage", "space"], ["drive"] = ["disk", "storage", "usb"], ["storage"] = ["disk", "space"],
        ["screenshot"] = ["screen", "capture", "snip"], ["capture"] = ["screenshot", "record"], ["record"] = ["capture", "recorder"],
        ["zip"] = ["archive", "compress", "extract"], ["unzip"] = ["extract", "archive"], ["compress"] = ["archive", "zip"],
        ["text"] = ["editor", "notepad"], ["editor"] = ["edit", "text", "code"], ["code"] = ["editor", "programming", "developer"],
        ["terminal"] = ["shell", "console", "command"], ["shell"] = ["terminal", "console"], ["cmd"] = ["terminal", "console", "command"],
        ["uninstall"] = ["remove", "cleanup"], ["remove"] = ["uninstall", "delete"],
        ["send"] = ["share", "transfer"], ["share"] = ["send", "transfer"], ["transfer"] = ["send", "share", "copy"],
        ["boot"] = ["bootable", "usb", "iso"], ["usb"] = ["bootable", "flash", "drive"],
        ["find"] = ["search", "locate"], ["search"] = ["find", "locate"], ["launcher"] = ["launch", "run", "search"],
        ["process"] = ["task", "running"], ["window"] = ["windows", "snap", "layout"], ["rename"] = ["renamer", "batch"],
    };

    private static readonly HashSet<string> Stop = new(StringComparer.OrdinalIgnoreCase)
    { "a", "an", "the", "to", "of", "for", "and", "or", "my", "me", "i", "want", "need", "how", "do", "can", "with", "on", "in", "is", "it", "what", "tool", "app", "program", "some", "that", "this" };

    private static List<string> Tokens(string s) =>
        Regex.Matches(s.ToLowerInvariant(), @"[\p{L}\p{N}+#]+").Select(m => m.Value).Where(w => !Stop.Contains(w)).ToList();

    private static List<(string word, double weight)> Expand(List<string> tokens)
    {
        var list = tokens.Select(t => (t, 1.0)).ToList();
        foreach (var t in tokens)
            if (Synonyms.TryGetValue(t, out var syn)) list.AddRange(syn.Select(s => (s, 0.5)));
        return list;
    }

    private static double Lexical(List<(string word, double weight)> q, string raw, ToolManifest t)
    {
        if (q.Count == 0) return 0;
        var name = t.Name.ToLowerInvariant();
        if (name == raw.ToLowerInvariant() || t.Id.Equals(raw, StringComparison.OrdinalIgnoreCase)) return 1;

        var fields = new (List<string> words, double w)[]
        {
            (Tokens(t.Name + " " + t.Id), 3),
            (Tokens(string.Join(' ', t.Tags) + " " + string.Join(' ', t.Keywords) + " " + t.Category), 2),
            (Tokens(t.Description + " " + (t.Publisher ?? "")), 1),
        };
        double got = 0, max = 0;
        foreach (var (word, weight) in q)
        {
            double best = 0;
            foreach (var (words, w) in fields)
            {
                foreach (var fw in words)
                {
                    double m = fw == word ? 1
                        : word.Length >= 3 && fw.StartsWith(word) ? 0.85
                        : word.Length >= 5 && fw.Length >= 5 && Lev1(word, fw) ? 0.7
                        : 0;
                    best = Math.Max(best, m * w);
                }
            }
            got += best * weight;
            max += 3 * weight;
        }
        double score = got / max;
        if (name.StartsWith(raw.Trim().ToLowerInvariant())) score = Math.Max(score, 0.9);
        return Math.Clamp(score * 1.6, 0, 1); // a strong tag match alone should count as a good hit
    }

    /// <summary>Edit distance ≤ 1 (one typo).</summary>
    private static bool Lev1(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 1) return false;
        int i = 0, j = 0, edits = 0;
        while (i < a.Length && j < b.Length)
        {
            if (a[i] == b[j]) { i++; j++; continue; }
            if (++edits > 1) return false;
            if (a.Length > b.Length) i++;
            else if (b.Length > a.Length) j++;
            else { i++; j++; }
        }
        return edits + (a.Length - i) + (b.Length - j) <= 1;
    }

    // ---------- index cache ----------

    private static string Hash(string s) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(Embedder.ModelName + "|" + s)))[..16];

    private Dictionary<string, (string hash, float[] vec)> LoadIndex()
    {
        var d = new Dictionary<string, (string, float[])>();
        try
        {
            if (!File.Exists(paths.SearchIndex)) return d;
            using var r = new BinaryReader(File.OpenRead(paths.SearchIndex));
            if (r.ReadInt32() != 1) return d;
            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                var id = r.ReadString(); var h = r.ReadString(); int n = r.ReadInt32();
                var v = new float[n];
                for (int k = 0; k < n; k++) v[k] = r.ReadSingle();
                d[id] = (h, v);
            }
        }
        catch { d.Clear(); }
        return d;
    }

    private void SaveIndex()
    {
        try
        {
            using var w = new BinaryWriter(File.Create(paths.SearchIndex));
            w.Write(1);
            w.Write(_index.Count);
            foreach (var (id, (h, v)) in _index)
            {
                w.Write(id); w.Write(h); w.Write(v.Length);
                foreach (var f in v) w.Write(f);
            }
        }
        catch { }
    }

    public void Dispose() => _embedder?.Dispose();
}
