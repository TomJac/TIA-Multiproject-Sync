using System.Collections.Generic;

namespace TiaSync.Core;

/// <summary>Deconstruct für KeyValuePair, das netstandard2.0 nicht mitbringt.</summary>
internal static class KeyValuePairExtensions
{
    public static void Deconstruct<TKey, TValue>(this KeyValuePair<TKey, TValue> pair, out TKey key, out TValue value)
    {
        key = pair.Key;
        value = pair.Value;
    }
}
