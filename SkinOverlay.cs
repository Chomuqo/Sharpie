using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.FFXIV.Client.System.Resource.Handle;
using Lumina.Data;
using Lumina.Data.Files;
using SceneObjectType = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.ObjectType;
using GpuTexture = FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Texture;

namespace Sharpie;

internal enum StatusKind
{
    Idle,
    Good,
    Warn,
    Bad,
}

internal sealed class SkinOverlay : IDisposable
{
    private readonly IObjectTable objects;
    private readonly IDataManager data;
    private readonly IPluginLog log;
    private readonly BodyPicker picker;
    private readonly Func<ICharacter, string> identify;
    private readonly Dictionary<ulong, Overlay> overlays = [];

    public const string LocalAuthor = "local";
    public string Status { get; private set; } = "Pick someone nearby and stamp them. Clear puts the original skin back.";
    public StatusKind Kind { get; private set; } = StatusKind.Idle;
    public int StampedCount => overlays.Count;

    public SkinOverlay(IObjectTable objects, IDataManager data, IPluginLog log, BodyPicker picker, Func<ICharacter, string> identify)
    {
        this.objects = objects;
        this.data = data;
        this.log = log;
        this.picker = picker;
        this.identify = identify;
    }

    public bool IsStamped(ulong id) => overlays.ContainsKey(id);

    public int LocalCount(ulong id)
        => overlays.TryGetValue(id, out var overlay)
            ? overlay.Layers.FindAll(layer => layer.Author == LocalAuthor).Select(layer => layer.Group).Distinct().Count()
            : 0;

    public bool HasLocal(ulong id)
        => overlays.TryGetValue(id, out var overlay) && overlay.Layers.Exists(layer => layer.Author == LocalAuthor);

    public string HashOf(ulong id)
        => overlays.TryGetValue(id, out var overlay) ? overlay.Hash : "";

    public ulong IdOf(string hash)
    {
        if (hash.Length == 0)
            return 0;
        foreach (var overlay in overlays.Values)
        {
            if (overlay.Hash == hash)
                return overlay.Id;
        }

        return 0;
    }

    public List<UvInk> LocalLayers(ulong id)
    {
        var layers = new List<UvInk>();
        if (!overlays.TryGetValue(id, out var overlay))
            return layers;
        foreach (var layer in overlay.Layers)
        {
            if (layer.Author == LocalAuthor)
                layers.Add(layer);
        }

        return layers;
    }

    public bool HasRemote(string targetHash, string author, string version)
    {
        foreach (var overlay in overlays.Values)
        {
            if (overlay.Hash != targetHash)
                continue;
            foreach (var layer in overlay.Layers)
            {
                if (layer.Author == author && layer.Version == version)
                    return true;
            }
        }

        return false;
    }

    public void Note(string text) => SetStatus(text, StatusKind.Warn);

    public void Stamp(ICharacter character, StampDesign design)
    {
        try
        {
            StampCore(character, design);
        }
        catch (Exception ex)
        {
            log.Error(ex, "Sharpie stamp failed.");
            SetStatus("Stamp failed: " + ex.Message, StatusKind.Bad);
        }
    }

    public void Clear(ulong id, bool everything = false)
    {
        if (!overlays.TryGetValue(id, out var overlay))
        {
            SetStatus("Nothing to clear.", StatusKind.Warn);
            return;
        }

        if (everything)
            overlay.Layers.Clear();
        else
            overlay.Layers.RemoveAll(layer => layer.Author == LocalAuthor);

        if (overlay.Layers.Count == 0)
        {
            overlays.Remove(id);
            Restore(overlay);
            SetStatus("Cleared " + overlay.Name + ".", StatusKind.Good);
            return;
        }

        var character = objects.SearchById(id) as ICharacter;
        if (character == null || !Rebuild(character, overlay))
        {
            overlays.Remove(id);
            Restore(overlay);
            SetStatus("Cleared " + overlay.Name + ".", StatusKind.Good);
            return;
        }

        SetStatus(everything ? "Cleared " + overlay.Name + "." : "Cleared your stamp on " + overlay.Name + ".", StatusKind.Good);
    }

