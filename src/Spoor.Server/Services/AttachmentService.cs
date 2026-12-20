using System.Security.Cryptography;
using Spoor.Core.Common;
using Spoor.Core.Domain;
using Spoor.Core.Sync;
using Spoor.Server.Auth;
using Spoor.Server.Storage;

namespace Spoor.Server.Services;

public enum UploadOutcome { Stored, AlreadyStored, UnknownAttachment, Forbidden, HashMismatch, TooLarge }

/// <summary>Foto's en andere bijlagen op schijf; de metadata is een gewone <see cref="Attachment"/>-entiteit.</summary>
public sealed class AttachmentService(ISyncStore store, ServerOptions options, TimeProvider time)
{
    public const long MaxBytes = 30 * 1024 * 1024;

    private string Folder => Path.Combine(options.DataDirectory, "attachments");

    public string PathFor(Guid id) => Path.Combine(Folder, id.ToString("N"));

    public async Task<UploadOutcome> StoreAsync(Guid id, Stream body, string? declaredSha256, Caller caller)
    {
        var row = await store.GetAsync(id);
        if (row is null || row.EntityType != nameof(Attachment)) return UploadOutcome.UnknownAttachment;
        if (!caller.CanAccess(row.OperationId)) return UploadOutcome.Forbidden;

        var attachment = SpoorJson.Deserialize<Attachment>(row.Json);
        string target = PathFor(id);
        if (File.Exists(target) && attachment.RemoteUri is not null) return UploadOutcome.AlreadyStored;

        Directory.CreateDirectory(Folder);
        string tmp = target + ".upload";
        long size = 0;
        string hash;
        using (var sha = SHA256.Create())
        await using (var file = File.Create(tmp))
        {
            var buffer = new byte[81920];
            int read;
            while ((read = await body.ReadAsync(buffer)) > 0)
            {
                size += read;
                if (size > MaxBytes)
                {
                    file.Close();
                    File.Delete(tmp);
                    return UploadOutcome.TooLarge;
                }
                sha.TransformBlock(buffer, 0, read, null, 0);
                await file.WriteAsync(buffer.AsMemory(0, read));
            }
            sha.TransformFinalBlock([], 0, 0);
            hash = Convert.ToHexString(sha.Hash!).ToLowerInvariant();
        }

        // De hash in de metadata (vastgelegd op de telefoon) is leidend: zo is aantoonbaar dat de foto niet gewijzigd is.
        string expected = !string.IsNullOrEmpty(attachment.Sha256) ? attachment.Sha256 : declaredSha256 ?? hash;
        if (!string.Equals(expected, hash, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(tmp);
            return UploadOutcome.HashMismatch;
        }

        File.Move(tmp, target, overwrite: true);

        attachment.RemoteUri = $"api/attachments/{id}";
        attachment.SizeBytes = size;
        attachment.UpdatedAt = time.GetUtcNow();
        attachment.Revision++;
        await store.SaveAsync(attachment, row.OperationId);
        return UploadOutcome.Stored;
    }

    public async Task<(string Path, string ContentType)?> OpenAsync(Guid id, Caller caller)
    {
        var row = await store.GetAsync(id);
        if (row is null || row.EntityType != nameof(Attachment) || !caller.CanAccess(row.OperationId)) return null;
        string path = PathFor(id);
        if (!File.Exists(path)) return null;
        return (path, SpoorJson.Deserialize<Attachment>(row.Json).ContentType);
    }
}
