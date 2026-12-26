using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.FFXIV.Client.System.Resource.Handle;
using RenderModel = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Model;
using SceneObjectType = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.ObjectType;
using GameRay = FFXIVClientStructs.FFXIV.Client.Graphics.Ray;

namespace Sharpie;

internal sealed class BodyPick
{
    public string Slot = "";
    public string Diffuse = "";
    public float U;
    public float V;
    public Vector3 World;
}

internal struct PosedTri
{
    public Vector3 A;
    public Vector3 B;
    public Vector3 C;
    public Vector2 UvA;
    public Vector2 UvB;
    public Vector2 UvC;
}

internal sealed class PosedSkin
{
    public string Diffuse = "";
    public List<PosedTri> Triangles = [];
}

internal sealed class StampFrame
{
    public Vector3 Origin;
    public Vector3 Right;
    public Vector3 Down;
    public Vector3 Camera;
    public float HalfSize;
}

internal sealed class BodyPicker
{
    private static readonly string[] SlotNames = ["Head", "Body", "Hands", "Legs", "Feet"];

    private readonly IDataManager data;
    private readonly IPluginLog log;
    private readonly Dictionary<string, PickModel?> models = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> failedAt = new(StringComparer.OrdinalIgnoreCase);
    private ulong posedId;
    private long posedAt;
    private List<PosedSkin> posedCache = [];
    public string MissReason { get; private set; } = "";
    private string PoseMiss = "";

    public BodyPicker(IDataManager data, IPluginLog log)
    {
        this.data = data;
        this.log = log;
    }

    public unsafe BodyPick? Pick(ICharacter character, Vector2 screen)
    {
        try
        {
            return PickCore(character, screen);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Sharpie body pick failed.");
            MissReason = "Could not read that body.";
            return null;
        }
    }

    private unsafe BodyPick? PickCore(ICharacter character, Vector2 screen)
    {
        MissReason = "";
        if (character.Address == 0)
        {
            MissReason = "That character is not drawn.";
            return null;
        }

        var camera = CameraManager.Instance();
        if (camera == null || camera->CurrentCamera == null)
        {
            MissReason = "The camera is not ready.";
            return null;
        }

        GameRay ray = camera->CurrentCamera->ScreenPointToRay(ToDevice(screen));
        var origin = new Vector3(ray.Origin.X, ray.Origin.Y, ray.Origin.Z);
        var direction = Vector3.Normalize(new Vector3(ray.Direction.X, ray.Direction.Y, ray.Direction.Z));
        if (direction.LengthSquared() < 0.5f)
        {
            MissReason = "Could not aim at that spot.";
            return null;
        }

        var drawn = ((GameObject*)character.Address)->GetDrawObject();
        if (drawn == null || drawn->GetObjectType() != SceneObjectType.CharacterBase)
        {
            MissReason = "That character is not drawn.";
            return null;
        }

        var characterBase = (CharacterBase*)drawn;
        if (characterBase->GetModelType() != CharacterBase.ModelType.Human)
        {
            MissReason = "That character is not a player body.";
            return null;
        }

        var skins = PoseSkin(character);
        if (skins.Count == 0)
        {
            MissReason = PoseMiss.Length > 0 ? PoseMiss : "Could not read " + character.Name + "'s body mesh.";
            return null;
        }

        BodyPick? best = null;
        var bestDistance = float.MaxValue;
        foreach (var skin in skins)
        {
            foreach (var tri in skin.Triangles)
            {
                if (!Hit(origin, direction, tri.A, tri.B, tri.C, out var hitDistance, out var u, out var v))
                    continue;
                if (hitDistance >= bestDistance)
                    continue;

                var w = 1f - u - v;
                var uv = tri.UvA * w + tri.UvB * u + tri.UvC * v;
                best = new BodyPick
                {
                    Slot = skin.Diffuse,
                    Diffuse = skin.Diffuse,
                    U = Math.Clamp(uv.X, 0f, 1f),
                    V = Math.Clamp(uv.Y, 0f, 1f),
                    World = origin + direction * hitDistance,
                };
                bestDistance = hitDistance;
            }
        }

        if (best == null)
            MissReason = "Aim at " + character.Name + "'s skin.";
        return best;
    }