    public int UndoLast(ulong id)
    {
        if (!overlays.TryGetValue(id, out var overlay))
            return 0;

        var group = "";
        for (var i = overlay.Layers.Count - 1; i >= 0; i--)
        {
            if (overlay.Layers[i].Author != LocalAuthor)
                continue;
            group = overlay.Layers[i].Group;
            break;
        }

        if (group.Length == 0)
            return 0;

        overlay.Layers.RemoveAll(layer => layer.Author == LocalAuthor && layer.Group == group);
        var left = overlay.Layers.FindAll(layer => layer.Author == LocalAuthor).Select(layer => layer.Group).Distinct().Count();
        var character = objects.SearchById(id) as ICharacter;
        if (overlay.Layers.Count == 0 || character == null || !Rebuild(character, overlay))
        {
            overlays.Remove(id);
            Restore(overlay);
        }

        SetStatus(left == 0 ? "Removed the last stamp on " + overlay.Name + "." : left + " stamps left on " + overlay.Name + ".", StatusKind.Good);
        return left;
    }

    public int DropBad(ulong id)
    {
        var left = UndoLast(id);
        if (left == 0 && !HasLocal(id))
            SetStatus("That stamp was refused and removed.", StatusKind.Warn);
        else if (overlays.ContainsKey(id))
            SetStatus("That stamp was refused and removed. " + left + " left.", StatusKind.Warn);
        return left;
    }

    public void ClearAll()
    {
        foreach (var overlay in overlays.Values)
            Restore(overlay);
        overlays.Clear();
        SetStatus("Cleared every stamp.", StatusKind.Good);
    }

    public void ApplyRemote(ICharacter character, string targetHash, string author, string version, List<UvInk> layers)
    {
        if (layers.Count == 0 || author.Length == 0 || author == LocalAuthor)
            return;

        var id = character.GameObjectId;
        if (!overlays.TryGetValue(id, out var overlay))
        {
            overlay = new Overlay
            {
                Id = id,
                Name = character.Name.ToString(),
                Hash = targetHash,
            };
        }

        if (overlay.Layers.Exists(layer => layer.Author == author && layer.Version == version))
            return;

        overlay.Hash = targetHash;
        overlay.Layers.RemoveAll(layer => layer.Author == author);
        foreach (var layer in layers)
        {
            layer.Author = author;
            layer.Version = version;
            overlay.Layers.Add(layer);
        }

        if (!Rebuild(character, overlay))
        {
            overlay.Layers.RemoveAll(layer => layer.Author == author);
            if (overlay.Layers.Count == 0)
            {
                overlays.Remove(id);
                Restore(overlay);
            }
            else
            {
                Rebuild(character, overlay);
                overlays[id] = overlay;
            }

            return;
        }

        overlays[id] = overlay;
    }

    public void DropRemote(string author)
    {
        var drop = new List<ulong>();
        foreach (var overlay in overlays.Values)
        {
            var before = overlay.Layers.Count;
            overlay.Layers.RemoveAll(layer => layer.Author == author);
            if (overlay.Layers.Count == before)
                continue;

            if (overlay.Layers.Count == 0)
            {
                Restore(overlay);
                drop.Add(overlay.Id);
                continue;
            }

            var character = objects.SearchById(overlay.Id) as ICharacter;
            if (character == null || !Rebuild(character, overlay))
            {
                Restore(overlay);
                drop.Add(overlay.Id);
            }
        }

        foreach (var id in drop)
            overlays.Remove(id);
    }

    public void DropMissingRemotes(HashSet<string> liveAuthors)
    {
        var authors = new HashSet<string>();
        foreach (var overlay in overlays.Values)
        {
            foreach (var layer in overlay.Layers)
            {
                if (layer.Author != LocalAuthor)
                    authors.Add(layer.Author);
            }
        }

        foreach (var author in authors)
        {
            if (!liveAuthors.Contains(author))
                DropRemote(author);
        }
    }

    public void Tick()
    {
        if (overlays.Count == 0)
            return;

        var drop = new List<ulong>();
        foreach (var overlay in overlays.Values)
        {
            var character = objects.SearchById(overlay.Id) as ICharacter;
            if (character == null)
            {
                Restore(overlay);
                drop.Add(overlay.Id);
                SetStatus(overlay.Name + " left. Stamp restored.", StatusKind.Warn);
                continue;
            }

            var now = Environment.TickCount64;
            if (now >= overlay.NextShareCheck)
            {
                overlay.NextShareCheck = now + 250;
                var shared = SharedWith(character, overlay);
                if (shared != null)
                {
                    Restore(overlay);
                    drop.Add(overlay.Id);
                    SetStatus("Restored " + overlay.Name + ". That skin is now shared with " + shared + ".", StatusKind.Warn);
                    continue;
                }
            }

            if (!StillApplied(character, overlay))
                Reapply(character, overlay);
        }

        foreach (var id in drop)
            overlays.Remove(id);
    }

