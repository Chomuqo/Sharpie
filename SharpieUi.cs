using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Dalamud.Plugin.Services;

namespace Sharpie;

internal sealed class SharpieUi : IDisposable
{
    private static readonly Vector4 Ink = Rgb(0xF6, 0xEE, 0xF4);
    private static readonly Vector4 Mute = Rgb(0xA8, 0x96, 0xA4);
    private static readonly Vector4 Magenta = Rgb(0xFF, 0x3D, 0xB5);
    private static readonly Vector4 MagentaDeep = Rgb(0xC4, 0x1E, 0x86);
    private static readonly Vector4 Panel = Rgb(0x1A, 0x14, 0x1C);
    private static readonly Vector4 PanelRaised = Rgb(0x24, 0x1B, 0x26);
    private static readonly Vector4 Line = Rgb(0x3A, 0x2C, 0x3A);
    private static readonly Vector4 Good = Rgb(0x7D, 0xE0, 0xA8);
    private static readonly Vector4 Warn = Rgb(0xF0, 0xC3, 0x6A);
    private static readonly Vector4 Bad = Rgb(0xFF, 0x7A, 0x8A);

    private readonly ITextureProvider textures;
    private readonly SkinOverlay overlay;
    private readonly BodyPicker picker;
    private readonly IGameGui gameGui;
    private readonly InkCanvas canvas = new();

    private ulong selectedId;
    private string filter = "";
    private float placeScale = 0.18f;
    private bool showPaths;
    private bool placeOpen = true;
    private bool placing;
    private bool ignorePlaceClick;
    private bool leftWasDown;
    private bool rightWasDown;
    private bool escapeWasDown;
    private BodyPick? hover;

    private IDalamudTextureWrap? canvasTexture;
    private IDalamudTextureWrap? skinTexture;
    private string skinKey = "";

    public SharpieUi(ITextureProvider textures, SkinOverlay overlay, BodyPicker picker, IGameGui gameGui)
    {
        this.textures = textures;
        this.overlay = overlay;
        this.picker = picker;
        this.gameGui = gameGui;
    }

    public void Draw(
        ref bool open,
        SkinOverlay overlayState,
        IObjectTable objects,
        ITargetManager targets,
        string syncStatus,
        Action<ulong, StampDesign> stamp,
        Action<ulong> clear,
        Action<ulong> undoStamp)
    {
        if (!open)
        {
            placing = false;
            ignorePlaceClick = false;
            hover = null;
            return;
        }

        PushChrome();
        ImGui.SetNextWindowSize(new Vector2(1100, 740), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new Vector2(720, 520), new Vector2(float.MaxValue, float.MaxValue));

        if (!ImGui.Begin("Sharpie", ref open, ImGuiWindowFlags.NoCollapse))
        {
            ImGui.End();
            PopChrome();
            return;
        }

        DrawHeader(overlayState);
        DrawStatus(overlayState);

        var players = Collect(objects);
        if (selectedId != 0 && players.TrueForAll(player => player.GameObjectId != selectedId))
            selectedId = 0;
        if (selectedId == 0 && players.Count > 0)
            selectedId = players[0].GameObjectId;

        var bodyHeight = Math.Max(280f, ImGui.GetContentRegionAvail().Y - 42f);
        const float listWidth = 230f;
        const float placeWidth = 300f;
        DrawList(players, objects, overlayState, listWidth, bodyHeight);
        ImGui.SameLine();
        var canvasWidth = ImGui.GetContentRegionAvail().X;
        if (placeOpen)
            canvasWidth -= placeWidth + ImGui.GetStyle().ItemSpacing.X;
        DrawCanvas(players, objects, overlayState, canvasWidth, bodyHeight, clear, undoStamp);
        if (placeOpen)
        {
            ImGui.SameLine();
            DrawPlace(players, objects, targets, overlayState, placeWidth, bodyHeight);
        }

        DrawFooter(players, objects, overlayState, syncStatus, clear);

        if (!ImGui.GetIO().WantTextInput && ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows))
        {
            var ctrl = ImGui.GetIO().KeyCtrl;
            if (ctrl && ImGui.IsKeyPressed(ImGuiKey.Z) && !ImGui.GetIO().KeyShift)
                canvas.Undo();
            else if (ctrl && (ImGui.IsKeyPressed(ImGuiKey.Y) || (ImGui.GetIO().KeyShift && ImGui.IsKeyPressed(ImGuiKey.Z))))
                canvas.Redo();
        }