    public unsafe List<PosedSkin> PoseSkin(ICharacter character)
    {
        var now = Environment.TickCount64;
        if (character.GameObjectId == posedId && now - posedAt < 30 && posedCache.Count > 0)
            return posedCache;

        var skins = new List<PosedSkin>();
        var loadedAny = false;
        PoseMiss = "";
        try
        {
            if (!TryGetPose(character, out var characterBase, out var bones, out var world))
            {
                PoseMiss = "Could not read " + character.Name + "'s pose.";
                return skins;
            }

            var hits = SkinProbe.Read(character);
            var grouped = new Dictionary<string, PosedSkin>(StringComparer.OrdinalIgnoreCase);
            for (var slot = 0; slot < SlotNames.Length; slot++)
            {
                var loaded = Load(ModelPath(characterBase, slot));
                if (loaded == null)
                    continue;
                loadedAny = true;

                var model = characterBase->Models != null && slot < characterBase->SlotCount ? characterBase->Models[slot] : null;
                var slotSkin = hits.Find(item => item.Slot == SlotNames[slot] && item.Diffuse.Length > 0);
                foreach (var mesh in loaded.Meshes)
                {
                    if (mesh.Positions.Length == 0 || mesh.Indices.Length < 3)
                        continue;

                    var diffuse = MeshDiffuse(model, loaded, mesh, slotSkin, hits);
                    if (diffuse.Length == 0)
                        continue;

                    if (!grouped.TryGetValue(diffuse, out var posed))
                    {
                        posed = new PosedSkin { Diffuse = diffuse };
                        grouped[diffuse] = posed;
                        skins.Add(posed);
                    }

                    var vertices = Pose(mesh, bones, world);
                    for (var i = 0; i + 2 < mesh.Indices.Length; i += 3)
                    {
                        var i0 = mesh.Indices[i];
                        var i1 = mesh.Indices[i + 1];
                        var i2 = mesh.Indices[i + 2];
                        if (i0 >= vertices.Length || i1 >= vertices.Length || i2 >= vertices.Length)
                            continue;

                        posed.Triangles.Add(new PosedTri
                        {
                            A = vertices[i0].Position,
                            B = vertices[i1].Position,
                            C = vertices[i2].Position,
                            UvA = vertices[i0].Uv,
                            UvB = vertices[i1].Uv,
                            UvC = vertices[i2].Uv,
                        });
                    }
                }
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Sharpie could not pose the skin.");
            PoseMiss = "Could not read " + character.Name + "'s body mesh.";
        }

        if (skins.Count == 0 && PoseMiss.Length == 0)
            PoseMiss = loadedAny
                ? "Could not match " + character.Name + "'s skin on the body mesh."
                : "Could not read " + character.Name + "'s body mesh.";

        posedId = character.GameObjectId;
        posedAt = now;
        posedCache = skins;
        return skins;
    }

    public unsafe bool TryMakeFrame(Vector2 screen, Vector3 hit, float stampPixels, out StampFrame frame)
    {
        frame = new StampFrame();
        var manager = CameraManager.Instance();
        if (manager == null || manager->CurrentCamera == null || stampPixels < 2f)
            return false;

        var camera = manager->CurrentCamera;
        var deviceScreen = ToDevice(screen);
        GameRay center = camera->ScreenPointToRay(deviceScreen);
        GameRay rightRay = camera->ScreenPointToRay(deviceScreen + new Vector2(20f, 0f));
        GameRay downRay = camera->ScreenPointToRay(deviceScreen + new Vector2(0f, 20f));
        var origin = new Vector3(center.Origin.X, center.Origin.Y, center.Origin.Z);
        var distance = Vector3.Distance(origin, hit);
        if (distance < 0.01f)
            return false;

        var rightPoint = PointOnRay(rightRay, origin, distance);
        var downPoint = PointOnRay(downRay, origin, distance);
        var right = rightPoint - hit;
        var down = downPoint - hit;
        if (right.LengthSquared() < 0.000001f || down.LengthSquared() < 0.000001f)
            return false;

        var worldPerPixel = right.Length() / 20f;
        frame = new StampFrame
        {
            Origin = hit,
            Right = Vector3.Normalize(right),
            Down = Vector3.Normalize(down),
            Camera = origin,
            HalfSize = stampPixels * 0.5f * worldPerPixel,
        };
        return frame.HalfSize > 0.0001f;
    }

    public bool Project(Vector3 world, out Vector2 screen)
        => Project(world, out screen, out _);

    public unsafe bool Project(Vector3 world, out Vector2 screen, out float clipW)
    {
        screen = default;
        clipW = 0f;
        var manager = CameraManager.Instance();
        if (manager == null || manager->CurrentCamera == null || manager->CurrentCamera->RenderCamera == null)
            return false;

        var device = FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Device.Instance();
        if (device == null || device->Width == 0 || device->Height == 0)
            return false;

        var control = FFXIVClientStructs.FFXIV.Client.Game.Control.Control.Instance();
        if (control == null)
            return false;

        var clip = Vector4.Transform(new Vector4(world, 1f), ToNumerics(control->ViewProjectionMatrix));
        if (MathF.Abs(clip.W) < 0.00001f)
            return false;

        clipW = clip.W;
        var ndc = clip / clip.W;
        screen = new Vector2(
            (ndc.X + 1f) * device->Width * 0.5f,
            (1f - ndc.Y) * device->Height * 0.5f);
        return clip.W > 0f && float.IsFinite(screen.X) && float.IsFinite(screen.Y);
    }

    public unsafe bool TryGetCursor(out Vector2 viewport)
    {
        viewport = default;
        var input = FFXIVClientStructs.FFXIV.Client.UI.UIInputData.Instance();
        if (input == null)
            return false;

        viewport = new Vector2(input->CursorInputs.PositionX, input->CursorInputs.PositionY);
        return viewport.X >= 0f && viewport.Y >= 0f;
    }

    private static Matrix4x4 ToNumerics(FFXIVClientStructs.FFXIV.Common.Math.Matrix4x4 matrix)
        => new(
            matrix.M11, matrix.M12, matrix.M13, matrix.M14,
            matrix.M21, matrix.M22, matrix.M23, matrix.M24,
            matrix.M31, matrix.M32, matrix.M33, matrix.M34,
            matrix.M41, matrix.M42, matrix.M43, matrix.M44);

    public unsafe Vector2 ToDevice(Vector2 viewport)
    {
        var device = FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Device.Instance();
        var size = Dalamud.Interface.Utility.ImGuiHelpers.MainViewport.Size;
        if (device == null || size.X < 1f || size.Y < 1f)
            return viewport;

        return new Vector2(viewport.X * device->Width / size.X, viewport.Y * device->Height / size.Y);
    }

    public unsafe float DeviceScaleY()
    {
        var device = FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Device.Instance();
        var size = Dalamud.Interface.Utility.ImGuiHelpers.MainViewport.Size;
        if (device == null || size.Y < 1f)
            return 1f;

        return device->Height / size.Y;
    }

    public unsafe bool TryGetCamera(out Vector3 camera)
    {
        camera = default;
        var manager = CameraManager.Instance();
        if (manager == null || manager->CurrentCamera == null)
            return false;

        GameRay ray = manager->CurrentCamera->ScreenPointToRay(Vector2.Zero);
        camera = new Vector3(ray.Origin.X, ray.Origin.Y, ray.Origin.Z);
        return true;
    }

    private static Vector3 PointOnRay(GameRay ray, Vector3 origin, float distance)
    {
        var direction = Vector3.Normalize(new Vector3(ray.Direction.X, ray.Direction.Y, ray.Direction.Z));
        return origin + direction * distance;
    }

    private unsafe bool TryGetPose(ICharacter character, out CharacterBase* characterBase, out Dictionary<string, Matrix4x4> bones, out Matrix4x4 world)
    {
        characterBase = null;
        bones = [];
        world = Matrix4x4.Identity;
        if (character.Address == 0)
            return false;

        var drawn = ((GameObject*)character.Address)->GetDrawObject();
        if (drawn == null || drawn->GetObjectType() != SceneObjectType.CharacterBase)
            return false;

        characterBase = (CharacterBase*)drawn;
        if (characterBase->GetModelType() != CharacterBase.ModelType.Human || characterBase->Skeleton == null)
            return false;

        bones = ReadBones(characterBase->Skeleton);
        world = WorldMatrix(characterBase, character);
        return true;
    }

    private unsafe bool RaycastSlot(
        CharacterBase* characterBase,
        int slot,
        PickModel loaded,
        SkinHit skin,
        Dictionary<string, Matrix4x4> bones,
        Matrix4x4 world,
        Vector3 origin,
        Vector3 direction,
        out BodyPick pick,
        out float distance)
    {
        pick = new BodyPick();
        distance = float.MaxValue;
        var model = characterBase->Models != null && slot < characterBase->SlotCount ? characterBase->Models[slot] : null;
        var foundSkin = false;
        var any = false;

        foreach (var mesh in loaded.Meshes)
        {
            if (IsSkinMesh(model, loaded, mesh, skin))
                foundSkin = true;
        }

        foreach (var mesh in loaded.Meshes)
        {
            if (mesh.Positions.Length == 0 || mesh.Indices.Length < 3)
                continue;
            if (foundSkin && !IsSkinMesh(model, loaded, mesh, skin))
                continue;

            var posed = Pose(mesh, bones, world);
            for (var i = 0; i + 2 < mesh.Indices.Length; i += 3)
            {
                var i0 = mesh.Indices[i];
                var i1 = mesh.Indices[i + 1];
                var i2 = mesh.Indices[i + 2];
                if (i0 >= posed.Length || i1 >= posed.Length || i2 >= posed.Length)
                    continue;

                if (!Hit(origin, direction, posed[i0].Position, posed[i1].Position, posed[i2].Position, out var hitDistance, out var u, out var v))
                    continue;
                if (hitDistance >= distance)
                    continue;

                var w = 1f - u - v;
                var uv = posed[i0].Uv * w + posed[i1].Uv * u + posed[i2].Uv * v;
                pick = new BodyPick
                {
                    Slot = SlotNames[slot],
                    U = Math.Clamp(uv.X, 0f, 1f),
                    V = Math.Clamp(uv.Y, 0f, 1f),
                    World = origin + direction * hitDistance,
                };
                distance = hitDistance;
                any = true;
            }
        }

        return any;
    }

    private static unsafe string MeshDiffuse(RenderModel* model, PickModel loaded, PickMesh mesh, SkinHit? slotSkin, List<SkinHit> hits)
    {
        var materialIndex = mesh.MaterialIndex;
        var local = materialIndex >= 0 && materialIndex < loaded.Materials.Length ? loaded.Materials[materialIndex] : "";
        if (model != null && model->Materials != null && materialIndex >= 0 && materialIndex < model->MaterialCount && model->MaterialCount <= 32)
        {
            var drawn = model->Materials[materialIndex];
            if (drawn != null && drawn->MaterialResourceHandle != null)
            {
                var diffuse = SkinProbe.DiffuseOf(drawn->MaterialResourceHandle);
                if (diffuse.Length > 0 && KnownSkin(diffuse, hits))
                    return diffuse;

                var path = SkinProbe.ResolvePath(SkinProbe.ReadName(drawn->MaterialResourceHandle->FileName));
                if (LooksLikeSkinMaterial(path) || LooksLikeSkinMaterial(local))
                    return FallbackDiffuse(slotSkin, hits);

                if (slotSkin != null && slotSkin.Diffuse.Length > 0 && UsesDiffuse(drawn->MaterialResourceHandle, slotSkin.Diffuse))
                    return slotSkin.Diffuse;
            }
        }

        if (LooksLikeSkinMaterial(local))
            return FallbackDiffuse(slotSkin, hits);

        return "";
    }

    private static bool KnownSkin(string diffuse, List<SkinHit> hits)
    {
        foreach (var hit in hits)
        {
            if (hit.Diffuse.Equals(diffuse, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        var named = SkinProbe.NameOf(diffuse);
        return SkinProbe.IsDiffuse(named) && (Contains(named, "bibo") || Contains(named, "b0001") || Contains(named, "skin") || Contains(named, "_base.tex") || Contains(named, "chara/human/"));
    }

    private static string FallbackDiffuse(SkinHit? slotSkin, List<SkinHit> hits)
    {
        if (slotSkin != null && slotSkin.Diffuse.Length > 0)
            return slotSkin.Diffuse;

        foreach (var hit in hits)
        {
            if (hit.Diffuse.Length > 0 && (hit.Slot == "Body" || hit.Slot == "Legs"))
                return hit.Diffuse;
        }

        return hits.Find(item => item.Diffuse.Length > 0)?.Diffuse ?? "";
    }

    private static bool LooksLikeSkinMaterial(string path)
    {
        if (path.Length == 0 || Contains(path, "pube") || Contains(path, "pierc"))
            return false;

        var named = SkinProbe.NameOf(path);
        return Contains(named, "bibo") || Contains(named, "b0001") || Contains(named, "skin") || Contains(named, "f0001");
    }

    private static unsafe bool IsSkinMesh(RenderModel* model, PickModel loaded, PickMesh mesh, SkinHit skin)
    {
        var materialIndex = mesh.MaterialIndex;

        if (model != null && model->Materials != null && materialIndex >= 0 && materialIndex < model->MaterialCount && model->MaterialCount <= 32)
        {
            var drawn = model->Materials[materialIndex];
            if (drawn != null && drawn->MaterialResourceHandle != null)
            {
                var path = SkinProbe.ResolvePath(SkinProbe.ReadName(drawn->MaterialResourceHandle->FileName));
                if (path.Equals(skin.Material, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (UsesDiffuse(drawn->MaterialResourceHandle, skin.Diffuse))
                    return true;
            }
        }

        var local = materialIndex >= 0 && materialIndex < loaded.Materials.Length ? loaded.Materials[materialIndex] : "";
        return local.Length > 0 && (Contains(local, skin.Material) || Contains(skin.Material, local) || Contains(local, "skin") || Contains(local, "bibo") || Contains(local, "b0001"));
    }

    private static unsafe bool UsesDiffuse(MaterialResourceHandle* material, string diffuse)
    {
        if (material == null || diffuse.Length == 0)
            return false;

        var count = material->TextureCount;
        if (count == 0 || count > 16 || material->Textures == null)
            return false;

        for (var i = 0; i < count; i++)
        {
            var texture = material->Textures[i].TextureResourceHandle;
            if (texture == null)
                continue;
            var path = SkinProbe.ResolvePath(SkinProbe.ReadName(texture->FileName));
            if (path.Equals(diffuse, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static PosedVertex[] Pose(PickMesh mesh, Dictionary<string, Matrix4x4> bones, Matrix4x4 world)
    {
        var posed = new PosedVertex[mesh.Positions.Length];
        for (var i = 0; i < mesh.Positions.Length; i++)
        {
            var bind = mesh.Positions[i];
            var local = bind;
            var indices = i < mesh.BlendIndices.Length ? mesh.BlendIndices[i] : [];
            var weights = i < mesh.BlendWeights.Length ? mesh.BlendWeights[i] : [];
            if (mesh.BoneTable.Length > 0 && indices.Length > 0 && weights.Length > 0)
            {
                var blended = Vector3.Zero;
                var total = 0f;
                for (var influence = 0; influence < indices.Length && influence < weights.Length; influence++)
                {
                    var weight = weights[influence];
                    if (weight <= 0.0001f)
                        continue;

                    var tableIndex = indices[influence];
                    if (tableIndex >= mesh.BoneTable.Length)
                        continue;

                    var boneIndex = mesh.BoneTable[tableIndex];
                    if (boneIndex >= mesh.BoneNames.Length)
                        continue;

                    if (!bones.TryGetValue(mesh.BoneNames[boneIndex], out var skin))
                        continue;

                    blended += Vector3.Transform(bind, skin) * weight;
                    total += weight;
                }

                if (total > 0.0001f)
                    local = blended / total;
            }

            posed[i] = new PosedVertex
            {
                Position = Vector3.Transform(local, world),
                Uv = i < mesh.Uvs.Length ? mesh.Uvs[i] : Vector2.Zero,
            };
        }

        return posed;
    }

    private static unsafe Dictionary<string, Matrix4x4> ReadBones(Skeleton* skeleton)
    {
        var bones = new Dictionary<string, Matrix4x4>(StringComparer.OrdinalIgnoreCase);
        var partialCount = skeleton->PartialSkeletonCount;
        if (partialCount == 0 || partialCount > 16 || skeleton->PartialSkeletons == null || skeleton->SkeletonResourceHandles == null)
            return bones;

        for (var partial = 0; partial < partialCount; partial++)
        {
            var handle = skeleton->SkeletonResourceHandles[partial];
            var pose = skeleton->PartialSkeletons[partial].GetHavokPose(0);
            if (handle == null || pose == null || handle->HavokSkeleton == null)
                continue;

            var havok = handle->HavokSkeleton;
            var count = (int)handle->BoneCount;
            if (count <= 0 || count > 512)
                continue;
            if (pose->ModelPose.Length < count || havok->Bones.Length < count)
                continue;

            for (var i = 0; i < count; i++)
            {
                var name = havok->Bones[i].Name.ToString();
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                var posed = FromQs(pose->ModelPose[i]);
                var skin = posed;
                if (handle->InverseBoneMatrix != null)
                    skin = Matrix4x4.Multiply(ToMatrix(handle->InverseBoneMatrix[i]), posed);

                bones[name] = skin;
            }
        }

        return bones;
    }

    private static unsafe Matrix4x4 WorldMatrix(CharacterBase* characterBase, ICharacter character)
    {
        var skeleton = characterBase->Skeleton;
        if (skeleton != null && TryTransform(skeleton->Transform.Position, skeleton->Transform.Rotation, skeleton->Transform.Scale, out var drawn))
            return drawn;

        if (TryTransform(characterBase->Position, characterBase->Rotation, characterBase->Scale, out var fallback))
            return fallback;

        return Matrix4x4.CreateTranslation(character.Position);
    }

    private static bool TryTransform(FFXIVClientStructs.FFXIV.Common.Math.Vector3 rawPosition, FFXIVClientStructs.FFXIV.Common.Math.Quaternion rawRotation, FFXIVClientStructs.FFXIV.Common.Math.Vector3 rawScale, out Matrix4x4 matrix)
    {
        matrix = Matrix4x4.Identity;
        var scale = new Vector3(rawScale.X, rawScale.Y, rawScale.Z);
        if (scale.LengthSquared() < 0.0001f)
            scale = Vector3.One;

        var rotation = new Quaternion(rawRotation.X, rawRotation.Y, rawRotation.Z, rawRotation.W);
        if (rotation.LengthSquared() < 0.0001f)
            rotation = Quaternion.Identity;
        else
            rotation = Quaternion.Normalize(rotation);

        var position = new Vector3(rawPosition.X, rawPosition.Y, rawPosition.Z);
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
            return false;

        matrix = Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(position);
        return true;
    }

    private static Matrix4x4 FromQs(FFXIVClientStructs.Havok.Common.Base.Math.QsTransform.hkQsTransformf transform)
    {
        var scale = new Vector3(transform.Scale.X, transform.Scale.Y, transform.Scale.Z);
        if (scale.LengthSquared() < 0.0001f)
            scale = Vector3.One;

        var rotation = new Quaternion(transform.Rotation.X, transform.Rotation.Y, transform.Rotation.Z, transform.Rotation.W);
        if (rotation.LengthSquared() < 0.0001f)
            rotation = Quaternion.Identity;

        return Matrix4x4.CreateScale(scale)
            * Matrix4x4.CreateFromQuaternion(rotation)
            * Matrix4x4.CreateTranslation(transform.Translation.X, transform.Translation.Y, transform.Translation.Z);
    }

    private static Matrix4x4 ToMatrix(FFXIVClientStructs.FFXIV.Common.Math.Matrix4x4 matrix)
        => new(
            matrix.M11, matrix.M12, matrix.M13, matrix.M14,
            matrix.M21, matrix.M22, matrix.M23, matrix.M24,
            matrix.M31, matrix.M32, matrix.M33, matrix.M34,
            matrix.M41, matrix.M42, matrix.M43, matrix.M44);

    private PickModel? Load(string path)
    {
        if (path.Length == 0)
            return null;
        if (models.TryGetValue(path, out var cached) && cached != null)
            return cached;
        if (failedAt.TryGetValue(path, out var failed) && Environment.TickCount64 - failed < 1000)
            return null;

        try
        {
            var bytes = ReadModel(path);
            if (bytes == null || bytes.Length < 68)
            {
                failedAt[path] = Environment.TickCount64;
                return null;
            }

            var loaded = MdlPickMesh.Parse(bytes);
            models[path] = loaded;
            failedAt.Remove(path);
            return loaded;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Sharpie could not load model {Path}.", path);
            failedAt[path] = Environment.TickCount64;
            return null;
        }
    }

    private byte[]? ReadModel(string path)
    {
        path = SkinProbe.ResolvePath(path);
        if (SkinProbe.IsDiskPath(path) || System.IO.Path.IsPathRooted(path))
        {
            if (System.IO.File.Exists(path))
                return System.IO.File.ReadAllBytes(path);
        }
        else
        {
            var game = data.GetFile(path)?.Data;
            if (game != null)
                return game;
        }

        foreach (var resolved in PenumbraPaths.Reverse(path, SkinProbe.CurrentIndex))
        {
            var named = SkinProbe.ResolvePath(resolved.Replace('\\', '/'));
            if (named.Length == 0 || named.Equals(path, StringComparison.OrdinalIgnoreCase))
                continue;
            var bytes = data.GetFile(named)?.Data;
            if (bytes != null)
                return bytes;
        }

        return data.GetFile(path)?.Data;
    }

    private static unsafe string ModelPath(CharacterBase* characterBase, int slot)
    {
        if (characterBase->Models == null || slot >= characterBase->SlotCount)
            return "";

        var model = characterBase->Models[slot];
        if (model == null || model->ModelResourceHandle == null)
            return "";

        return SkinProbe.ResolvePath(SkinProbe.ReadName(model->ModelResourceHandle->FileName));
    }

    private static bool Hit(Vector3 origin, Vector3 direction, Vector3 a, Vector3 b, Vector3 c, out float distance, out float u, out float v)
    {
        distance = 0f;
        u = 0f;
        v = 0f;
        var edge1 = b - a;
        var edge2 = c - a;
        var p = Vector3.Cross(direction, edge2);
        var det = Vector3.Dot(edge1, p);
        if (MathF.Abs(det) < 0.0000001f)
            return false;

        var inv = 1f / det;
        var t = origin - a;
        u = Vector3.Dot(t, p) * inv;
        if (u < 0f || u > 1f)
            return false;

        var q = Vector3.Cross(t, edge1);
        v = Vector3.Dot(direction, q) * inv;
        if (v < 0f || u + v > 1f)
            return false;

        distance = Vector3.Dot(edge2, q) * inv;
        return distance > 0.001f;
    }

    private static bool Contains(string text, string part)
        => part.Length > 0 && text.Contains(part, StringComparison.OrdinalIgnoreCase);

    private struct PosedVertex
    {
        public Vector3 Position;
        public Vector2 Uv;
    }
}