    public void Dispose()
    {
        ClearAll();
    }

    private void SetStatus(string text, StatusKind kind)
    {
        Status = text;
        Kind = kind;
    }

    public bool TryLoadSkin(string path, out byte[] pixels, out int width, out int height)
    {
        pixels = [];
        width = 0;
        height = 0;
        var tex = LoadTex(path);
        if (tex == null)
            return false;

        width = tex.Header.Width;
        height = tex.Header.Height;
        var image = tex.ImageData;
        if (width == 0 || height == 0 || image == null || image.Length < width * height * 4)
            return false;

        pixels = image;
        return true;
    }

    private unsafe void StampCore(ICharacter character, StampDesign design)
    {
        var id = character.GameObjectId;
        if (!design.HasInk)
        {
            SetStatus("Draw something on the canvas first.", StatusKind.Warn);
            return;
        }

        var bindings = FindDiffuses(character);
        var posed = picker.PoseSkin(character);
        if (posed.Count == 0)
        {
            SetStatus("Could not read " + character.Name + "'s body mesh.", StatusKind.Bad);
            return;
        }

        var occluders = new List<PosedTri>();
        foreach (var skin in posed)
            occluders.AddRange(skin.Triangles);

        if (!overlays.TryGetValue(id, out var overlay))
        {
            overlay = new Overlay
            {
                Id = id,
                Name = character.Name.ToString(),
                Hash = identify(character),
            };
        }

        overlay.Hash = identify(character);
        var localGroups = overlay.Layers.FindAll(layer => layer.Author == LocalAuthor).Select(layer => layer.Group).Distinct().Count();
        if (localGroups >= 8)
        {
            SetStatus("Eight stamps is the limit on one person. Undo one before adding another.", StatusKind.Warn);
            return;
        }

        var group = Environment.TickCount64.ToString();
        var painted = false;
        foreach (var binding in bindings)
        {
            var skin = posed.Find(item => item.Diffuse.Equals(binding.Path, StringComparison.OrdinalIgnoreCase));
            if (skin == null)
                continue;

            var other = FindOtherUser(character, binding.Handle);
            if (other != null)
            {
                if (binding.Path.Equals(design.Slot, StringComparison.OrdinalIgnoreCase) || binding.Slot.Equals(design.Slot, StringComparison.OrdinalIgnoreCase))
                {
                    if (overlay.Layers.Count > 0)
                        Rebuild(character, overlay);
                    else
                    {
                        overlays.Remove(id);
                        Restore(overlay);
                    }

                    SetStatus("Refused. " + character.Name + " shares that skin texture with " + other + ".", StatusKind.Warn);
                    return;
                }

                continue;
            }

            if (!TryLoadSkin(binding.Path, out _, out var width, out var height))
                continue;

            var ink = new byte[width * height * 4];
            if (!StampProjector.BakeInk(ink, width, height, design, skin.Triangles, occluders, picker))
                continue;

            var crop = UvInk.Crop(LocalAuthor, binding.Slot, binding.Path, ink, width, height);
            if (crop == null)
                continue;

            crop.Group = group;
            overlay.Layers.Add(crop);
            painted = true;
        }

        if (overlay.Layers.FindAll(layer => layer.Author == LocalAuthor).Count > 8)
        {
            overlay.Layers.RemoveAll(layer => layer.Author == LocalAuthor && layer.Group == group);
            SetStatus("Eight stamps is the limit on one person. Undo one before adding another.", StatusKind.Warn);
            return;
        }

        if (!painted || !Rebuild(character, overlay))
        {
            overlay.Layers.RemoveAll(layer => layer.Author == LocalAuthor && layer.Group == group);
            if (overlay.Layers.Count == 0)
            {
                overlays.Remove(id);
                Restore(overlay);
            }
            else
            {
                Rebuild(character, overlay);
            }

            SetStatus("The stamp did not land on " + character.Name + "'s skin.", StatusKind.Warn);
            return;
        }

        overlays[id] = overlay;
        var count = overlay.Layers.FindAll(layer => layer.Author == LocalAuthor).Select(layer => layer.Group).Distinct().Count();
        SetStatus("Stamped " + overlay.Name + ". " + count + (count == 1 ? " mark." : " marks."), StatusKind.Good);
        log.Information("Sharpie stamped {Name}.", overlay.Name);
    }

