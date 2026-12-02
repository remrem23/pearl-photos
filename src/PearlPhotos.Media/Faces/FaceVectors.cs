using System.Numerics;
using System.Runtime.InteropServices;

namespace PearlPhotos.Media.Faces;

/// <summary>T205: face fingerprints as numbers: length 1, similarity, and their bytes in the catalog (128 floats, 512 bytes).</summary>
public static class FaceVectors
{
    public const int Length = 128;

    public static float[] Normalized(float[] vector)
    {
        double sum = 0;
        foreach (var value in vector)
        {
            sum += value * value;
        }

        var scale = sum > 0 ? (float)(1 / Math.Sqrt(sum)) : 0f;
        var result = new float[vector.Length];
        for (var index = 0; index < vector.Length; index++)
        {
            result[index] = vector[index] * scale;
        }

        return result;
    }

    /// <summary>The cosine similarity of two fingerprints of length 1: 1 the same, around 0 strangers (SFace: 0.53 joins, T192).</summary>
    public static float Similarity(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var width = Vector<float>.Count;
        var sum = Vector<float>.Zero;
        var index = 0;
        for (; index <= a.Length - width; index += width)
        {
            sum += new Vector<float>(a[index..]) * new Vector<float>(b[index..]);
        }

        var result = Vector.Dot(sum, Vector<float>.One);
        for (; index < a.Length; index++)
        {
            result += a[index] * b[index];
        }

        return result;
    }

    public static byte[] ToBytes(float[] vector) => MemoryMarshal.AsBytes(vector.AsSpan()).ToArray();

    public static float[] FromBytes(byte[] bytes) => MemoryMarshal.Cast<byte, float>(bytes.AsSpan()).ToArray();
}
