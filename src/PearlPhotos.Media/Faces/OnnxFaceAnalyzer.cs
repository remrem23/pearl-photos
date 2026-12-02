using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace PearlPhotos.Media.Faces;

/// <summary>
/// T205 (D59): People's face search on the processor, with ONNX Runtime. RetinaFace MobileNetV2 finds the faces and their
/// five points on the photo (longest side 1024); each face is turned and scaled so its eyes, nose and mouth sit where SFace
/// expects them (112 by 112, the ArcFace template); SFace makes its fingerprint. The same steps as T192's measurement
/// (G:\PearlPhotos-iPhoneTests\t192\scripts\facelib.py), so its thresholds hold. The models are loaded when this is made
/// (People on) and let go with <see cref="Dispose"/>. Safe to call from several threads at once.
/// </summary>
public sealed class OnnxFaceAnalyzer : IFaceAnalyzer
{
    /// <summary>Faces below this confidence are not kept (T192 ran the detector at 0.5; 0.6 drops most false ones).</summary>
    public const float MinScore = 0.6f;

    /// <summary>Two boxes overlapping more than this are one face (T192: 0.4).</summary>
    private const float NmsOverlap = 0.4f;

    private static readonly float[] Template =
    [
        38.2946f, 51.6963f, 73.5318f, 51.5014f, 56.0252f, 71.7366f, 41.5493f, 92.3655f, 70.7299f, 92.2041f
    ];

    private readonly InferenceSession detector;
    private readonly InferenceSession recognizer;
    private readonly string detectorInput;
    private readonly string recognizerInput;
    private readonly Dictionary<(int H, int W), float[]> priors = [];
    private readonly object priorsGate = new();

    /// <param name="threadsPerCall">Threads inside one model call; People runs a few photos side by side instead (T192: one thread scales best).</param>
    public OnnxFaceAnalyzer(string? folder = null, int threadsPerCall = 1)
    {
        folder ??= FaceModels.Folder;
        using var options = new SessionOptions
        {
            IntraOpNumThreads = Math.Max(1, threadsPerCall),
            InterOpNumThreads = 1,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            // Each photo has its own size: the arena and memory plans keep the largest buffers of every call alive (T205:
            // 1.1 GB with four photos side by side). Without them memory follows the photo being looked at.
            EnableCpuMemArena = Environment.GetEnvironmentVariable("PEARL_FACES_ARENA") == "1",
            EnableMemoryPattern = false,
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR
        };
        detector = new InferenceSession(Path.Combine(folder, FaceModels.DetectorFile), options);
        try
        {
            recognizer = new InferenceSession(Path.Combine(folder, FaceModels.RecognizerFile), options);
        }
        catch
        {
            detector.Dispose();
            throw;
        }

        detectorInput = detector.InputMetadata.Keys.First();
        recognizerInput = recognizer.InputMetadata.Keys.First();
    }

    public IReadOnlyList<FoundFace> Analyze(StillPixels photo, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(photo);
        var found = Detect(photo);
        var faces = new List<FoundFace>(found.Count);
        foreach (var face in found)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var aligned = Align(photo, face.Points);
            if (aligned is null)
            {
                continue;
            }

            var fingerprint = Fingerprint(aligned);
            var points = new float[10];
            for (var index = 0; index < 10; index += 2)
            {
                points[index] = face.Points[index] / photo.Width;
                points[index + 1] = face.Points[index + 1] / photo.Height;
            }

            faces.Add(new FoundFace(
                face.X / photo.Width,
                face.Y / photo.Height,
                face.W / photo.Width,
                face.H / photo.Height,
                points,
                face.Score,
                face.H,
                fingerprint));
        }