    private unsafe bool Rebuild(ICharacter character, Overlay overlay)
    {
        Restore(overlay);
        var bindings = FindDiffuses(character);
        foreach (var binding in bindings)
        {
            var layers = overlay.Layers.FindAll(layer => layer.Matches(binding.Slot, binding.Path));
            if (layers.Count == 0)
                continue;

            var other = FindOtherUser(character, binding.Handle);
            if (other != null)
                continue;

            if (!TryBuildClone(binding.Path, layers, out var clone, out var error))
            {
                SetStatus("Could not stamp " + binding.Slot + ": " + error, StatusKind.Bad);
                continue;
            }

            if (!TrySwap(binding.Handle, clone, out var original, out error))
            {
                clone->DecRef();
                SetStatus("Could not swap " + binding.Slot + ": " + error, StatusKind.Bad);
                continue;
            }

            overlay.Swaps.Add(new SlotSwap
            {
                Slot = binding.Slot,
                Path = binding.Path,
                Handle = (nint)binding.Handle,
                Original = (nint)original,
                Clone = (nint)clone,
            });
        }

        return overlay.Swaps.Count > 0;
    }

    private unsafe void Reapply(ICharacter character, Overlay overlay)
    {
        var bindings = FindDiffuses(character);
        var now = Environment.TickCount64;
        foreach (var swap in overlay.Swaps)
        {
            var binding = FindBinding(bindings, swap);
            if (binding.Handle == null)
                continue;

            if (!CanRead(binding.Handle, 0x140) || binding.Handle->Texture == null)
                continue;

            var clone = (GpuTexture*)swap.Clone;
            if (binding.Handle->Texture == clone && Alive(clone))
            {
                swap.Handle = (nint)binding.Handle;
                continue;
            }

            if (swap.Handle != 0 && swap.Handle != (nint)binding.Handle)
                AbandonDeadHandle(swap);

            clone = (GpuTexture*)swap.Clone;
            if (Alive(clone) && TryAttach(swap, binding.Handle))
                continue;

            if (now < overlay.NextBake)
                continue;

            overlay.NextBake = now + 500;
            ReleaseSwap(swap, restorePointer: swap.Handle == (nint)binding.Handle);

            var layers = overlay.Layers.FindAll(layer => layer.Matches(swap.Slot, swap.Path));
            if (layers.Count == 0)
            {
                SetStatus("Redraw lost the stamp on " + overlay.Name + ": the drawing is gone.", StatusKind.Bad);
                continue;
            }

            if (!TryBuildClone(swap.Path, layers, out clone, out var error))
            {
                SetStatus("Redraw lost the stamp on " + overlay.Name + ": " + error, StatusKind.Bad);
                continue;
            }

            if (!TrySwap(binding.Handle, clone, out var original, out error))
            {
                clone->DecRef();
                SetStatus("Redraw lost the stamp on " + overlay.Name + ": " + error, StatusKind.Bad);
                continue;
            }

            swap.Handle = (nint)binding.Handle;
            swap.Original = (nint)original;
            swap.Clone = (nint)clone;
        }
    }

    private unsafe void AbandonDeadHandle(SlotSwap swap)
    {
        var original = (GpuTexture*)swap.Original;
        var clone = (GpuTexture*)swap.Clone;
        if (Alive(original))
            original->DecRef();

        swap.Handle = 0;
        swap.Original = 0;
        if (!Alive(clone))
            swap.Clone = 0;
    }

    private unsafe bool TryAttach(SlotSwap swap, TextureResourceHandle* handle)
    {
        var clone = (GpuTexture*)swap.Clone;
        if (!Alive(clone) || !TrySwap(handle, clone, out var original, out _))
            return false;

        var oldOriginal = (GpuTexture*)swap.Original;
        swap.Handle = (nint)handle;
        swap.Original = (nint)original;
        swap.Clone = (nint)clone;
        if (Alive(oldOriginal))
            oldOriginal->DecRef();
        return true;
    }

