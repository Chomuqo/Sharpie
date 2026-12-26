using System;
using System.Security.Cryptography;
using System.Text;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;

namespace Sharpie;

internal static class CharacterHash
{
    public static string Of(ICharacter character)
    {
        if (character is not IPlayerCharacter player)
            return "";
        return Of(player.Name.TextValue, player.HomeWorld.RowId);
    }

    public static string Of(string name, uint homeWorld)
    {
        name = name.Trim();
        if (name.Length == 0 || homeWorld == 0)
            return "";

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("sharpie-char:" + name + "@" + homeWorld));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
