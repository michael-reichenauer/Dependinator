using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Dependinator.UI.Modeling.Dtos;
using Dependinator.UI.Modeling.Sharing;
using Shared;

namespace Dependinator.UI.Shared.CloudSync;

// Serializes and deserializes cloud model payloads, including hashing and compression.
static class CloudModelSerializer
{
    static readonly JsonSerializerOptions serializerOptions = new() { PropertyNameCaseInsensitive = true };

    // Builds the cloud document of a model's snapshot: normalized key/path, the hash of what
    // the model is made of, timestamp, and compressed body.
    public static CloudModelDocument CreateDocument(string modelPath, ModelDto modelDto)
    {
        string normalizedPath = CloudModelPath.Normalize(modelPath);
        // What was synced with the cloud is each device's own
        modelDto = modelDto with { CloudSync = null };
        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(modelDto, serializerOptions);
        byte[] compressedBytes = Compress(jsonBytes);

        return new CloudModelDocument(
            CloudModelPath.CreateKey(normalizedPath),
            normalizedPath,
            DateTimeOffset.UtcNow,
            GetSnapshotHash(GetStructureHash(modelDto), modelDto.ParsedFrom?.Branch),
            compressedBytes.LongLength,
            Convert.ToBase64String(compressedBytes)
        );
    }

    // The hash of a snapshot: what the model is made of and the branch it is said to be of.
    // The branch is in it so that a device which shows the snapshot takes it again when the
    // same code is now of another branch: its picture and its edits are said to be of that.
    // A hash of the two, not the name itself: the cloud keeps the hash where only plain
    // letters go (a blob's metadata), and a branch can have any.
    public static string GetSnapshotHash(string structureHash, string? branch) =>
        string.IsNullOrEmpty(branch)
            ? structureHash
            : Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{structureHash}\n{branch}")));

    public static CloudUserPartUpdate CreateUserPartUpdate(
        string modelPath,
        string baseVersion,
        ModelFiles files,
        string? branch = null
    ) => new(CloudModelPath.Normalize(modelPath), baseVersion, files.Rules, files.Layout, branch);

    // A hash of what the model is made of, as a parse gives it: the nodes and links with their
    // parsed properties, in a fixed order, without anything of the layout. Two models of the
    // same source have the same structure hash whatever was laid out, shown or loaded in which
    // order, so it tells a new parse result from a model that only looks different. A line's
    // parsed description is not in it: which lines are saved depends on what was shown. Nor
    // are the nodes and links the user drew (notes, zones): they are the user's part, and
    // counted here an edit on one device was a new snapshot for every other.
    // It is the hash of a model's snapshot in the cloud: a device sends the snapshot again only
    // when a parse made something else of the model.
    public static string GetStructureHash(ModelDto modelDto)
    {
        StringComparer ordinal = StringComparer.Ordinal;
        Structure structure = new(
            [
                .. modelDto
                    .Nodes.Where(n => !n.IsManual)
                    .OrderBy(n => n.Name, ordinal)
                    .Select(n => new NodeDto
                    {
                        Name = n.Name,
                        ParentName = n.ParentName,
                        Type = n.Type,
                        Properties = n.Properties,
                    }),
            ],
            [
                .. modelDto
                    .Links.Where(l => !l.IsManual)
                    .OrderBy(l => l.SourceName, ordinal)
                    .ThenBy(l => l.TargetName, ordinal)
                    .ThenBy(l => l.TargetType, ordinal),
            ],
            [.. modelDto.ParseProblems.Select(p => JsonSerializer.Serialize(p, serializerOptions)).Order(ordinal)]
        );

        // One pass over the whole structure, like the content hash: a string and a hash step
        // per node and link took as long as the content hash itself (the demo, 12k nodes)
        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(structure, serializerOptions);
        return Convert.ToHexString(SHA256.HashData(jsonBytes)).ToLowerInvariant();
    }

    sealed record Structure(IReadOnlyList<NodeDto> Nodes, IReadOnlyList<LinkDto> Links, IReadOnlyList<string> Problems);

    // Deserializes a compressed cloud document back into a model DTO.
    public static Result<ModelDto> ReadModel(CloudModelDocument document)
    {
        try
        {
            byte[] compressedBytes = Convert.FromBase64String(document.CompressedContentBase64);
            byte[] jsonBytes = Decompress(compressedBytes);
            ModelDto? modelDto = JsonSerializer.Deserialize<ModelDto>(jsonBytes, serializerOptions);
            if (modelDto is null)
                return new Error("Device sync returned an empty model.");

            return modelDto;
        }
        catch (Exception ex)
        {
            return new Error(ex);
        }
    }

    // Reads a pulled document with the cloud's own hash of it (PulledModel).
    public static Result<PulledModel> ReadPulledModel(CloudModelDocument document)
    {
        Result<ModelDto> modelResult = ReadModel(document);
        if (modelResult is not ModelDto modelDto)
            return modelResult.Error;

        return new PulledModel(modelDto with { CloudSync = null }, document.ContentHash ?? "");
    }

    // Compresses JSON bytes with GZip (smallest size mode).
    static byte[] Compress(byte[] jsonBytes)
    {
        using MemoryStream output = new();
        using (GZipStream gzip = new(output, CompressionLevel.SmallestSize, leaveOpen: true))
            gzip.Write(jsonBytes);

        return output.ToArray();
    }

    // Decompresses GZip payload from remote storage.
    static byte[] Decompress(byte[] compressedBytes)
    {
        using MemoryStream input = new(compressedBytes);
        using GZipStream gzip = new(input, CompressionMode.Decompress);
        using MemoryStream output = new();
        gzip.CopyTo(output);
        return output.ToArray();
    }
}
