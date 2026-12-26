using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;

namespace Sharpie;

internal sealed class PickModel
{
    public PickMesh[] Meshes = [];
    public string[] Materials = [];
}

internal sealed class PickMesh
{
    public int MaterialIndex;
    public Vector3[] Positions = [];
    public Vector2[] Uvs = [];
    public ushort[][] BlendIndices = [];
    public float[][] BlendWeights = [];
    public ushort[] Indices = [];
    public ushort[] BoneTable = [];
    public string[] BoneNames = [];
}

internal static class MdlPickMesh
{
    public static PickModel Parse(byte[] data)
    {
        using var stream = new MemoryStream(data, writable: false);
        using var reader = new BinaryReader(stream);

        var version = reader.ReadUInt32();
        reader.ReadUInt32();
        reader.ReadUInt32();
        var declarationCount = reader.ReadUInt16();
        reader.ReadUInt16();
        var vertexOffset = ReadUInt32s(reader, 3);
        var indexOffset = ReadUInt32s(reader, 3);
        ReadUInt32s(reader, 3);
        ReadUInt32s(reader, 3);
        reader.ReadByte();
        reader.ReadByte();
        reader.ReadByte();
        reader.ReadByte();

        var declarations = new VertexElement[declarationCount][];
        for (var i = 0; i < declarationCount; i++)
            declarations[i] = ReadDeclaration(reader);

        reader.ReadUInt16();
        reader.ReadUInt16();
        var stringSize = reader.ReadUInt32();
        var strings = reader.ReadBytes(checked((int)stringSize));

        reader.ReadSingle();
        var meshCount = reader.ReadUInt16();
        var attributeCount = reader.ReadUInt16();
        var submeshCount = reader.ReadUInt16();
        var materialCount = reader.ReadUInt16();
        var boneCount = reader.ReadUInt16();
        var boneTableCount = reader.ReadUInt16();
        var shapeCount = reader.ReadUInt16();
        var shapeMeshCount = reader.ReadUInt16();
        var shapeValueCount = reader.ReadUInt16();
        reader.ReadByte();
        reader.ReadByte();
        var elementIdCount = reader.ReadUInt16();
        var terrainShadowMeshCount = reader.ReadByte();
        var flags2 = reader.ReadByte();
        reader.ReadSingle();
        reader.ReadSingle();
        reader.ReadUInt16();
        var terrainShadowSubmeshCount = reader.ReadUInt16();
        reader.ReadBytes(16);

        for (var i = 0; i < elementIdCount; i++)
            reader.ReadBytes(32);

        var lodMeshIndex = new ushort[3];
        var lodMeshCount = new ushort[3];
        for (var i = 0; i < 3; i++)
        {
            lodMeshIndex[i] = reader.ReadUInt16();
            lodMeshCount[i] = reader.ReadUInt16();
            reader.ReadBytes(56);
        }

        if ((flags2 & 0x10) != 0)
            reader.ReadBytes(3 * 24);

        var meshes = new MeshInfo[meshCount];
        for (var i = 0; i < meshCount; i++)
            meshes[i] = ReadMesh(reader);

        reader.ReadBytes(attributeCount * 4);
        reader.ReadBytes(terrainShadowMeshCount * 20);
        reader.ReadBytes(submeshCount * 16);
        reader.ReadBytes(terrainShadowSubmeshCount * 12);

        var materialOffsets = ReadUInt32s(reader, materialCount);
        var boneOffsets = ReadUInt32s(reader, boneCount);
        var boneTables = ReadBoneTables(reader, boneTableCount, version);

        reader.ReadBytes(shapeCount * 16);
        reader.ReadBytes(shapeMeshCount * 12);
        reader.ReadBytes(shapeValueCount * 4);
        var boneMapSize = reader.ReadUInt32();
        reader.ReadBytes(checked((int)boneMapSize));
        var padding = reader.ReadByte();
        reader.ReadBytes(padding);

        var boneNames = new string[boneCount];
        for (var i = 0; i < boneCount; i++)
            boneNames[i] = ReadString(strings, boneOffsets[i]);

        var materials = new string[materialCount];
        for (var i = 0; i < materialCount; i++)
            materials[i] = ReadString(strings, materialOffsets[i]);

        var first = lodMeshIndex[0];
        var count = lodMeshCount[0];
        if (count == 0)
        {
            first = 0;
            count = meshCount;
        }

        var result = new List<PickMesh>();
        for (var i = 0; i < count; i++)
        {
            var meshIndex = first + i;
            if (meshIndex < 0 || meshIndex >= meshes.Length)
                continue;

            var info = meshes[meshIndex];
            if (info.VertexCount == 0 || info.IndexCount < 3 || meshIndex >= declarations.Length)
                continue;

            result.Add(ReadPickMesh(data, info, declarations[meshIndex], boneTables, boneNames, vertexOffset[0], indexOffset[0]));
        }

        return new PickModel
        {
            Meshes = result.ToArray(),
            Materials = materials,
        };
    }

