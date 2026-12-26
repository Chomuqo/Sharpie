using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;

namespace Sharpie;

internal sealed class StampSync : IDisposable
{
    private const string PublishableKey = "sb_publishable_3jsCUrDLOTbLeWyTqDeEtA_u1FU97qm";
    private readonly IPluginLog log;
    private readonly string token;
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        BaseAddress = new Uri("https://ibyzuxlmxodzrhprtcah.supabase.co/functions/v1/"),
        Timeout = TimeSpan.FromSeconds(20),
    };
    private readonly ConcurrentQueue<RemoteBatch> inbox = new();
    private readonly ConcurrentQueue<string> badTargets = new();
    private readonly Dictionary<string, string> known = [];
    private readonly Dictionary<string, RemoteStamp> remotes = [];
    private readonly HashSet<string> liveAuthors = [];
    private readonly HashSet<string> hiddenSelf = [];
    private bool hideSelfRemotes;
    private readonly Dictionary<string, long> retryAt = [];
    private readonly object gate = new();
    private readonly CancellationTokenSource stop = new();
    private string self = "";
    private List<string> nearby = [];
    private string pendingPushTarget = "";
    private List<UvInk>? pendingPush;
    private string pendingClear = "";
    private bool pendingClearAll;
    private bool syncNow = true;
    private long nextSync;
    private string refusedPrint = "";
    private string refusalPrint = "";
    private int refusals;
    private Task? loop;

    public string Status { get; private set; } = "Sync is starting.";
    public int Linked { get; private set; }

    public StampSync(IPluginLog log, string configDirectory)
    {
        this.log = log;
        Directory.CreateDirectory(configDirectory);
        var path = Path.Combine(configDirectory, "sync.token");
        if (File.Exists(path))
            token = File.ReadAllText(path).Trim();
        else
            token = "";
        if (token.Length != 64)
        {
            token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            File.WriteAllText(path, token);
        }

        loop = Task.Run(RunAsync);
    }

    public void SetPresence(string selfHash, List<string> nearbyHashes)
    {
        lock (gate)
        {
            if (self != selfHash || !SameHashes(nearby, nearbyHashes))
                syncNow = true;
            self = selfHash;
            nearby = nearbyHashes;
        }
    }

    public void Push(string targetHash, List<UvInk> layers)
    {
        if (targetHash.Length == 0 || layers.Count == 0)
            return;
        var print = Fingerprint(targetHash, layers);
        lock (gate)
        {
            if (print == refusedPrint)
                return;
            if (print != refusalPrint)
            {
                refusalPrint = "";
                refusals = 0;
            }

            pendingPushTarget = targetHash;
            pendingPush = layers;
            syncNow = true;
        }
    }

    public bool TryTakeBad(out string targetHash)
        => badTargets.TryDequeue(out targetHash!);

    public void ClearTarget(string targetHash)
    {
        if (targetHash.Length == 0)
            return;
        lock (gate)
        {
            pendingClear = targetHash;
            pendingPush = null;
            refusedPrint = "";
            refusalPrint = "";
            refusals = 0;
            syncNow = true;
        }
    }

    public void HideRemotesOn(string targetHash)
    {
        if (targetHash.Length == 0)
            return;
        hideSelfRemotes = true;
        foreach (var stamp in remotes.Values)
        {
            if (stamp.Target == targetHash)
                hiddenSelf.Add(stamp.Id + ":" + stamp.Version);
        }
    }

    public void ClearAll()
    {
        lock (gate)
        {
            pendingClearAll = true;
            pendingPush = null;
            refusedPrint = "";
            refusalPrint = "";
            refusals = 0;
            syncNow = true;
        }
    }

    public void Apply(SkinOverlay overlay, IObjectTable objects)
    {
        while (inbox.TryDequeue(out var batch))
        {
            Linked = batch.Linked;
            Status = batch.Status;
            liveAuthors.Clear();
            foreach (var author in batch.LiveAuthors)
                liveAuthors.Add(author);

            var keep = new HashSet<string>();
            foreach (var pair in batch.Unchanged)
                keep.Add(pair.Key);
            foreach (var stamp in batch.Stamps)
            {
                remotes[stamp.Id] = stamp;
                keep.Add(stamp.Id);
                liveAuthors.Add(stamp.Author);
                if (hideSelfRemotes && stamp.Target == self)
                    hiddenSelf.Add(stamp.Id + ":" + stamp.Version);
            }

            if (hideSelfRemotes)
            {
                foreach (var pair in batch.Unchanged)
                {
                    if (remotes.TryGetValue(pair.Key, out var knownStamp) && knownStamp.Target == self)
                        hiddenSelf.Add(knownStamp.Id + ":" + knownStamp.Version);
                }

                hideSelfRemotes = false;
            }

            var drop = new List<string>();
            foreach (var id in remotes.Keys)
            {
                if (!keep.Contains(id))
                    drop.Add(id);
            }

            foreach (var id in drop)
                remotes.Remove(id);
        }

        foreach (var stamp in remotes.Values)
        {
            if (stamp.Author == self || overlay.HasRemote(stamp.Target, stamp.Author, stamp.Version))
                continue;
            if (stamp.Target == self && hiddenSelf.Contains(stamp.Id + ":" + stamp.Version))
                continue;
            var key = stamp.Author + ":" + stamp.Target + ":" + stamp.Version;
            if (retryAt.TryGetValue(key, out var next) && Environment.TickCount64 < next)
                continue;
            var character = Find(objects, stamp.Target);
            if (character == null)
                continue;
            overlay.ApplyRemote(character, stamp.Target, stamp.Author, stamp.Version, CloneLayers(stamp.Layers));
            if (!overlay.HasRemote(stamp.Target, stamp.Author, stamp.Version))
                retryAt[key] = Environment.TickCount64 + 1000;
        }

        overlay.DropMissingRemotes(liveAuthors);
    }

    private static List<UvInk> CloneLayers(List<UvInk> layers)
    {
        var copy = new List<UvInk>();
        foreach (var layer in layers)
        {
            var pixels = new byte[layer.Pixels.Length];
            Buffer.BlockCopy(layer.Pixels, 0, pixels, 0, pixels.Length);
            copy.Add(new UvInk
            {
                Author = layer.Author,
                Version = layer.Version,
                Slot = layer.Slot,
                Path = layer.Path,
                Width = layer.Width,
                Height = layer.Height,
                X = layer.X,
                Y = layer.Y,
                W = layer.W,
                H = layer.H,
                Pixels = pixels,
            });
        }

        return copy;
    }

    public void Dispose()
    {
        stop.Cancel();
        try
        {
            PostAsync(new { action = "leave", token }, CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception)
        {
        }

        http.Dispose();
        stop.Dispose();
    }

    private async Task RunAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await StepAsync(stop.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Status = "Sync server did not answer.";
                log.Warning(ex, "Sharpie sync failed.");
            }

            try
            {
                await Task.Delay(250, stop.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task StepAsync(CancellationToken ct)
    {
        string selfHash;
        List<string> nearbyHashes;
        string pushTarget;
        List<UvInk>? pushLayers;
        string clearTarget;
        bool clearAll;
        bool sync;
        lock (gate)
        {
            selfHash = self;
            nearbyHashes = [.. nearby];
            pushTarget = pendingPushTarget;
            pushLayers = pendingPush;
            pendingPush = null;
            pendingPushTarget = "";
            clearTarget = pendingClear;
            pendingClear = "";
            clearAll = pendingClearAll;
            pendingClearAll = false;
            sync = syncNow || Environment.TickCount64 >= nextSync;
            syncNow = false;
        }

        if (selfHash.Length == 0)
            return;

        var mutate = clearAll || clearTarget.Length > 0 || (pushLayers != null && pushTarget.Length > 0);
        if (!sync && !mutate)
            return;

        Dictionary<string, string> knownCopy;
        lock (gate)
            knownCopy = new Dictionary<string, string>(known);

        var pulled = await PostAsync(new { action = "sync", token, self = selfHash, nearby = nearbyHashes, known = knownCopy }, ct);
        if (pulled.TryGetProperty("error", out _))
        {
            Status = Text(pulled, "error");
            Remember(pushTarget, pushLayers, clearTarget, clearAll);
            nextSync = Environment.TickCount64 + 2000;
            return;
        }

        nextSync = Environment.TickCount64 + 10000;

        var batch = ReadBatch(pulled);
        inbox.Enqueue(batch);
        lock (gate)
        {
            known.Clear();
            foreach (var stamp in batch.Stamps)
                known[stamp.Id] = stamp.Version;
            foreach (var pair in batch.Unchanged)
                known[pair.Key] = pair.Value;
        }

        if (clearAll)
            await PostAsync(new { action = "clear", token }, ct);
        else if (clearTarget.Length > 0)
            await PostAsync(new { action = "clear", token, target = clearTarget }, ct);

        if (pushLayers == null || pushTarget.Length == 0)
            return;

        var layers = new List<object>();
        foreach (var layer in pushLayers)
        {
            layers.Add(new
            {
                slot = layer.Slot,
                path = layer.Path,
                width = layer.Width,
                height = layer.Height,
                x = layer.X,
                y = layer.Y,
                w = layer.W,
                h = layer.H,
                pixels = Convert.ToBase64String(layer.Pixels),
            });
        }

        var pushed = await PostAsync(new { action = "push", token, target = pushTarget, layers }, ct);
        if (pushed.TryGetProperty("error", out _))
        {
            var error = Text(pushed, "error");
            if (error.Contains("Bad stamp", StringComparison.Ordinal))
            {
                badTargets.Enqueue(pushTarget);
                Status = "The server refused that stamp, so it was removed.";
                return;
            }

            var print = Fingerprint(pushTarget, pushLayers);
            var stop = false;
            lock (gate)
            {
                refusals = print == refusalPrint ? refusals + 1 : 1;
                refusalPrint = print;
                if (refusals >= 3)
                {
                    refusedPrint = print;
                    stop = true;
                }
            }

            Status = stop
                ? "The server refused that stamp 3 times. Change the stamp to send it again."
                : error;
            if (!stop)
                Remember(pushTarget, pushLayers, "", false);
            return;
        }

        lock (gate)
        {
            refusalPrint = "";
            refusals = 0;
        }
    }

    private static string Fingerprint(string targetHash, List<UvInk> layers)
    {
        var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        hash.AppendData(System.Text.Encoding.UTF8.GetBytes(targetHash));
        foreach (var layer in layers)
        {
            hash.AppendData(System.Text.Encoding.UTF8.GetBytes(layer.Slot + "|" + layer.Path + "|" + layer.Width + "|" + layer.Height + "|" + layer.X + "|" + layer.Y + "|" + layer.W + "|" + layer.H + "|"));
            hash.AppendData(layer.Pixels);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private void Remember(string pushTarget, List<UvInk>? pushLayers, string clearTarget, bool clearAll)
    {
        lock (gate)
        {
            if (pushLayers != null && pendingPush == null)
            {
                pendingPushTarget = pushTarget;
                pendingPush = pushLayers;
            }

            if (clearAll)
                pendingClearAll = true;
            else if (clearTarget.Length > 0 && pendingClear.Length == 0)
                pendingClear = clearTarget;

            syncNow = true;
        }
    }

    private RemoteBatch ReadBatch(JsonElement doc)
    {
        var batch = new RemoteBatch
        {
            Replace = true,
            Linked = doc.TryGetProperty("linked", out var linked) && linked.ValueKind == JsonValueKind.Number ? linked.GetInt32() : 0,
            Status = LinkedStatus(linkedCount(doc)),
        };

        if (doc.TryGetProperty("live", out var live) && live.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in live.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } author)
                    batch.LiveAuthors.Add(author);
            }
        }

        if (doc.TryGetProperty("gone", out var gone) && gone.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in gone.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } author)
                    batch.Gone.Add(author);
            }
        }

        if (doc.TryGetProperty("unchanged", out var unchanged) && unchanged.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in unchanged.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.String)
                    batch.Unchanged[property.Name] = property.Value.GetString() ?? "";
            }
        }

        if (!doc.TryGetProperty("stamps", out var stamps) || stamps.ValueKind != JsonValueKind.Array)
            return batch;

        foreach (var item in stamps.EnumerateArray())
        {
            var stamp = new RemoteStamp
            {
                Id = Text(item, "id"),
                Author = Text(item, "author"),
                Target = Text(item, "target"),
                Version = Text(item, "updated"),
            };
            if (stamp.Id.Length == 0 || stamp.Author.Length == 0 || stamp.Target.Length == 0)
                continue;
            if (!item.TryGetProperty("layers", out var layers) || layers.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var layer in layers.EnumerateArray())
            {
                var ink = ReadLayer(layer, stamp.Author, stamp.Version);
                if (ink != null)
                    stamp.Layers.Add(ink);
            }

            if (stamp.Layers.Count > 0)
                batch.Stamps.Add(stamp);
        }

        return batch;
    }

    private static UvInk? ReadLayer(JsonElement layer, string author, string version)
    {
        var pixels = Text(layer, "pixels");
        if (pixels.Length == 0)
            return null;

        byte[] data;
        try
        {
            data = Convert.FromBase64String(pixels);
        }
        catch (FormatException)
        {
            return null;
        }

        var ink = new UvInk
        {
            Author = author,
            Version = version,
            Slot = Text(layer, "slot"),
            Path = Text(layer, "path"),
            Width = Number(layer, "width"),
            Height = Number(layer, "height"),
            X = Number(layer, "x"),
            Y = Number(layer, "y"),
            W = Number(layer, "w"),
            H = Number(layer, "h"),
            Pixels = data,
        };
        if (ink.W <= 0 || ink.H <= 0 || ink.Width <= 0 || ink.Height <= 0 || data.Length < ink.W * ink.H * 4)
            return null;
        return ink;
    }

    private static int linkedCount(JsonElement doc)
        => doc.TryGetProperty("linked", out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : 0;

    private static string LinkedStatus(int linked)
    {
        if (linked <= 0)
            return "No nearby Sharpie pair is linked yet.";
        return linked + " nearby Sharpie pair" + (linked == 1 ? "" : "s") + " can see stamps.";
    }

    private async Task<JsonElement> PostAsync(object body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "sharpie");
        request.Headers.TryAddWithoutValidation("apikey", PublishableKey);
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + PublishableKey);
        request.Content = JsonContent.Create(body);
        using var response = await http.SendAsync(request, ct);
        var doc = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        if (doc.ValueKind != JsonValueKind.Object)
            throw new HttpRequestException("Sharpie sync refused the request.");
        return doc;
    }

    private static bool SameHashes(List<string> left, List<string> right)
    {
        if (left.Count != right.Count)
            return false;
        foreach (var hash in left)
        {
            if (!right.Contains(hash))
                return false;
        }

        return true;
    }

    private static IPlayerCharacter? Find(IObjectTable objects, string hash)
    {
        foreach (var obj in objects)
        {
            if (obj is IPlayerCharacter player && CharacterHash.Of(player) == hash)
                return player;
        }

        return null;
    }

    private static string Text(JsonElement doc, string field)
    {
        return doc.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim() ?? ""
            : "";
    }

    private static int Number(JsonElement doc, string field)
    {
        return doc.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : 0;
    }

    private sealed class RemoteBatch
    {
        public bool Replace;
        public int Linked;
        public string Status = "";
        public List<string> LiveAuthors = [];
        public List<string> Gone = [];
        public List<RemoteStamp> Stamps = [];
        public Dictionary<string, string> Unchanged = [];
    }

    private sealed class RemoteStamp
    {
        public string Id = "";
        public string Author = "";
        public string Target = "";
        public string Version = "";
        public List<UvInk> Layers = [];
    }
}