        ImGui.End();
        PopChrome();
        DrawPlacement(players, objects, stamp);
    }

    public void Dispose()
    {
        canvasTexture?.Dispose();
        skinTexture?.Dispose();
        canvasTexture = null;
        skinTexture = null;
    }

    private void DrawHeader(SkinOverlay overlayState)
    {
        var draw = ImGui.GetWindowDrawList();
        var origin = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        draw.AddRectFilled(origin, origin + new Vector2(width, 54f), Color(PanelRaised), 10f);
        draw.AddRectFilled(origin, origin + new Vector2(6f, 54f), Color(Magenta), 10f, ImDrawFlags.RoundCornersLeft);

        ImGui.SetCursorScreenPos(origin + new Vector2(18f, 8f));
        ImGui.PushStyleColor(ImGuiCol.Text, Magenta);
        ImGui.TextUnformatted("SHARPIE");
        ImGui.PopStyleColor();
        ImGui.SetCursorScreenPos(origin + new Vector2(18f, 28f));
        ImGui.PushStyleColor(ImGuiCol.Text, Mute);
        ImGui.TextUnformatted("Draw a mark, stamp, then click to place it. Nearby Sharpie pairs can see it.");
        ImGui.PopStyleColor();

        var badge = overlayState.StampedCount == 0 ? "none stamped" : overlayState.StampedCount + " stamped";
        var badgeSize = ImGui.CalcTextSize(badge);
        ImGui.SetCursorScreenPos(origin + new Vector2(width - badgeSize.X - 16f, 8f));
        ImGui.PushStyleColor(ImGuiCol.Text, overlayState.StampedCount == 0 ? Mute : Magenta);
        ImGui.TextUnformatted(badge);
        ImGui.PopStyleColor();

        ImGui.SetCursorScreenPos(origin + new Vector2(width - 86f, 26f));
        if (ImGui.Button(placeOpen ? "Hide place" : "Place", new Vector2(74f, 22f)))
            placeOpen = !placeOpen;

        ImGui.SetCursorScreenPos(origin + new Vector2(0f, 62f));
        ImGui.Dummy(new Vector2(width, 0f));
    }

    private static void DrawStatus(SkinOverlay overlayState)
    {
        var color = overlayState.Kind switch
        {
            StatusKind.Good => Good,
            StatusKind.Warn => Warn,
            StatusKind.Bad => Bad,
            _ => Mute,
        };

        var draw = ImGui.GetWindowDrawList();
        var origin = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var textHeight = ImGui.CalcTextSize(overlayState.Status, false, width - 28f).Y;
        var height = Math.Max(34f, textHeight + 16f);
        draw.AddRectFilled(origin, origin + new Vector2(width, height), Color(Panel), 8f);
        draw.AddRectFilled(origin, origin + new Vector2(4f, height), Color(color), 8f, ImDrawFlags.RoundCornersLeft);

        ImGui.SetCursorScreenPos(origin + new Vector2(14f, 8f));
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width - 24f);
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextWrapped(overlayState.Status);
        ImGui.PopStyleColor();
        ImGui.PopTextWrapPos();

        ImGui.SetCursorScreenPos(origin + new Vector2(0f, height + 8f));
        ImGui.Dummy(new Vector2(width, 0f));
    }

    private void DrawList(List<IPlayerCharacter> players, IObjectTable objects, SkinOverlay overlayState, float width, float height)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Panel);
        ImGui.BeginChild("##sharpie-list", new Vector2(width, height), true);

        ImGui.PushStyleColor(ImGuiCol.Text, Mute);
        ImGui.TextUnformatted("NEARBY");
        ImGui.PopStyleColor();
        ImGui.SetNextItemWidth(-1f);
        ImGui.InputTextWithHint("##filter", "Filter by name", ref filter, 64);
        ImGui.Spacing();

        var shown = 0;
        var localId = objects.LocalPlayer?.GameObjectId ?? 0;
        foreach (var player in players)
        {
            var name = player.Name.ToString();
            if (filter.Length > 0 && name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                continue;

            shown++;
            DrawRow(player, name, player.GameObjectId == localId, overlayState.IsStamped(player.GameObjectId));
        }

        if (shown == 0)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Mute);
            ImGui.TextWrapped(players.Count == 0 ? "No players within 40 yalms." : "No names match that filter.");
            ImGui.PopStyleColor();
        }

        ImGui.EndChild();
        ImGui.PopStyleColor();
    }

    private void DrawRow(IPlayerCharacter player, string name, bool local, bool stamped)
    {
        var origin = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        const float rowHeight = 48f;
        var selected = player.GameObjectId == selectedId;

        ImGui.InvisibleButton("##row-" + player.GameObjectId, new Vector2(width, rowHeight));
        var hovered = ImGui.IsItemHovered();
        if (ImGui.IsItemClicked())
            selectedId = player.GameObjectId;

        var draw = ImGui.GetWindowDrawList();
        var fill = selected ? PanelRaised : hovered ? Rgb(0x20, 0x18, 0x22) : Panel;
        draw.AddRectFilled(origin, origin + new Vector2(width, rowHeight - 4f), Color(fill), 8f);
        if (selected)
            draw.AddRectFilled(origin, origin + new Vector2(4f, rowHeight - 4f), Color(Magenta), 8f, ImDrawFlags.RoundCornersLeft);
        if (stamped)
            draw.AddCircleFilled(origin + new Vector2(width - 14f, 16f), 4.5f, Color(Magenta));

        draw.AddText(origin + new Vector2(14f, 7f), Color(Ink), name);
        var meta = SkinProbe.Describe(player) + "  ·  " + player.CurrentDistance.ToString("0.0") + "y";
        if (local)
            meta = "You  ·  " + meta;
        draw.AddText(origin + new Vector2(14f, 26f), Color(stamped ? Magenta : Mute), stamped ? meta + "  ·  stamped" : meta);
    }

    private void DrawCanvas(
        List<IPlayerCharacter> players,
        IObjectTable objects,
        SkinOverlay overlayState,
        float width,
        float height,
        Action<ulong> clear,
        Action<ulong> undoStamp)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Panel);
        ImGui.BeginChild("##sharpie-canvas", new Vector2(Math.Max(240f, width), height), true);

        ImGui.PushStyleColor(ImGuiCol.Text, Mute);
        ImGui.TextUnformatted("CANVAS");
        ImGui.PopStyleColor();

        ImGui.SetNextItemWidth(110f);
        ImGui.SliderFloat("Brush", ref canvas.Brush, 2f, 48f, "%.0f");
        ImGui.SameLine();
        ImGui.Checkbox("Eraser", ref canvas.Eraser);
        ImGui.SameLine();
        if (!canvas.CanUndo)
            ImGui.BeginDisabled();
        if (ImGui.Button("Undo"))
            canvas.Undo();
        if (!canvas.CanUndo)
            ImGui.EndDisabled();
        ImGui.SameLine();
        if (!canvas.CanRedo)
            ImGui.BeginDisabled();
        if (ImGui.Button("Redo"))
            canvas.Redo();
        if (!canvas.CanRedo)
            ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Clear"))
            canvas.Clear();

        ImGui.ColorEdit4("Ink", ref canvas.Color, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.AlphaBar);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(90f);
        var opacity = canvas.Color.W;
        if (ImGui.SliderFloat("Opacity", ref opacity, 0.05f, 1f, "%.2f"))
            canvas.Color.W = opacity;

        for (var i = 0; i < InkCanvas.Swatches.Length; i++)
        {
            if (i > 0)
                ImGui.SameLine();
            var swatch = InkCanvas.Swatches[i];
            ImGui.PushStyleColor(ImGuiCol.Button, swatch);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, swatch);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, swatch);
            if (ImGui.Button("##swatch-" + i, new Vector2(22f, 22f)))
                canvas.Color = new Vector4(swatch.X, swatch.Y, swatch.Z, canvas.Color.W);
            ImGui.PopStyleColor(3);
        }

        RefreshCanvasTexture();
        var avail = ImGui.GetContentRegionAvail();
        const float below = 148f;
        var side = Math.Max(120f, Math.Min(avail.X, avail.Y - below));
        var origin = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##draw-surface", new Vector2(side, side), ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(origin, origin + new Vector2(side, side), Color(Rgb(0x10, 0x0C, 0x12)), 8f);
        if (canvasTexture != null)
            draw.AddImage(canvasTexture.Handle, origin, origin + new Vector2(side, side));
        draw.AddRect(origin, origin + new Vector2(side, side), Color(Line), 8f);

        if (ImGui.IsItemHovered())
        {
            var wheel = ImGui.GetIO().MouseWheel;
            if (wheel != 0f)
                canvas.Brush = Math.Clamp(canvas.Brush + wheel * 2f, 2f, 48f);
        }

        var painting = ImGui.IsItemActive() && (ImGui.IsMouseDown(ImGuiMouseButton.Left) || ImGui.IsMouseDown(ImGuiMouseButton.Right));
        if (painting)
        {
            canvas.BeginStroke();
            var mouse = ImGui.GetMousePos();
            var local = (mouse - origin) / side;
            var erase = canvas.Eraser || ImGui.IsMouseDown(ImGuiMouseButton.Right);
            canvas.StrokeTo(new Vector2(local.X * InkCanvas.Size, local.Y * InkCanvas.Size), erase);
        }
        else
        {
            canvas.EndStroke();
        }

        ImGui.PushStyleColor(ImGuiCol.Text, Mute);
        ImGui.TextWrapped("Drag to draw. Right click erases. Scroll changes the brush. Ctrl+Z undoes.");
        ImGui.PopStyleColor();

        var player = players.Find(item => item.GameObjectId == selectedId);
        var localId = objects.LocalPlayer?.GameObjectId ?? 0;
        var marks = player == null ? 0 : overlayState.LocalCount(player.GameObjectId);
        var canClear = player != null && (player.GameObjectId == localId
            ? overlayState.IsStamped(player.GameObjectId)
            : overlayState.HasLocal(player.GameObjectId));

        ImGui.SetNextItemWidth(Math.Min(220f, ImGui.GetContentRegionAvail().X));
        ImGui.SliderFloat("Size", ref placeScale, 0.05f, 0.55f, "%.2f");

        if (placing)
        {
            PushAccentButton();
            if (ImGui.Button("Done", new Vector2(110f, 34f)))
            {
                placing = false;
                ignorePlaceClick = false;
                hover = null;
            }
            ImGui.PopStyleColor(3);
        }
        else
        {
            PushAccentButton();
            if (ImGui.Button(marks > 0 ? "Add stamp" : "Stamp", new Vector2(140f, 34f)))
            {
                if (player == null)
                    overlay.Note("Select someone from the list first.");
                else if (!canvas.HasInk)
                    overlay.Note("Draw something on the canvas first.");
                else
                {
                    placing = true;
                    ignorePlaceClick = true;
                }
            }
            ImGui.PopStyleColor(3);
        }

        ImGui.SameLine();
        if (marks == 0)
            ImGui.BeginDisabled();
        if (ImGui.Button("Undo last", new Vector2(110f, 34f)) && player != null)
            undoStamp(player.GameObjectId);
        if (marks == 0)
            ImGui.EndDisabled();
        ImGui.SameLine();
        if (!canClear)
            ImGui.BeginDisabled();
        if (ImGui.Button("Clear all", new Vector2(100f, 34f)) && player != null)
        {
            placing = false;
            ignorePlaceClick = false;
            hover = null;
            clear(player.GameObjectId);
        }
        if (!canClear)
            ImGui.EndDisabled();

        ImGui.PushStyleColor(ImGuiCol.Text, placing ? Magenta : Mute);
        ImGui.TextWrapped(player == null
            ? "Select someone, then stamp."
            : placing
                ? "Click the body for each mark. Right click or Esc leaves placement. " + marks + " on them now."
                : (marks == 0 ? "Stamp, then click the body. You can place more than one." : marks + " marks on them. Add another, or undo the last."));
        ImGui.PopStyleColor();

        ImGui.EndChild();
        ImGui.PopStyleColor();
    }

    private void DrawPlace(
        List<IPlayerCharacter> players,
        IObjectTable objects,
        ITargetManager targets,
        SkinOverlay overlayState,
        float width,
        float height)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Panel);
        ImGui.BeginChild("##sharpie-place", new Vector2(width, height), true);

        ImGui.PushStyleColor(ImGuiCol.Text, Mute);
        ImGui.TextUnformatted("PLACE");
        ImGui.PopStyleColor();
        ImGui.SameLine();
        if (ImGui.SmallButton("Hide"))
            placeOpen = false;

        var target = targets.Target as IPlayerCharacter;
        if (target != null && target.CurrentDistance <= 40f)
        {
            if (ImGui.Button("Use target"))
                selectedId = target.GameObjectId;
            ImGui.SameLine();
            ImGui.PushStyleColor(ImGuiCol.Text, Mute);
            ImGui.TextUnformatted(target.Name.ToString());
            ImGui.PopStyleColor();
        }

        var player = players.Find(item => item.GameObjectId == selectedId);
        if (player == null)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Mute);
            ImGui.TextWrapped("Select someone from the list.");
            ImGui.PopStyleColor();
            ImGui.EndChild();
            ImGui.PopStyleColor();
            return;
        }

        var local = objects.LocalPlayer?.GameObjectId == player.GameObjectId;
        ImGui.PushStyleColor(ImGuiCol.Text, Ink);
        ImGui.TextUnformatted(player.Name.ToString());
        ImGui.PopStyleColor();
        ImGui.PushStyleColor(ImGuiCol.Text, Mute);
        ImGui.TextUnformatted((local ? "You  ·  " : "") + SkinProbe.Describe(player) + "  ·  " + player.CurrentDistance.ToString("0.0") + "y");
        ImGui.PopStyleColor();

        var hits = SkinProbe.Read(player);
        var hit = hover != null
            ? hits.Find(item => item.Diffuse.Equals(hover.Diffuse, StringComparison.OrdinalIgnoreCase))
            : hits.Find(item => item.Diffuse.Length > 0);
        if (hit == null)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Warn);
            ImGui.TextWrapped("No skin diffuse loaded on this character.");
            ImGui.PopStyleColor();
        }
        else
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Mute);
            ImGui.TextWrapped(hit.Slot + "  ·  " + hit.Layout + "  ·  " + hit.Diffuse);
            ImGui.PopStyleColor();
            DrawSkinPreview(hit.Diffuse);
        }

        var marks = overlayState.LocalCount(player.GameObjectId);
        ImGui.PushStyleColor(ImGuiCol.Text, Mute);
        ImGui.TextWrapped(marks == 0 ? "No marks of yours on them." : marks + " of your marks on them.");
        ImGui.PopStyleColor();

        ImGui.Spacing();
        ImGui.Checkbox("Show texture paths", ref showPaths);
        if (showPaths)
        {
            foreach (var item in hits)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Mute);
                ImGui.TextWrapped(item.Slot + ": " + (item.Diffuse.Length > 0 ? item.Diffuse : "no diffuse"));
                ImGui.PopStyleColor();
            }
        }

        ImGui.EndChild();
        ImGui.PopStyleColor();
    }

    private void DrawSkinPreview(string path)
    {
        RefreshSkinTexture(path);
        var side = Math.Min(ImGui.GetContentRegionAvail().X, 220f);
        var origin = ImGui.GetCursorScreenPos();
        ImGui.Dummy(new Vector2(side, side));
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(origin, origin + new Vector2(side, side), Color(Rgb(0x10, 0x0C, 0x12)), 8f);
        if (skinTexture != null)
            draw.AddImage(skinTexture.Handle, origin, origin + new Vector2(side, side));
        draw.AddRect(origin, origin + new Vector2(side, side), Color(Line), 8f);

        ImGui.PushStyleColor(ImGuiCol.Text, Mute);
        ImGui.TextWrapped("The canvas is projected onto the body. Seams stay intact.");
        ImGui.PopStyleColor();
    }

    private void DrawPlacement(List<IPlayerCharacter> players, IObjectTable objects, Action<ulong, StampDesign> stamp)
    {
        if (!placing)
            return;

        var player = players.Find(item => item.GameObjectId == selectedId);
        if (player == null)
        {
            placing = false;
            ignorePlaceClick = false;
            hover = null;
            return;
        }

        var leftDown = KeyDown(0x01);
        var rightDown = KeyDown(0x02);
        var escapeDown = KeyDown(0x1B);
        var leftClick = leftDown && !leftWasDown;
        var rightClick = rightDown && !rightWasDown;
        var escapeClick = escapeDown && !escapeWasDown;
        leftWasDown = leftDown;
        rightWasDown = rightDown;
        escapeWasDown = escapeDown;

        if (ignorePlaceClick)
        {
            if (!leftDown)
                ignorePlaceClick = false;
        }

        if (rightClick || escapeClick)
        {
            placing = false;
            ignorePlaceClick = false;
            hover = null;
            return;
        }

        var mouse = ImGui.GetMousePos();
        var viewportMouse = mouse - ImGuiHelpers.MainViewport.Pos;
        hover = picker.Pick(player, viewportMouse);
        if (hover == null && picker.TryGetCursor(out var gameCursor))
            hover = picker.Pick(player, gameCursor);
        var stampPixels = MathF.Max(24f, placeScale * ImGuiHelpers.MainViewport.Size.Y);

        var draw = ImGui.GetForegroundDrawList();
        if (hover != null && canvasTexture != null)
        {
            var half = stampPixels * 0.5f;
            var min = mouse - new Vector2(half, half);
            var max = mouse + new Vector2(half, half);
            draw.AddImage(canvasTexture.Handle, min, max, Vector2.Zero, Vector2.One, Color(new Vector4(1f, 1f, 1f, 0.9f)));
            draw.AddRect(min, max, Color(Magenta), 2f, ImDrawFlags.None, 1.5f);
        }

        var hint = hover == null
            ? (picker.MissReason.Length > 0 ? picker.MissReason : "Aim at " + player.Name + "'s skin.")
            : "Click to stamp.";
        var hintSize = ImGui.CalcTextSize(hint);
        var hintPos = mouse + new Vector2(stampPixels * 0.5f + 8f, 8f);
        draw.AddRectFilled(hintPos - new Vector2(6f, 4f), hintPos + hintSize + new Vector2(6f, 4f), Color(Panel), 6f);
        draw.AddText(hintPos, Color(hover == null ? Warn : Magenta), hint);

        if (!leftClick || ignorePlaceClick || hover == null || ImGui.IsWindowHovered(ImGuiHoveredFlags.AnyWindow))
            return;

        if (!picker.TryGetCamera(out var camera))
        {
            overlay.Note("Could not aim the stamp.");
            return;
        }

        var deviceMouse = picker.ToDevice(viewportMouse);
        stamp(player.GameObjectId, new StampDesign
        {
            Ink = canvas.CopyPixels(),
            InkSize = InkCanvas.Size,
            Slot = hover.Diffuse,
            U = hover.U,
            V = hover.V,
            Scale = placeScale,
            Projected = true,
            Origin = hover.World,
            Camera = camera,
            StampPixels = stampPixels * picker.DeviceScaleY(),
            ScreenX = deviceMouse.X,
            ScreenY = deviceMouse.Y,
        });
        ignorePlaceClick = true;
        hover = null;
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    private static bool KeyDown(int key)
        => (GetAsyncKeyState(key) & 0x8000) != 0;

    private void RefreshCanvasTexture()
    {
        if (!canvas.Dirty && canvasTexture != null)
            return;

        canvasTexture?.Dispose();
        canvasTexture = textures.CreateFromRaw(RawImageSpecification.Bgra32(InkCanvas.Size, InkCanvas.Size), canvas.Pixels, "Sharpie canvas");
        canvas.MarkClean();
    }

    private void RefreshSkinTexture(string path)
    {
        var key = selectedId + "|" + path;
        if (key == skinKey && skinTexture != null)
            return;

        skinTexture?.Dispose();
        skinTexture = null;
        skinKey = key;

        if (!overlay.TryLoadSkin(path, out var pixels, out var width, out var height))
            return;

        const int preview = 256;
        var scaled = Downsample(pixels, width, height, preview);
        skinTexture = textures.CreateFromRaw(RawImageSpecification.Bgra32(preview, preview), scaled, "Sharpie skin");
    }

    private static byte[] Downsample(byte[] source, int width, int height, int size)
    {
        var dest = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            var srcY = y * height / size;
            for (var x = 0; x < size; x++)
            {
                var srcX = x * width / size;
                var src = (srcY * width + srcX) * 4;
                var dst = (y * size + x) * 4;
                dest[dst] = source[src];
                dest[dst + 1] = source[src + 1];
                dest[dst + 2] = source[src + 2];
                dest[dst + 3] = source[src + 3];
            }
        }

        return dest;
    }

    private void DrawFooter(List<IPlayerCharacter> players, IObjectTable objects, SkinOverlay overlayState, string syncStatus, Action<ulong> clear)
    {
        ImGui.Spacing();
        var player = players.Find(item => item.GameObjectId == selectedId);
        var localId = objects.LocalPlayer?.GameObjectId ?? 0;
        var canClear = player != null && (player.GameObjectId == localId
            ? overlayState.IsStamped(player.GameObjectId)
            : overlayState.HasLocal(player.GameObjectId));
        if (!canClear)
            ImGui.BeginDisabled();
        if (ImGui.Button("Clear all") && player != null)
        {
            placing = false;
            ignorePlaceClick = false;
            hover = null;
            clear(player.GameObjectId);
        }
        if (!canClear)
            ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.PushStyleColor(ImGuiCol.Text, Mute);
        ImGui.TextUnformatted(syncStatus.Length > 0 ? syncStatus : "Clothes still cover the mark. A shared skin texture is refused.");
        ImGui.PopStyleColor();
    }

    private static List<IPlayerCharacter> Collect(IObjectTable objects)
    {
        var players = new List<IPlayerCharacter>();
        foreach (var obj in objects)
        {
            if (obj is not IPlayerCharacter player)
                continue;
            if (player.CurrentDistance > 40f)
                continue;
            players.Add(player);
        }

        players.Sort((left, right) => left.CurrentDistance.CompareTo(right.CurrentDistance));
        return players;
    }

    private static void PushChrome()
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 12f);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 10f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 7f);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(10f, 6f));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8f, 7f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14f, 12f));
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 10f);
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding, 8f);

        ImGui.PushStyleColor(ImGuiCol.Text, Ink);
        ImGui.PushStyleColor(ImGuiCol.TextDisabled, Mute);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Rgb(0x12, 0x0E, 0x14));
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Panel);
        ImGui.PushStyleColor(ImGuiCol.Border, Line);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Rgb(0x22, 0x18, 0x24));
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, Rgb(0x2C, 0x20, 0x2E));
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, Rgb(0x36, 0x26, 0x38));
        ImGui.PushStyleColor(ImGuiCol.Button, Rgb(0x2C, 0x22, 0x30));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Rgb(0x3C, 0x2C, 0x40));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, MagentaDeep);
        ImGui.PushStyleColor(ImGuiCol.CheckMark, Magenta);
        ImGui.PushStyleColor(ImGuiCol.Separator, Line);
        ImGui.PushStyleColor(ImGuiCol.ScrollbarBg, Rgb(0x12, 0x0E, 0x14, 0x80));
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrab, Rgb(0x5A, 0x3A, 0x52));
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabHovered, MagentaDeep);
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabActive, Magenta);
        ImGui.PushStyleColor(ImGuiCol.TitleBg, Rgb(0x16, 0x10, 0x18));
        ImGui.PushStyleColor(ImGuiCol.TitleBgActive, Rgb(0x1E, 0x14, 0x20));
        ImGui.PushStyleColor(ImGuiCol.Header, PanelRaised);
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, Rgb(0x32, 0x24, 0x34));
    }

    private static void PopChrome()
    {
        ImGui.PopStyleColor(21);
        ImGui.PopStyleVar(8);
    }

    private static void PushAccentButton()
    {
        ImGui.PushStyleColor(ImGuiCol.Button, MagentaDeep);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Magenta);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, Rgb(0xFF, 0x78, 0xC8));
    }

    private static Vector4 Rgb(int r, int g, int b, int a = 255)
        => new(r / 255f, g / 255f, b / 255f, a / 255f);

    private static uint Color(Vector4 color)
        => ImGui.ColorConvertFloat4ToU32(color);
}
