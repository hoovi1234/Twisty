using System;
using System.Collections.Generic;

namespace Twisty;

public static class Extensions
{
    /// <summary>
    /// Adds a key/value pair to a dictionary, or returns false if the key is already present.
    /// (net472 has no Dictionary.TryAdd.)
    /// </summary>
    /// <exception cref="ArgumentNullException">key is null.</exception>
    public static bool TryAdd<TKey, TValue>(this IDictionary<TKey, TValue> dict, TKey key, TValue value)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));

        if (dict.ContainsKey(key))
            return false;

        dict.Add(key, value);
        return true;
    }
}
