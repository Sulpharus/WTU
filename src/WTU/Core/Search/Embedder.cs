using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace WTU.Core.Search;

/// <summary>
/// Sentence embeddings with all-MiniLM-L6-v2 (quantized ONNX, ~23 MB) running locally on the CPU.
/// Mean pooling over tokens + L2 normalisation, so cosine similarity = dot product.
/// </summary>
public sealed class Embedder : IDisposable
{
    public const string ModelName = "all-MiniLM-L6-v2";
    public const string ModelUrl = "https://huggingface.co/Xenova/all-MiniLM-L6-v2/resolve/main/onnx/model_quantized.onnx";
    public const string VocabUrl = "https://huggingface.co/Xenova/all-MiniLM-L6-v2/resolve/main/vocab.txt";
    public const long ApproxDownloadBytes = 23_200_000;

    private readonly InferenceSession _session;
    private readonly WordPiece _tok;
    private readonly HashSet<string> _inputs;
    private readonly object _gate = new();

    public static string Dir(AppPaths paths) => Path.Combine(paths.Models, ModelName);
    public static string ModelFile(AppPaths paths) => Path.Combine(Dir(paths), "model_quantized.onnx");
    public static string VocabFile(AppPaths paths) => Path.Combine(Dir(paths), "vocab.txt");
    public static bool IsDownloaded(AppPaths paths) => File.Exists(ModelFile(paths)) && File.Exists(VocabFile(paths));

    public static async Task DownloadAsync(AppPaths paths, IProgress<double>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Dir(paths));
        await Net.DownloadAsync(VocabUrl, VocabFile(paths), null, ct);
        await Net.DownloadAsync(ModelUrl, ModelFile(paths), progress, ct);
    }

    public Embedder(AppPaths paths)
    {
        var opt = new SessionOptions { InterOpNumThreads = 1, IntraOpNumThreads = Math.Max(1, Environment.ProcessorCount / 2) };
        _session = new InferenceSession(ModelFile(paths), opt);
        _tok = new WordPiece(VocabFile(paths));
        _inputs = _session.InputMetadata.Keys.ToHashSet();
    }

    public float[] Embed(string text)
    {
        var ids = _tok.Encode(text);
        int n = ids.Length;
        var shape = new[] { 1, n };
        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input_ids", new DenseTensor<long>(ids, shape)),
            NamedOnnxValue.CreateFromTensor("attention_mask", new DenseTensor<long>(Enumerable.Repeat(1L, n).ToArray(), shape)),
        };
        if (_inputs.Contains("token_type_ids"))
            inputs.Add(NamedOnnxValue.CreateFromTensor("token_type_ids", new DenseTensor<long>(new long[n], shape)));

        lock (_gate)
        {
            using var results = _session.Run(inputs);
            var hidden = results.First().AsTensor<float>(); // [1, n, 384]
            int dim = hidden.Dimensions[2];
            var v = new float[dim];
            for (int t = 0; t < n; t++)
                for (int d = 0; d < dim; d++) v[d] += hidden[0, t, d];
            double norm = 0;
            for (int d = 0; d < dim; d++) { v[d] /= n; norm += v[d] * v[d]; }
            norm = Math.Sqrt(norm);
            if (norm > 0) for (int d = 0; d < dim; d++) v[d] = (float)(v[d] / norm);
            return v;
        }
    }

    public static float Dot(float[] a, float[] b)
    {
        float s = 0;
        for (int i = 0; i < a.Length; i++) s += a[i] * b[i];
        return s;
    }

    public void Dispose() => _session.Dispose();
}
