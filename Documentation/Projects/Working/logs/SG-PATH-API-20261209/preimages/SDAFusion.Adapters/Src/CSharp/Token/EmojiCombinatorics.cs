using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using SDAFusion.Adapters.Domain;

namespace SDAFusion.Adapters.Token;
internal static class EmojiCombinatorics
{
    internal static object[] List(object source) => D.Items(source);
    internal static long Seed(object[] code, object[] list, int[] ordinals = null, bool ordered = false)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in list)
            map[D.Str(e, "Emoji")] = D.Integer(D.Get(e, "Ordinal"));
        ordinals ??= code.Select(e => map.TryGetValue(D.Text(e), out var n) ? n : throw new InvalidOperationException("Emoji '" + D.Text(e) + "' not found in EmojiList")).ToArray();
        double seed = 0;
        for (int i = 0; i < ordinals.Length; i++)
            seed += ordinals[i] * Math.Pow(list.Length, i);
        return checked((long)seed);
    }

    internal static object FromSeed(long seed, int size, object[] list, object[] used, bool ordered = false, bool indexSeed = false)
    {
        var emojiCount = list.Length;
        D.Need(emojiCount > 0, "Empty EmojiList.");
        var ordinalMap = new Dictionary<int, int>();
        if (!indexSeed)
            for (int i = 0; i < emojiCount; i++)
            {
                int ordinal = D.Integer(D.Get(list[i], "Ordinal"));
                if (ordinalMap.ContainsKey(ordinal))
                    throw new InvalidOperationException("Duplicate emoji Ordinal '" + ordinal + "' found in EmojiList.");
                ordinalMap[ordinal] = i;
            }

        var indexes = new int[size];
        var ordinals = new int[size];
        var code = new string[size];
        long n = seed;
        for (int i = 0; i < size; i++)
        {
            int digit = (int)(n % emojiCount);
            int index;
            if (indexSeed)
                index = digit;
            else if (!ordinalMap.TryGetValue(digit, out index))
                throw new InvalidOperationException("Ordinal '" + digit + "' decoded from EID '" + seed + "' was not found in EmojiList.");
            indexes[i] = index;
            ordinals[i] = D.Integer(D.Get(list[index], "Ordinal"));
            code[i] = D.Str(list[index], "Emoji");
            n = (long)Math.Floor((double)n / emojiCount);
        }

        long id = 0, power = 1, key = 0;
        for (int i = 0; i < size; i++)
        {
            id += ordinals[i] * power;
            power *= emojiCount;
        }

        foreach (var ordinal in ordinals.OrderBy(v => v))
            key = key * emojiCount + ordinal;
        bool fresh = !used.Any(v => D.Text(v).Equals(key.ToString(), StringComparison.OrdinalIgnoreCase));
        return D.Map("IsNew", fresh, "Id", id, "CanonicalKey", key, "Code", code, "Ordinals", ordinals, "Indexes", indexes);
    }

    internal static object RandomSet(int size, object[] list, object[] used, bool ordered)
    {
        BigInteger combinations = 1;
        if (ordered)
        {
            for (int i = 0; i < size; i++)
                combinations *= list.Length - i;
        }
        else
            for (int i = 1; i <= size; i++)
                combinations = combinations * (list.Length - i + 1) / i;
        var maximum = (long)BigInteger.Min(combinations, long.MaxValue);
        D.Need(maximum > 0, "Random maximum must be positive.");
        var watch = Stopwatch.StartNew();
        int attempts = 0;
        object result;
        do
        {
            result = FromSeed(Random.Shared.NextInt64(maximum), size, list, used, ordered, true);
            attempts++;
        }
        while (!D.Truth(D.Get(result, "IsNew")));
        watch.Stop();
        D.Set(result, "Attempts", attempts);
        D.Set(result, "DurationMs", watch.ElapsedMilliseconds);
        return result;
    }
}