    private static DiffuseBinding FindBinding(List<DiffuseBinding> bindings, SlotSwap swap)
    {
        foreach (var binding in bindings)
        {
            if (binding.Slot.Equals(swap.Slot, StringComparison.OrdinalIgnoreCase)
                && binding.Path.Equals(swap.Path, StringComparison.OrdinalIgnoreCase))
                return binding;
        }

        foreach (var binding in bindings)
        {
            if (binding.Path.Equals(swap.Path, StringComparison.OrdinalIgnoreCase))
                return binding;
        }

        return default;
    }

    private unsafe bool StillApplied(ICharacter character, Overlay overlay)
    {
        var bindings = FindDiffuses(character);
        foreach (var swap in overlay.Swaps)
        {
            var applied = false;
            foreach (var binding in bindings)
            {
                if (!binding.Path.Equals(swap.Path, StringComparison.OrdinalIgnoreCase) || binding.Handle == null || !CanRead(binding.Handle, 0x140))
                    continue;
                if (binding.Handle->Texture == (GpuTexture*)swap.Clone && Alive((GpuTexture*)swap.Clone))
                {
                    applied = true;
                    break;
                }
            }

            if (!applied)
                return false;
        }

        return overlay.Swaps.Count > 0;
    }

    private unsafe string? SharedWith(ICharacter character, Overlay overlay)
    {
        var bindings = FindDiffuses(character);
        foreach (var swap in overlay.Swaps)
        {
            var binding = bindings.Find(item => item.Path.Equals(swap.Path, StringComparison.OrdinalIgnoreCase));
            if (binding.Handle == null)
                continue;

            var other = FindOtherUser(character, binding.Handle);
            if (other != null)
                return other;
        }

        return null;
    }

    private unsafe string? FindOtherUser(ICharacter self, TextureResourceHandle* handle)
    {
        if (handle == null)
            return null;

        foreach (var obj in objects)
        {
            if (obj is not ICharacter other || other.Address == 0 || other.GameObjectId == self.GameObjectId)
                continue;

            foreach (var binding in FindDiffuses(other))
            {
                if (binding.Handle == handle)
                    return other.Name.ToString();
            }
        }

        return null;
    }

    private unsafe void Restore(Overlay overlay)
    {
        foreach (var swap in overlay.Swaps)
            ReleaseSwap(swap, restorePointer: true);
        overlay.Swaps.Clear();
    }

    private unsafe void ReleaseSwap(SlotSwap swap, bool restorePointer)
    {
        var handle = (TextureResourceHandle*)swap.Handle;
        var original = (GpuTexture*)swap.Original;
        var clone = (GpuTexture*)swap.Clone;

        if (restorePointer && CanRead(handle, 0x140) && Alive(clone) && handle->Texture == clone && Alive(original))
        {
            original->IncRef();
            var previous = (GpuTexture*)Interlocked.Exchange(ref *(nint*)(&handle->Texture), (nint)original);
            if (previous == clone)
                clone->DecRef();
            else if (previous != null)
                Interlocked.Exchange(ref *(nint*)(&handle->Texture), (nint)previous);
        }

        if (Alive(clone))
            clone->DecRef();

        if (Alive(original))
            original->DecRef();

        swap.Handle = 0;
        swap.Original = 0;
        swap.Clone = 0;
    }

    private unsafe bool TrySwap(TextureResourceHandle* handle, GpuTexture* clone, out GpuTexture* original, out string error)
    {
        original = null;
        error = "";
        if (!CanRead(handle, 0x140) || !Alive(handle->Texture) || !Alive(clone))
        {
            error = "texture handle is not readable";
            return false;
        }

        original = handle->Texture;
        original->IncRef();
        clone->IncRef();
        var previous = (GpuTexture*)Interlocked.Exchange(ref *(nint*)(&handle->Texture), (nint)clone);
        if (previous != original)
        {
            if (previous != null)
                Interlocked.Exchange(ref *(nint*)(&handle->Texture), (nint)previous);
            clone->DecRef();
            original->DecRef();
            original = null;
            error = "texture changed while swapping";
            return false;
        }

        previous->DecRef();
        return true;
    }

