using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Orbit3D.Engine.Graphics;

/// <summary>
/// Uploads Orbit-owned <see cref="Mesh3D"/> CPU data into backend-neutral <see cref="MeshRenderResource"/> buffers through an <see cref="IRenderDevice"/>.
/// </summary>
public static class MeshBufferUploader
{
    /// <summary>
    /// Creates an immutable <see cref="MeshRenderResource"/> containing the packed vertex and index buffers for <paramref name="mesh"/>.
    /// </summary>
    /// <param name="device">The active render device that will own the created buffers.</param>
    /// <param name="mesh">The Orbit-owned CPU mesh data to upload.</param>
    /// <returns>A device-owned <see cref="MeshRenderResource"/> ready for indexed drawing.</returns>
    public static MeshRenderResource Create(IRenderDevice device, Mesh3D mesh)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(mesh);
        ObjectDisposedException.ThrowIf(device.IsDisposed, device);
        if (!mesh.IsValid())
            throw new ArgumentException("Mesh data is invalid or incomplete.", nameof(mesh));
        if (!Enum.IsDefined(mesh.Topology))
            throw new ArgumentOutOfRangeException(nameof(mesh), "Mesh topology is not supported.");

        var positions = mesh.Positions!;
        if (mesh.IndexFormat == IndexFormat.UInt16)
        {
            foreach (var index in mesh.Indices16!)
            {
                if (index >= positions.Length)
                    throw new ArgumentException("Mesh contains an index outside its vertex range.", nameof(mesh));
            }
        }
        else
        {
            foreach (var index in mesh.Indices32!)
            {
                if (index >= positions.Length)
                    throw new ArgumentException("Mesh contains an index outside its vertex range.", nameof(mesh));
            }
        }

        var normals = mesh.Normals;
        var uvs = mesh.TextureCoordinates;
        var skinning = mesh.Skinning;
        byte[] vertexData;
        int stride;

        if (skinning is not null)
        {
            stride = sizeof(float) * 16;
            vertexData = new byte[checked(positions.Length * stride)];
            for (var vertexIndex = 0; vertexIndex < positions.Length; vertexIndex++)
            {
                var destination = vertexData.AsSpan(vertexIndex * stride, stride);
                var offset = 0;
                WriteVector3(destination, ref offset, positions[vertexIndex]);
                WriteVector3(destination, ref offset, normals is not null ? normals[vertexIndex] : Vector3.UnitY);
                WriteVector2(destination, ref offset, uvs is not null ? uvs[vertexIndex] : Vector2.Zero);

                var boneBase = vertexIndex * SkinningData.MaxInfluencesPerVertex;
                var boneIndices = new Vector4(
                    skinning.BoneIndices[boneBase + 0],
                    skinning.BoneIndices[boneBase + 1],
                    skinning.BoneIndices[boneBase + 2],
                    skinning.BoneIndices[boneBase + 3]);
                WriteVector4(destination, ref offset, boneIndices);
                WriteVector4(destination, ref offset, skinning.BoneWeights[vertexIndex]);
            }
        }
        else
        {
            var tangents = normals is not null && uvs is not null ? mesh.Tangents : null;
            var hasNormals = normals is not null;
            var hasUvs = uvs is not null;
            stride = sizeof(float) * (3 + (hasNormals ? 3 : 0) + (hasUvs ? 2 : 0) + (tangents is not null ? 3 : 0));
            vertexData = new byte[checked(positions.Length * stride)];
            for (var vertexIndex = 0; vertexIndex < positions.Length; vertexIndex++)
            {
                var destination = vertexData.AsSpan(vertexIndex * stride, stride);
                var offset = 0;
                WriteVector3(destination, ref offset, positions[vertexIndex]);
                if (normals is not null)
                    WriteVector3(destination, ref offset, normals[vertexIndex]);
                if (uvs is not null)
                    WriteVector2(destination, ref offset, uvs[vertexIndex]);
                if (tangents is not null)
                    WriteVector3(destination, ref offset, tangents[vertexIndex]);
            }
        }

        var indexCount = mesh.IndexFormat == IndexFormat.UInt16 ? mesh.Indices16!.Length : mesh.Indices32!.Length;
        var indexData = mesh.IndexFormat == IndexFormat.UInt16
            ? MemoryMarshal.AsBytes(mesh.Indices16!.AsSpan()).ToArray()
            : MemoryMarshal.AsBytes(mesh.Indices32!.AsSpan()).ToArray();

        var vertexBuffer = device.CreateVertexBuffer(new VertexBufferDescription(positions.Length, stride), vertexData);
        try
        {
            var indexBuffer = device.CreateIndexBuffer(new IndexBufferDescription(indexCount, mesh.IndexFormat), indexData);
            return new MeshRenderResource(vertexBuffer, indexBuffer);
        }
        catch
        {
            vertexBuffer.Dispose();
            throw;
        }
    }

    private static void WriteVector2(Span<byte> destination, ref int offset, Vector2 value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(destination[offset..], value.X);
        offset += sizeof(float);
        BinaryPrimitives.WriteSingleLittleEndian(destination[offset..], value.Y);
        offset += sizeof(float);
    }

    private static void WriteVector3(Span<byte> destination, ref int offset, Vector3 value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(destination[offset..], value.X);
        offset += sizeof(float);
        BinaryPrimitives.WriteSingleLittleEndian(destination[offset..], value.Y);
        offset += sizeof(float);
        BinaryPrimitives.WriteSingleLittleEndian(destination[offset..], value.Z);
        offset += sizeof(float);
    }

    private static void WriteVector4(Span<byte> destination, ref int offset, Vector4 value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(destination[offset..], value.X);
        offset += sizeof(float);
        BinaryPrimitives.WriteSingleLittleEndian(destination[offset..], value.Y);
        offset += sizeof(float);
        BinaryPrimitives.WriteSingleLittleEndian(destination[offset..], value.Z);
        offset += sizeof(float);
        BinaryPrimitives.WriteSingleLittleEndian(destination[offset..], value.W);
        offset += sizeof(float);
    }
}
