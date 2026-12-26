using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace Sharpie;

internal sealed class PlayerSyncGuests
{
    private static readonly string[] Gates =
    [
        "LightlessSync.GetHandledAddresses",
        "Snowcloak.GetHandledAddresses",
        "MareSynchronos.GetHandledAddresses",
        "MareSempiterne.GetHandledAddresses",
        "PlayerSync.GetHandledAddresses",
    ];

    private readonly IDalamudPluginInterface plugin;
    private readonly IObjectTable objects;
    private readonly Dictionary<nint, (string Hash, long At)> seen = [];
    private HashSet<nint> handled = [];
    private long nextAsk;

    public bool PluginFound { get; private set; }
    public string Status { get; private set; } = "PlayerSync is not answering yet.";

    public PlayerSyncGuests(IDalamudPluginInterface plugin, IObjectTable objects)
    {
        this.plugin = plugin;
        this.objects = objects;
    }

    public void Refresh()
    {
        var now = Environment.TickCount64;
        if (now < nextAsk)
            return;
        nextAsk = now + 2000;

        var found = new HashSet<nint>();
        var answered = false;
        foreach (var gate in Gates)
        {
            try
            {
                var addresses = plugin.GetIpcSubscriber<List<nint>>(gate).InvokeFunc();
                if (addresses == null)
                    continue;
                answered = true;
                foreach (var address in addresses)
                {
                    if (address != 0)
                        found.Add(address);
                }
            }
            catch (Exception)
            {
            }
        }

        handled = found;
        PluginFound = answered;
        if (!answered)
            Status = "PlayerSync is not loaded. Stamps stay on this client.";
    }

    public List<string> NearbyHashes()
    {
        var hashes = new List<string>();
        var here = new HashSet<nint>();
        var now = Environment.TickCount64;
        foreach (var obj in objects)
        {
            if (obj.ObjectKind != ObjectKind.Pc || obj is not IPlayerCharacter player)
                continue;

            var hash = CharacterHash.Of(player);
            if (hash.Length == 0)
                continue;

            here.Add(player.Address);
            if (handled.Contains(player.Address))
                seen[player.Address] = (hash, now);
            else if (seen.TryGetValue(player.Address, out var previous) && (previous.Hash != hash || now - previous.At > 30000))
                seen.Remove(player.Address);

            if (!seen.ContainsKey(player.Address) || hashes.Contains(hash) || hashes.Count >= 100)
                continue;
            hashes.Add(hash);
        }

        var gone = new List<nint>();
        foreach (var pair in seen)
        {
            if (!here.Contains(pair.Key) && now - pair.Value.At > 30000)
                gone.Add(pair.Key);
        }

        foreach (var address in gone)
            seen.Remove(address);

        if (PluginFound)
            Status = hashes.Count == 0
                ? "No PlayerSync pairs nearby. Stamps stay on this client until one is."
                : hashes.Count + " PlayerSync pair" + (hashes.Count == 1 ? "" : "s") + " nearby.";
        return hashes;
    }
}
