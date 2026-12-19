using System;
using System.Collections.Generic;

namespace BackstagePass.WorldTour.Model;

/// <summary>Small deterministic RNG (SplitMix64) so tours generate identically on every machine and runtime.</summary>
public sealed class Rng
{
    ulong _s;
    public Rng(ulong seed) { _s = seed; }

    public ulong NextU64()
    {
        ulong z = (_s += 0x9E3779B97F4A7C15UL);
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    /// <summary>0 &lt;= result &lt; 1.</summary>
    public double NextDouble() => (NextU64() >> 11) * (1.0 / (1UL << 53));

    /// <summary>0 &lt;= result &lt; max.</summary>
    public int Next(int max) => max <= 0 ? 0 : (int)(NextU64() % (ulong)max);

    public T Pick<T>(IReadOnlyList<T> list) => list[Next(list.Count)];

    /// <summary>Stable FNV-1a hash of a string, for deriving sub-seeds.</summary>
    public static ulong Hash(string s)
    {
        ulong h = 14695981039346656037UL;
        foreach (char c in s ?? "") { h ^= c; h *= 1099511628211UL; }
        return h;
    }

    public static ulong Mix(ulong a, string salt) => new Rng(a ^ Hash(salt)).NextU64();
}
