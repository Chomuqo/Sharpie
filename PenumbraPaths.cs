using System;
using System.Collections.Generic;
using Dalamud.Plugin;

namespace Sharpie;

internal static class PenumbraPaths
{
    private static IDalamudPluginInterface? plugin;
    private static readonly Dictionary<string, string[]> cache = new(StringComparer.OrdinalIgnoreCase);

    public static void Bind(IDalamudPluginInterface dalamud)
    {
        plugin = dalamud;
        cache.Clear();
    }

    public static string[] Reverse(string path, ushort objectIndex)
    {
        if (plugin == null || path.Length == 0)
            return [];

        var key = objectIndex + "|" + path;
        if (cache.TryGetValue(key, out var cached))
            return cached;

        var resolved = Query(path, objectIndex);
        if (resolved.Length == 0)
        {
            var flipped = path.Contains('/') ? path.Replace('/', '\\') : path.Replace('\\', '/');
            if (!flipped.Equals(path, StringComparison.Ordinal))
                resolved = Query(flipped, objectIndex);
        }

        if (cache.Count > 512)
            cache.Clear();
        cache[key] = resolved;
        return resolved;
    }

    private static string[] Query(string path, ushort objectIndex)
    {
        try
        {
            var list = plugin!.GetIpcSubscriber<string, int, List<string>>("Penumbra.ReverseResolveGameObjectPath")
                .InvokeFunc(path, objectIndex);
            if (list != null && list.Count > 0)
                return list.ToArray();
        }
        catch
        {
            // Older or mismatched Penumbra builds may return a different collection type.
        }

        try
        {
            return plugin!.GetIpcSubscriber<string, int, string[]>("Penumbra.ReverseResolveGameObjectPath")
                .InvokeFunc(path, objectIndex) ?? [];
        }
        catch
        {
            return [];
        }
    }
}