    private unsafe bool TryBuildClone(string path, List<UvInk> layers, out GpuTexture* clone, out string error)
    {
        clone = null;
        error = "";
        if (!TryLoadSkin(path, out var pixels, out var width, out var height))
        {
            error = "could not load " + path;
            return false;
        }

        var stamped = new byte[width * height * 4];
        Buffer.BlockCopy(pixels, 0, stamped, 0, stamped.Length);
        foreach (var layer in layers)
            UvInk.Composite(stamped, width, height, layer);

        if (Device.Instance() == null)
        {
            error = "graphics device is not ready";
            return false;
        }

        clone = GpuTexture.CreateTexture2D(
            width,
            height,
            1,
            TextureFormat.B8G8R8A8_UNORM,
            TextureFlags.TextureType2D | TextureFlags.Managed | TextureFlags.Immutable,
            7);
        if (clone == null)
        {
            error = "CreateTexture2D failed";
            return false;
        }

        fixed (byte* dataPtr = stamped)
        {
            if (!clone->InitializeContents(dataPtr))
            {
                clone->DecRef();
                clone = null;
                error = "InitializeContents failed";
                return false;
            }
        }

        return true;
    }

    private TexFile? LoadTex(string path)
    {
        try
        {
            if (SkinProbe.IsDiskPath(path) || Path.IsPathRooted(path))
            {
                if (!File.Exists(path))
                    return null;

                var disk = data.GameData.GetFileFromDisk<TexFile>(path, Path.GetFileName(path));
                if (disk != null)
                    return disk;

                return LoadTexBytes(File.ReadAllBytes(path));
            }

            return data.GetFile<TexFile>(path);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Sharpie could not load {Path}.", path);
            return null;
        }
    }

    private static TexFile? LoadTexBytes(byte[] bytes)
    {
        if (bytes.Length < 80)
            return null;

        var tex = new TexFile();
        typeof(FileResource).GetProperty("Data")?.SetValue(tex, bytes);
        typeof(FileResource).GetProperty("Reader")?.SetValue(tex, new LuminaBinaryReader(bytes, Lumina.Data.Structs.PlatformId.Win32));
        tex.LoadFile();
        return tex.ImageData == null || tex.ImageData.Length == 0 ? null : tex;
    }

    private static void Composite(byte[] skin, int width, int height, StampDesign design)
    {
        var stampSize = Math.Max(8, (int)(Math.Min(width, height) * Math.Clamp(design.Scale, 0.04f, 0.8f)));
        var originX = design.U * width - stampSize * 0.5f;
        var originY = design.V * height - stampSize * 0.5f;
        var inkSize = design.InkSize;

        for (var y = 0; y < stampSize; y++)
        {
            var destY = (int)MathF.Floor(originY + y);
            if ((uint)destY >= (uint)height)
                continue;

            var v = (y + 0.5f) / stampSize;
            for (var x = 0; x < stampSize; x++)
            {
                var destX = (int)MathF.Floor(originX + x);
                if ((uint)destX >= (uint)width)
                    continue;

                var u = (x + 0.5f) / stampSize;
                Sample(design.Ink, inkSize, u, v, out var b, out var g, out var r, out var a);
                if (a == 0)
                    continue;

                var i = (destY * width + destX) * 4;
                var srcA = a / 255f;
                skin[i] = Mix(skin[i], b, srcA);
                skin[i + 1] = Mix(skin[i + 1], g, srcA);
                skin[i + 2] = Mix(skin[i + 2], r, srcA);
                skin[i + 3] = 255;
            }
        }
    }

    private static void Sample(byte[] ink, int size, float u, float v, out byte b, out byte g, out byte r, out byte a)
    {
        var x = Math.Clamp(u, 0f, 1f) * (size - 1);
        var y = Math.Clamp(v, 0f, 1f) * (size - 1);
        var x0 = (int)x;
        var y0 = (int)y;
        var x1 = Math.Min(size - 1, x0 + 1);
        var y1 = Math.Min(size - 1, y0 + 1);
        var tx = x - x0;
        var ty = y - y0;

        b = Lerp(ink, size, x0, y0, x1, y1, tx, ty, 0);
        g = Lerp(ink, size, x0, y0, x1, y1, tx, ty, 1);
        r = Lerp(ink, size, x0, y0, x1, y1, tx, ty, 2);
        a = Lerp(ink, size, x0, y0, x1, y1, tx, ty, 3);
    }

