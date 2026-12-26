using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.FFXIV.Client.System.Resource.Handle;
using FFXIVClientStructs.STD;
using SceneObjectType = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.ObjectType;

namespace Sharpie;

internal sealed class SkinHit
{
    public string Slot = "";
    public string Material = "";
    public string Diffuse = "";
    public string Layout = "";
    public List<string> Textures = [];
}

internal static class SkinProbe
{
    private static readonly string[] SlotNames = ["Head", "Body", "Hands", "Legs", "Feet"];

    public static unsafe List<SkinHit> Read(ICharacter character)
    {
        var hits = new List<SkinHit>();
        if (character.Address == 0)
            return hits;

        var drawn = ((GameObject*)character.Address)->GetDrawObject();
        if (drawn == null || drawn->GetObjectType() != SceneObjectType.CharacterBase)
            return hits;

        var characterBase = (CharacterBase*)drawn;
        if (characterBase->GetModelType() != CharacterBase.ModelType.Human)
            return hits;

        var human = (Human*)drawn;
        for (var slot = 0; slot < SlotNames.Length; slot++)
        {
            var hit = ReadSlot(human, characterBase, slot);
            if (hit != null)
                hits.Add(hit);
        }

        return hits;
    }

    internal static unsafe string DiffuseOf(MaterialResourceHandle* material)
    {
        if (material == null)
            return "";

        var hit = ReadMaterial("", material);
        return hit?.Diffuse ?? "";
    }

    internal static unsafe TextureResourceHandle* FindDrawnDiffuse(ICharacter character, string slotName, string diffusePath)
    {
        if (!TryGetHuman(character, out var human, out var characterBase))
            return null;

        var slot = Array.IndexOf(SlotNames, slotName);
        if (slot < 0)
            return null;

        TextureResourceHandle* fallback = null;
        var materials = stackalloc MaterialResourceHandle*[40];
        var count = CollectSlotMaterials(human, characterBase, slot, materials, 40);
        for (var i = 0; i < count; i++)
        {
            var handle = FindTexture(materials[i], diffusePath);
            if (handle == null)
                continue;
            if (MaterialOnModel(characterBase, slot, materials[i]))
                return handle;
            if (fallback == null)
                fallback = handle;
        }

        return fallback;
    }

    public static string Describe(ICharacter character)
    {
        var data = character.CustomizeData;
        return $"{RaceName(data.Race, data.Tribe)} {(data.Sex == 1 ? "female" : "male")}";
    }

    private static unsafe SkinHit? ReadSlot(Human* human, CharacterBase* characterBase, int slot)
    {
        SkinHit? best = null;
        var bestScore = int.MinValue;
        var materials = stackalloc MaterialResourceHandle*[40];
        var count = CollectSlotMaterials(human, characterBase, slot, materials, 40);
        for (var i = 0; i < count; i++)
        {
            var material = materials[i];
            var hit = ReadMaterial(SlotNames[slot], material);
            if (hit == null || hit.Diffuse.Length == 0)
                continue;

            var score = MaterialScore(hit);
            if (MaterialOnModel(characterBase, slot, material))
                score += 25;
            if (score <= bestScore)
                continue;

            best = hit;
            bestScore = score;
        }

        return best;
    }

    private static unsafe bool TryGetHuman(ICharacter character, out Human* human, out CharacterBase* characterBase)
    {
        human = null;
        characterBase = null;
        if (character.Address == 0)
            return false;

        var drawn = ((GameObject*)character.Address)->GetDrawObject();
        if (drawn == null || drawn->GetObjectType() != SceneObjectType.CharacterBase)
            return false;

        characterBase = (CharacterBase*)drawn;
        if (characterBase->GetModelType() != CharacterBase.ModelType.Human)
            return false;

        human = (Human*)drawn;
        return true;
    }

    private static unsafe int CollectSlotMaterials(Human* human, CharacterBase* characterBase, int slot, MaterialResourceHandle** materials, int capacity)
    {
        var count = 0;
        var skins = human->SlotSkinMaterials;
        if (slot < skins.Length && skins[slot].Value != null && count < capacity)
            materials[count++] = skins[slot].Value;

        if (characterBase->Models == null || slot >= characterBase->SlotCount)
            return count;

        var model = characterBase->Models[slot];
        if (model == null || model->Materials == null)
            return count;

        var materialCount = model->MaterialCount;
        if (materialCount <= 0 || materialCount > 32)
            return count;

        for (var i = 0; i < materialCount && count < capacity; i++)
        {
            var drawn = model->Materials[i];
            if (drawn == null || drawn->MaterialResourceHandle == null)
                continue;

            var seen = false;
            for (var j = 0; j < count; j++)
            {
                if (materials[j] == drawn->MaterialResourceHandle)
                    seen = true;
            }

            if (!seen)
                materials[count++] = drawn->MaterialResourceHandle;
        }

        return count;
    }

    private static unsafe bool MaterialOnModel(CharacterBase* characterBase, int slot, MaterialResourceHandle* material)
    {
        if (characterBase->Models == null || slot >= characterBase->SlotCount)
            return false;

        var model = characterBase->Models[slot];
        if (model == null || model->Materials == null)
            return false;

        var count = model->MaterialCount;
        if (count <= 0 || count > 32)
            return false;

        for (var i = 0; i < count; i++)
        {
            var drawn = model->Materials[i];
            if (drawn != null && drawn->MaterialResourceHandle == material)
                return true;
        }

        return false;
    }