    private static PickMesh ReadPickMesh(
        byte[] data,
        MeshInfo info,
        VertexElement[] declaration,
        ushort[][] boneTables,
        string[] boneNames,
        uint vertexBase,
        uint indexBase)
    {
        var positions = new Vector3[info.VertexCount];
        var uvs = new Vector2[info.VertexCount];
        var indices = new ushort[info.VertexCount][];
        var weights = new float[info.VertexCount][];

        for (var v = 0; v < info.VertexCount; v++)
        {
            indices[v] = [];
            weights[v] = [];
            foreach (var element in declaration)
            {
                if (element.Stream > 2)
                    continue;

                var stride = info.Strides[element.Stream];
                var start = vertexBase + info.VertexOffsets[element.Stream] + (uint)(v * stride) + element.Offset;
                if (start >= data.Length)
                    continue;

                switch (element.Usage)
                {
                    case 0:
                        positions[v] = ReadPosition(data, (int)start, element.Type);
                        break;
                    case 1:
                        weights[v] = ReadWeights(data, (int)start, element.Type);
                        break;
                    case 2:
                        indices[v] = ReadIndices(data, (int)start, element.Type);
                        break;
                    case 4 when element.UsageIndex == 0:
                        uvs[v] = ReadUv(data, (int)start, element.Type);
                        break;
                }
            }
        }

        var triangles = new ushort[info.IndexCount];
        var indexStart = indexBase + info.StartIndex * 2;
        for (var i = 0; i < info.IndexCount; i++)
        {
            var at = (int)indexStart + i * 2;
            triangles[i] = at + 1 < data.Length ? BitConverter.ToUInt16(data, at) : (ushort)0;
        }

        var table = info.BoneTableIndex < boneTables.Length ? boneTables[info.BoneTableIndex] : [];
        if (info.BoneTableIndex == 255)
            table = [];
        return new PickMesh
        {
            MaterialIndex = info.MaterialIndex,
            Positions = positions,
            Uvs = uvs,
            BlendIndices = indices,
            BlendWeights = weights,
            Indices = triangles,
            BoneTable = table,
            BoneNames = boneNames,
        };
    }

    private static Vector3 ReadPosition(byte[] data, int start, byte type)
    {
        if (type == 14 && start + 8 <= data.Length)
            return new Vector3((float)BitConverter.ToHalf(data, start), (float)BitConverter.ToHalf(data, start + 2), (float)BitConverter.ToHalf(data, start + 4));
        if (type == 2 && start + 12 <= data.Length)
            return new Vector3(BitConverter.ToSingle(data, start), BitConverter.ToSingle(data, start + 4), BitConverter.ToSingle(data, start + 8));
        if (type == 3 && start + 12 <= data.Length)
            return new Vector3(BitConverter.ToSingle(data, start), BitConverter.ToSingle(data, start + 4), BitConverter.ToSingle(data, start + 8));
        return Vector3.Zero;
    }

    private static Vector2 ReadUv(byte[] data, int start, byte type)
    {
        if ((type == 1 || type == 3) && start + 8 <= data.Length)
            return new Vector2(BitConverter.ToSingle(data, start), BitConverter.ToSingle(data, start + 4));
        if ((type == 13 || type == 14) && start + 4 <= data.Length)
            return new Vector2((float)BitConverter.ToHalf(data, start), (float)BitConverter.ToHalf(data, start + 2));
        return Vector2.Zero;
    }

    // MDL type 0x11 stores eight byte influences as 0,4,1,5,2,6,3,7.
    // Both attributes must use the same permutation.
    private static int PackedLane(int i) => (i % 4) * 2 + i / 4;