    private static byte Lerp(byte[] ink, int size, int x0, int y0, int x1, int y1, float tx, float ty, int channel)
    {
        var c00 = ink[(y0 * size + x0) * 4 + channel];
        var c10 = ink[(y0 * size + x1) * 4 + channel];
        var c01 = ink[(y1 * size + x0) * 4 + channel];
        var c11 = ink[(y1 * size + x1) * 4 + channel];
        var top = c00 + (c10 - c00) * tx;
        var bot = c01 + (c11 - c01) * tx;
        return (byte)Math.Clamp((int)(top + (bot - top) * ty), 0, 255);
    }

    private static byte Mix(byte dst, byte src, float alpha)
        => (byte)Math.Clamp((int)(dst + (src - dst) * alpha), 0, 255);

    private unsafe List<DiffuseBinding> FindDiffuses(ICharacter character)
    {
        var found = new List<DiffuseBinding>();
        var seen = new HashSet<nint>();
        if (character.Address == 0)
            return found;

        var drawn = ((GameObject*)character.Address)->GetDrawObject();
        if (drawn == null || !CanRead(drawn, 0x40) || drawn->GetObjectType() != SceneObjectType.CharacterBase)
            return found;

        var characterBase = (CharacterBase*)drawn;
        if (characterBase->GetModelType() != CharacterBase.ModelType.Human)
            return found;

        foreach (var hit in SkinProbe.Read(character))
        {
            if (hit.Diffuse.Length == 0)
                continue;

            var handle = SkinProbe.FindDrawnDiffuse(character, hit.Slot, hit.Diffuse);
            if (handle == null || !seen.Add((nint)handle))
                continue;

            found.Add(new DiffuseBinding
            {
                Slot = hit.Slot,
                Path = hit.Diffuse,
                Handle = handle,
            });
        }

        return found;
    }

    private unsafe void AddMaterialDiffuses(string slot, MaterialResourceHandle* material, List<DiffuseBinding> found, HashSet<nint> seen)
    {
        if (material == null || !CanRead(material, 0x108))
            return;

        var count = material->TextureCount;
        if (count == 0 || count > 16 || material->Textures == null || !CanRead(material->Textures, count * 0x10))
            return;

        for (var i = 0; i < count; i++)
            AddDiffuse(slot, material->Textures[i].TextureResourceHandle, found, seen, requireSkinPath: false);
    }

    private unsafe void AddDiffuse(string slot, TextureResourceHandle* handle, List<DiffuseBinding> found, HashSet<nint> seen, bool requireSkinPath)
    {
        if (handle == null || !CanRead(handle, 0x140) || !seen.Add((nint)handle))
            return;

        var path = SkinProbe.ResolvePath(SkinProbe.ReadName(handle->FileName));
        if (path.Length == 0 || !SkinProbe.IsDiffuse(path))
            return;
        if (requireSkinPath && !LooksLikeSkin(path))
            return;

        found.Add(new DiffuseBinding
        {
            Slot = slot,
            Path = path,
            Handle = handle,
        });
    }

    private static bool LooksLikeSkin(string path)
    {
        return path.Contains("b0001", StringComparison.OrdinalIgnoreCase)
            || path.Contains("bibo", StringComparison.OrdinalIgnoreCase)
            || path.Contains("tfgen3", StringComparison.OrdinalIgnoreCase)
            || path.Contains("skin", StringComparison.OrdinalIgnoreCase)
            || path.Contains("_base.tex", StringComparison.OrdinalIgnoreCase)
            || path.Contains("_b_d.tex", StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("kernel32.dll")]
    private static extern bool IsBadReadPtr(nint lp, nuint ucb);

    private static unsafe bool CanRead(void* ptr, int size)
        => ptr != null && !IsBadReadPtr((nint)ptr, (nuint)size);

    private static unsafe bool Alive(GpuTexture* texture)
    {
        if (!CanRead(texture, 0x40))
            return false;

        var refs = *(uint*)((byte*)texture + 8);
        return refs > 0 && refs < 100000;
    }

    private sealed class Overlay
    {
        public ulong Id;
        public string Name = "";
        public string Hash = "";
        public List<UvInk> Layers = [];
        public List<SlotSwap> Swaps = [];
        public long NextShareCheck;
        public long NextBake;
    }

    private sealed class SlotSwap
    {
        public string Slot = "";
        public string Path = "";
        public nint Handle;
        public nint Original;
        public nint Clone;
    }

    private unsafe struct DiffuseBinding
    {
        public string Slot;
        public string Path;
        public TextureResourceHandle* Handle;
    }
}
