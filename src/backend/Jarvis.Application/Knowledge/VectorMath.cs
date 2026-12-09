using System.Numerics;
using System.Runtime.InteropServices;

namespace Jarvis.Application.Knowledge;

public static class VectorMath
{
    public static byte[] ToBytes(ReadOnlySpan<float> values)
    {
        if (values.IsEmpty)
        {
            return [];
        }

        return MemoryMarshal.AsBytes(values).ToArray();
    }

    public static ReadOnlySpan<float> FromBytes(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0 || bytes.Length % sizeof(float) != 0)
        {
            return ReadOnlySpan<float>.Empty;
        }

        return MemoryMarshal.Cast<byte, float>(bytes.AsSpan());
    }

    public static float CosineSimilarity(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.IsEmpty || a.Length != b.Length)
        {
            return 0f;
        }

        var dot = 0f;
        var normA = 0f;
        var normB = 0f;

        var i = 0;
        var simdLength = Vector<float>.Count;
        if (Vector.IsHardwareAccelerated && a.Length >= simdLength)
        {
            var vDot = Vector<float>.Zero;
            var vNormA = Vector<float>.Zero;
            var vNormB = Vector<float>.Zero;

            for (; i <= a.Length - simdLength; i += simdLength)
            {
                var va = new Vector<float>(a.Slice(i, simdLength));
                var vb = new Vector<float>(b.Slice(i, simdLength));
                vDot += va * vb;
                vNormA += va * va;
                vNormB += vb * vb;
            }

            dot = Vector.Sum(vDot);
            normA = Vector.Sum(vNormA);
            normB = Vector.Sum(vNormB);
        }

        for (; i < a.Length; i++)
        {
            var va = a[i];
            var vb = b[i];
            dot += va * vb;
            normA += va * va;
            normB += vb * vb;
        }

        if (normA <= 0f || normB <= 0f)
        {
            return 0f;
        }

        var denom = MathF.Sqrt(normA) * MathF.Sqrt(normB);
        return denom <= 0f ? 0f : dot / denom;
    }
}