    private static unsafe TextureResourceHandle* FindTexture(MaterialResourceHandle* material, string diffusePath)
    {
        if (material == null)
            return null;

        var count = material->TextureCount;
        if (count == 0 || count > 16 || material->Textures == null)
            return null;

        for (var i = 0; i < count; i++)
        {
            var texture = material->Textures[i].TextureResourceHandle;
            if (texture == null)
                continue;

            var path = ResolvePath(ReadName(texture->FileName));
            if (path.Equals(diffusePath, StringComparison.OrdinalIgnoreCase))
                return texture;
        }

        return null;
    }

    private static unsafe SkinHit? ReadMaterial(string slot, MaterialResourceHandle* material)
    {
        var path = ResolvePath(ReadName(material->FileName));
        if (path.Length == 0)
            return null;

        var hit = new SkinHit
        {
            Slot = slot,
            Material = path,
        };

        var count = material->TextureCount;
        if (count == 0 || count > 16 || material->Textures == null)
            return hit;

        var bestScore = 0;
        for (var i = 0; i < count; i++)
        {
            var texture = material->Textures[i].TextureResourceHandle;
            if (texture == null)
                continue;

            var texturePath = ResolvePath(ReadName(texture->FileName));
            if (texturePath.Length == 0)
                continue;

            hit.Textures.Add(texturePath);
            var score = DiffuseScore(texturePath);
            if (score <= bestScore)
                continue;

            hit.Diffuse = texturePath;
            bestScore = score;
        }

        hit.Layout = GuessLayout(hit.Material, hit.Diffuse);
        return hit;
    }

    private static int MaterialScore(SkinHit hit)
    {
        var score = DiffuseScore(hit.Diffuse);
        var text = hit.Material + " " + hit.Diffuse;
        if (Contains(text, "bibo"))
            score += 40;
        if (Contains(text, "tfgen3") || Contains(text, "tf3gen3"))
            score += 10;
        if (Contains(hit.Material, "b0001") || Contains(hit.Material, "skin"))
            score += 8;
        return score;
    }

    internal static int DiffuseScore(string path)
    {
        if (!IsDiffuse(path))
            return 0;
        if (Contains(path, "bibo") && Contains(path, "base"))
            return 100;
        if (Contains(path, "_base.tex"))
            return 90;
        if (Contains(path, "tfgen3") || Contains(path, "tf3gen3"))
            return 80;
        if (Contains(path, "_b_d.tex"))
            return 70;
        if (Contains(path, "_d.tex"))
            return 50;
        return 10;
    }

    private static bool LooksLikeBody(SkinHit hit)
    {
        if (Contains(hit.Material, "b0001") || Contains(hit.Material, "bibo") || Contains(hit.Material, "skin"))
            return true;

        foreach (var texture in hit.Textures)
        {
            if (Contains(texture, "b0001") || Contains(texture, "bibo_") || Contains(texture, "tfgen3") || Contains(texture, "skin"))
                return true;
        }

        return false;
    }

    internal static string GuessLayout(string material, string diffuse)
    {
        var text = material + " " + diffuse;
        if (Contains(text, "bibo_") || Contains(text, "_bibo.mtrl"))
            return "Bibo layout";
        if (Contains(text, "tfgen3") || Contains(text, "tf3gen3"))
            return "Gen3 layout";
        if (Contains(text, "nyaughty/eve") || Contains(text, "/gen3_"))
            return "Eve / Gen3 layout";
        if (IsDiskPath(material) || IsDiskPath(diffuse))
            return "modded skin";
        if (Contains(text, "_b_d.tex") || Contains(text, "_b.mtrl"))
            return "TBSE / Gen3 compat";
        if (Contains(diffuse, "chara/human/") && Contains(diffuse, "_base.tex"))
            return "Vanilla";
        if (Contains(material, "_a.mtrl") && diffuse.Length == 0)
            return "Vanilla";
        return "loaded skin";
    }

    internal static bool IsDiffuse(string path)
    {
        if (Contains(path, "_norm") || Contains(path, "_n.tex") || Contains(path, "mask") || Contains(path, "_s.tex")
            || Contains(path, "_spec") || Contains(path, "occlusion") || Contains(path, "_id.tex"))
            return false;

        return Contains(path, "_base.tex")
            || Contains(path, "_d.tex")
            || Contains(path, "_b_d.tex")
            || (Contains(path, "bibo") && Contains(path, "base"))
            || Contains(path, "tfgen3")
            || Contains(path, "tf3gen3");
    }

    internal static string ResolvePath(string raw)
    {
        if (raw.Length == 0 || raw[0] != '|')
            return raw;

        var split = raw.IndexOf('|', 1);
        if (split < 0 || split + 1 >= raw.Length)
            return raw;

        return raw[(split + 1)..];
    }

    internal static bool IsDiskPath(string path)
        => path.Length >= 3 && path[1] == ':' && (path[2] == '/' || path[2] == '\\');

    internal static unsafe string ReadName(StdString name)
    {
        var text = name.ToString();
        return string.IsNullOrWhiteSpace(text) ? "" : text.Replace('\\', '/');
    }

    private static bool Contains(string text, string part)
        => text.Contains(part, StringComparison.OrdinalIgnoreCase);

    private static string RaceName(byte race, byte tribe) => race switch
    {
        1 => tribe == 2 ? "Highlander" : "Midlander",
        2 => "Elezen",
        3 => "Lalafell",
        4 => "Miqo'te",
        5 => "Roegadyn",
        6 => tribe == 16 ? "Xaela" : "Raen",
        7 => "Hrothgar",
        8 => "Viera",
        _ => "Race " + race,
    };
}
