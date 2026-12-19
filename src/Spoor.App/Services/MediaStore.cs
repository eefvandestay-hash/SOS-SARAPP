using System.Security.Cryptography;

namespace Spoor.App.Services;

/// <summary>Opgeslagen foto: lokaal pad plus gegevens voor de <c>Attachment</c>.</summary>
public sealed record StoredMedia(Guid Id, string FileName, string LocalPath, long SizeBytes, string Sha256, string ContentType);

/// <summary>
/// Bewaart foto's in de app-map, per zoekactie. De originele foto blijft onbewerkt (bewijswaarde);
/// de SHA-256 wordt tijdens het kopiëren berekend en later bij upload gecontroleerd.
/// </summary>
public sealed class MediaStore
{
    public static string Root => Path.Combine(FileSystem.AppDataDirectory, "media");

    public static string PathFor(Guid operationId, string fileName) =>
        Path.Combine(Root, operationId.ToString(), fileName);

    public async Task<StoredMedia> SaveAsync(Stream source, Guid operationId, string extension = ".jpg",
        string contentType = "image/jpeg")
    {
        var id = Spoor.Core.Common.Uuid7.NewGuid();
        string fileName = id + extension;
        string path = PathFor(operationId, fileName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        using var sha = SHA256.Create();
        long size = 0;
        await using (var target = File.Create(path))
        {
            var buffer = new byte[81920];
            int read;
            while ((read = await source.ReadAsync(buffer)) > 0)
            {
                sha.TransformBlock(buffer, 0, read, null, 0);
                await target.WriteAsync(buffer.AsMemory(0, read));
                size += read;
            }
            sha.TransformFinalBlock([], 0, 0);
        }

        return new StoredMedia(id, fileName, path, size, Convert.ToHexString(sha.Hash!).ToLowerInvariant(), contentType);
    }

    public void Delete(StoredMedia media)
    {
        try { File.Delete(media.LocalPath); } catch (IOException) { }
    }
}