    private static float[] ReadWeights(byte[] data, int start, byte type)
    {
        if ((type == 5 || type == 8) && start + 4 <= data.Length)
            return [data[start] / 255f, data[start + 1] / 255f, data[start + 2] / 255f, data[start + 3] / 255f];

        if (type == 3 && start + 16 <= data.Length)
            return [BitConverter.ToSingle(data, start), BitConverter.ToSingle(data, start + 4), BitConverter.ToSingle(data, start + 8), BitConverter.ToSingle(data, start + 12)];

        if (type == 17 && start + 8 <= data.Length)
        {
            var weights = new float[8];
            for (var i = 0; i < 8; i++)
                weights[i] = data[start + PackedLane(i)] / 255f;
            return weights;
        }

        return [];
    }

    private static ushort[] ReadIndices(byte[] data, int start, byte type)
    {
        if (type == 5 && start + 4 <= data.Length)
            return [data[start], data[start + 1], data[start + 2], data[start + 3]];

        if (type == 17 && start + 8 <= data.Length)
        {
            var indices = new ushort[8];
            for (var i = 0; i < 8; i++)
                indices[i] = data[start + PackedLane(i)];
            return indices;
        }

        return [];
    }

    private static ushort[][] ReadBoneTables(BinaryReader reader, int boneTableCount, uint version)
    {
        var boneTables = new ushort[boneTableCount][];
        if (version >= 0x01000006)
        {
            // Each v6 table offset is in 32-bit words from its own header.
            var stream = reader.BaseStream;
            var end = stream.Position + 4L * boneTableCount;
            for (var i = 0; i < boneTableCount; i++)
            {
                var header = stream.Position;
                var start = header + reader.ReadUInt16() * 4L;
                var count = reader.ReadUInt16();
                stream.Position = start;
                var table = new ushort[count];
                for (var b = 0; b < count; b++)
                    table[b] = reader.ReadUInt16();
                boneTables[i] = table;
                end = Math.Max(end, (stream.Position + 3) & ~3L);
                stream.Position = header + 4;
            }
            stream.Position = end;
            return boneTables;
        }

        for (var i = 0; i < boneTableCount; i++)
        {
            var table = new ushort[64];
            for (var b = 0; b < 64; b++)
                table[b] = reader.ReadUInt16();
            var used = reader.ReadByte();
            reader.ReadBytes(3);
            if (used < table.Length)
                Array.Resize(ref table, used);
            boneTables[i] = table;
        }

        return boneTables;
    }

    private static VertexElement[] ReadDeclaration(BinaryReader reader)
    {
        var elements = new List<VertexElement>();
        for (var i = 0; i < 17; i++)
        {
            var stream = reader.ReadByte();
            var offset = reader.ReadByte();
            var type = reader.ReadByte();
            var usage = reader.ReadByte();
            var usageIndex = reader.ReadByte();
            reader.ReadBytes(3);
            if (stream == 255)
            {
                reader.ReadBytes((16 - i) * 8);
                break;
            }

            elements.Add(new VertexElement(stream, offset, type, usage, usageIndex));
        }

        return elements.ToArray();
    }

    private static MeshInfo ReadMesh(BinaryReader reader)
    {
        var vertexCount = reader.ReadUInt16();
        reader.ReadUInt16();
        var indexCount = reader.ReadUInt32();
        var materialIndex = reader.ReadUInt16();
        reader.ReadUInt16();
        reader.ReadUInt16();
        var boneTableIndex = reader.ReadUInt16();
        var startIndex = reader.ReadUInt32();
        var offsets = ReadUInt32s(reader, 3);
        var strides = reader.ReadBytes(3);
        reader.ReadByte();
        return new MeshInfo
        {
            VertexCount = vertexCount,
            IndexCount = indexCount,
            MaterialIndex = materialIndex,
            BoneTableIndex = boneTableIndex,
            StartIndex = startIndex,
            VertexOffsets = offsets,
            Strides = strides,
        };
    }

    private static uint[] ReadUInt32s(BinaryReader reader, int count)
    {
        var values = new uint[count];
        for (var i = 0; i < count; i++)
            values[i] = reader.ReadUInt32();
        return values;
    }

    private static string ReadString(byte[] strings, uint offset)
    {
        if (offset >= strings.Length)
            return "";

        var end = (int)offset;
        while (end < strings.Length && strings[end] != 0)
            end++;
        return Encoding.UTF8.GetString(strings, (int)offset, end - (int)offset);
    }

    private readonly record struct VertexElement(byte Stream, byte Offset, byte Type, byte Usage, byte UsageIndex);

    private sealed class MeshInfo
    {
        public ushort VertexCount;
        public uint IndexCount;
        public ushort MaterialIndex;
        public ushort BoneTableIndex;
        public uint StartIndex;
        public uint[] VertexOffsets = [];
        public byte[] Strides = [];
    }
}