        return faces;
    }

    /// <summary>
    /// T207: a face the person marked. The box with as much again around it is cut out and scaled so the box is
    /// <see cref="RegionBoxPixels"/> tall, and RetinaFace looks at it closer, with a lower bar (<see cref="RegionMinScore"/>);
    /// the face it finds that best fits the box gives the five points. None (a profile, a face in shadow): the points
    /// are put where a face's usually are in its box. Then SFace, as for every face. The box stays the person's.
    /// </summary>
    public RegionFace? AnalyzeRegion(StillPixels photo, float x, float y, float width, float height, CancellationToken cancellationToken = default)
        => AnalyzeRegion(photo, x, y, width, height, RegionMinScore, cancellationToken);

    internal RegionFace? AnalyzeRegion(StillPixels photo, float x, float y, float width, float height, float minScore, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(photo);
        var box = new Detection(x * photo.Width, y * photo.Height, width * photo.Width, height * photo.Height, [], 0);
        if (box.W < 1 || box.H < 1)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var found = FindInRegion(photo, box, minScore);
        var points = found?.Points ?? PointsInBox(box);
        var aligned = Align(photo, points);
        if (aligned is null)
        {
            return null;
        }

        var fingerprint = Fingerprint(aligned);
        var fractions = new float[10];
        for (var index = 0; index < 10; index += 2)
        {
            fractions[index] = points[index] / photo.Width;
            fractions[index + 1] = points[index + 1] / photo.Height;
        }

        // The face's height on the 1024-pixel frame Pearl's own faces are measured on (the photo may be read larger).
        var frame = Math.Min(1f, FaceModels.FrameSize / (float)Math.Max(photo.Width, photo.Height));
        return new RegionFace(new FoundFace(x, y, width, height, fractions, found?.Score ?? 0f, box.H * frame, fingerprint), found is not null);
    }

    /// <summary>The marked box is looked at with this height (RetinaFace finds faces from 16 to about 500 pixels best).</summary>
    internal const int RegionBoxPixels = 160;

    /// <summary>The closer look keeps faces from this confidence (the person says there is a face).</summary>
    internal const float RegionMinScore = 0.3f;

    /// <summary>A face found there is the marked one when its box covers the marked box this much (or its centre is in it).</summary>
    private const float RegionOverlap = 0.25f;

    /// <summary>Where a face's five points usually are in its box (fractions; RetinaFace's boxes of upright faces).</summary>
    private static readonly float[] PointsOfBox = [0.31f, 0.43f, 0.69f, 0.43f, 0.50f, 0.60f, 0.35f, 0.79f, 0.65f, 0.79f];

    internal static float[] PointsInBox(Detection box)
    {
        var points = new float[10];
        for (var index = 0; index < 10; index += 2)
        {
            points[index] = box.X + PointsOfBox[index] * box.W;
            points[index + 1] = box.Y + PointsOfBox[index + 1] * box.H;
        }

        return points;
    }

    /// <summary>The face RetinaFace finds in the cut-out around the box (points in the photo's pixels), or null.</summary>
    private Detection? FindInRegion(StillPixels photo, Detection box, float minScore)
    {
        var side = Math.Max(box.W, box.H) * 2;
        var scale = RegionBoxPixels / Math.Max(box.W, box.H);
        var size = Math.Max(32, (int)Math.Round(side * scale));
        var left = box.X + box.W / 2 - side / 2;
        var top = box.Y + box.H / 2 - side / 2;
        var region = Cut(photo, left, top, side / size, size);
        var target = new Detection((box.X - left) * scale, (box.Y - top) * scale, box.W * scale, box.H * scale, [], 0);
        Detection? best = null;
        var bestFit = 0f;
        foreach (var face in Detect(region, minScore))
        {
            var overlap = Overlap(face, target);
            var cx = face.X + face.W / 2;
            var cy = face.Y + face.H / 2;
            var inside = cx >= target.X && cx <= target.X + target.W && cy >= target.Y && cy <= target.Y + target.H;
            if (overlap < RegionOverlap && !inside)
            {
                continue;
            }

            var fit = overlap + face.Score * 0.01f;
            if (best is null || fit > bestFit)
            {
                best = face;
                bestFit = fit;
            }
        }

        if (best is not { } found)
        {
            return null;
        }

        var points = new float[10];
        for (var index = 0; index < 10; index += 2)
        {
            points[index] = left + found.Points[index] / scale;
            points[index + 1] = top + found.Points[index + 1] / scale;
        }

        return found with { X = left + found.X / scale, Y = top + found.Y / scale, W = found.W / scale, H = found.H / scale, Points = points };
    }

    /// <summary>
    /// A square of the photo from (<paramref name="left"/>, <paramref name="top"/>), <paramref name="size"/> pixels a side,
    /// each <paramref name="step"/> photo pixels apart (bilinear; averaged over the step when it shrinks; outside the photo black).
    /// </summary>
    internal static StillPixels Cut(StillPixels photo, float left, float top, float step, int size)
    {
        var bgr = new byte[size * size * 3];
        var taps = Math.Clamp((int)Math.Ceiling(step), 1, 4);
        int width = photo.Width, height = photo.Height;
        var source = photo.Bgr;
        for (var row = 0; row < size; row++)
        {
            for (var column = 0; column < size; column++)
            {
                float b = 0, g = 0, r = 0;
                for (var ty = 0; ty < taps; ty++)
                {
                    for (var tx = 0; tx < taps; tx++)
                    {
                        var sx = left + (column + (tx + 0.5f) / taps) * step - 0.5f;
                        var sy = top + (row + (ty + 0.5f) / taps) * step - 0.5f;
                        var x0 = (int)MathF.Floor(sx);
                        var y0 = (int)MathF.Floor(sy);
                        var fx = sx - x0;
                        var fy = sy - y0;
                        for (var corner = 0; corner < 4; corner++)
                        {
                            var cx = x0 + (corner & 1);
                            var cy = y0 + (corner >> 1);
                            if (cx < 0 || cy < 0 || cx >= width || cy >= height)
                            {
                                continue;
                            }

                            var weight = ((corner & 1) == 1 ? fx : 1 - fx) * ((corner >> 1) == 1 ? fy : 1 - fy);
                            var offset = (cy * width + cx) * 3;
                            b += weight * source[offset];
                            g += weight * source[offset + 1];
                            r += weight * source[offset + 2];
                        }
                    }
                }

                var at = (row * size + column) * 3;
                var all = taps * taps;
                bgr[at] = (byte)Math.Clamp(MathF.Round(b / all), 0, 255);
                bgr[at + 1] = (byte)Math.Clamp(MathF.Round(g / all), 0, 255);
                bgr[at + 2] = (byte)Math.Clamp(MathF.Round(r / all), 0, 255);
            }
        }

        return new StillPixels(bgr, size, size);
    }

    public void Dispose()
    {
        detector.Dispose();
        recognizer.Dispose();
    }

    // Finding faces -----------------------------------------------------------------------------------------------------

    internal readonly record struct Detection(float X, float Y, float W, float H, float[] Points, float Score);

    /// <summary>RetinaFace on the photo as it is (BGR minus the mean of its training pictures); boxes in its pixels.</summary>
    internal IReadOnlyList<Detection> Detect(StillPixels photo, float minScore = MinScore)
    {
        int h = photo.Height, w = photo.Width;
        var input = new DenseTensor<float>([1, 3, h, w]);
        var data = input.Buffer.Span;
        var plane = h * w;
        var bgr = photo.Bgr;
        for (var pixel = 0; pixel < plane; pixel++)
        {
            data[pixel] = bgr[pixel * 3] - 104f;
            data[plane + pixel] = bgr[pixel * 3 + 1] - 117f;
            data[2 * plane + pixel] = bgr[pixel * 3 + 2] - 123f;
        }

        using var results = detector.Run([NamedOnnxValue.CreateFromTensor(detectorInput, input)]);
        var outputs = results.ToDictionary(result => result.Name, result => result.AsTensor<float>());
        var loc = outputs["loc"];
        var conf = outputs["conf"];
        var landmarks = outputs["landmarks"];
        var prior = Priors(h, w);
        var count = prior.Length / 4;
        var candidates = new List<Detection>();
        for (var index = 0; index < count; index++)
        {
            var score = conf[0, index, 1];
            if (score <= minScore)
            {
                continue;
            }

            float px = prior[index * 4], py = prior[index * 4 + 1], pw = prior[index * 4 + 2], ph = prior[index * 4 + 3];
            var cx = px + loc[0, index, 0] * 0.1f * pw;
            var cy = py + loc[0, index, 1] * 0.1f * ph;
            var bw = pw * MathF.Exp(loc[0, index, 2] * 0.2f);
            var bh = ph * MathF.Exp(loc[0, index, 3] * 0.2f);
            var points = new float[10];
            for (var point = 0; point < 5; point++)
            {
                points[point * 2] = (px + landmarks[0, index, point * 2] * 0.1f * pw) * w;
                points[point * 2 + 1] = (py + landmarks[0, index, point * 2 + 1] * 0.1f * ph) * h;
            }

            candidates.Add(new Detection((cx - bw / 2) * w, (cy - bh / 2) * h, bw * w, bh * h, points, score));
        }

        return Suppress(candidates);
    }

    /// <summary>Keeps the strongest of boxes that overlap (non-maximum suppression, as OpenCV's NMSBoxes).</summary>
    private static List<Detection> Suppress(List<Detection> candidates)
    {
        candidates.Sort((a, b) => b.Score.CompareTo(a.Score));
        var kept = new List<Detection>();
        foreach (var candidate in candidates)
        {
            if (kept.All(face => Overlap(face, candidate) <= NmsOverlap))
            {
                kept.Add(candidate);
            }
        }

        return kept;
    }

    private static float Overlap(Detection a, Detection b)
    {
        var x1 = Math.Max(a.X, b.X);
        var y1 = Math.Max(a.Y, b.Y);
        var x2 = Math.Min(a.X + a.W, b.X + b.W);
        var y2 = Math.Min(a.Y + a.H, b.Y + b.H);
        var inter = Math.Max(0, x2 - x1) * Math.Max(0, y2 - y1);
        var union = a.W * a.H + b.W * b.H - inter;
        return union <= 0 ? 0 : inter / union;
    }

    /// <summary>RetinaFace's anchor boxes for a frame: steps 8, 16, 32 with two sizes each (centre x, y, width, height as fractions).</summary>
    private float[] Priors(int h, int w)
    {
        lock (priorsGate)
        {
            if (priors.TryGetValue((h, w), out var cached))
            {
                return cached;
            }

            var list = new List<float>();
            int[] steps = [8, 16, 32];
            int[][] sizes = [[16, 32], [64, 128], [256, 512]];
            for (var level = 0; level < 3; level++)
            {
                var step = steps[level];
                var rows = (int)Math.Ceiling(h / (double)step);
                var columns = (int)Math.Ceiling(w / (double)step);
                for (var row = 0; row < rows; row++)
                {
                    for (var column = 0; column < columns; column++)
                    {
                        foreach (var size in sizes[level])
                        {
                            list.Add((column + 0.5f) * step / w);
                            list.Add((row + 0.5f) * step / h);
                            list.Add((float)size / w);
                            list.Add((float)size / h);
                        }
                    }
                }
            }

            var made = list.ToArray();
            if (priors.Count > 8)
            {
                priors.Clear();
            }

            priors[(h, w)] = made;
            return made;
        }
    }

    // The face, upright and to size ---------------------------------------------------------------------------------------

    /// <summary>
    /// The face turned and scaled so its five points fall on the ArcFace template (the similarity transform with the least
    /// squared error, Umeyama), 112 by 112, red, green, blue planes of 0..255, outside the photo black (as OpenCV's
    /// warpAffine). Null when the points say nothing (all in one place).
    /// </summary>
    internal static float[]? Align(StillPixels photo, float[] points)
    {
        // From the photo to the template: [a -b; b a] * p + t.
        double sx = 0, sy = 0, tx = 0, ty = 0;
        for (var index = 0; index < 5; index++)
        {
            sx += points[index * 2];
            sy += points[index * 2 + 1];
            tx += Template[index * 2];
            ty += Template[index * 2 + 1];
        }

        sx /= 5;
        sy /= 5;
        tx /= 5;
        ty /= 5;
        double dot = 0, cross = 0, norm = 0;
        for (var index = 0; index < 5; index++)
        {
            var px = points[index * 2] - sx;
            var py = points[index * 2 + 1] - sy;
            var qx = Template[index * 2] - tx;
            var qy = Template[index * 2 + 1] - ty;
            dot += px * qx + py * qy;
            cross += px * qy - py * qx;
            norm += px * px + py * py;
        }

        if (norm < 1e-6)
        {
            return null;
        }

        var a = dot / norm;
        var b = cross / norm;
        var ox = tx - (a * sx - b * sy);
        var oy = ty - (b * sx + a * sy);

        // From the template back to the photo, for each of its pixels.
        var det = a * a + b * b;
        var ia = a / det;
        var ib = -b / det;
        var result = new float[3 * 112 * 112];
        const int plane = 112 * 112;
        int width = photo.Width, height = photo.Height;
        var bgr = photo.Bgr;
        for (var y = 0; y < 112; y++)
        {
            for (var x = 0; x < 112; x++)
            {
                var dx = x - ox;
                var dy = y - oy;
                var srcX = ia * dx - ib * dy;
                var srcY = ib * dx + ia * dy;
                var x0 = (int)Math.Floor(srcX);
                var y0 = (int)Math.Floor(srcY);
                var fx = (float)(srcX - x0);
                var fy = (float)(srcY - y0);
                float r = 0, g = 0, bl = 0;
                for (var corner = 0; corner < 4; corner++)
                {
                    var cx = x0 + (corner & 1);
                    var cy = y0 + (corner >> 1);
                    if (cx < 0 || cy < 0 || cx >= width || cy >= height)
                    {
                        continue;
                    }

                    var weight = ((corner & 1) == 1 ? fx : 1 - fx) * ((corner >> 1) == 1 ? fy : 1 - fy);
                    var offset = (cy * width + cx) * 3;
                    bl += weight * bgr[offset];
                    g += weight * bgr[offset + 1];
                    r += weight * bgr[offset + 2];
                }

                var at = y * 112 + x;
                result[at] = r;
                result[plane + at] = g;
                result[2 * plane + at] = bl;
            }
        }

        return result;
    }

    // The fingerprint -------------------------------------------------------------------------------------------------------

    /// <summary>SFace's 128 numbers for an aligned face, scaled to length 1 (so a dot product is the cosine similarity).</summary>
    internal float[] Fingerprint(float[] alignedRgb)
    {
        var input = new DenseTensor<float>(alignedRgb, [1, 3, 112, 112]);
        using var results = recognizer.Run([NamedOnnxValue.CreateFromTensor(recognizerInput, input)]);
        var output = results.First().AsEnumerable<float>().ToArray();
        return FaceVectors.Normalized(output);
    }
}
