using Microsoft.AspNetCore.Http;

namespace Sehatak.Infrastructure.Storage;

/// <summary>نفس السلوك القديم: wwwroot/uploads/{folder}/{guid}{ext} ويرجّع /uploads/{folder}/{file}.</summary>
public class LocalUploadStore : IUploadStore
{
    private static string UploadsRoot =>
        Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "uploads");

    public async Task<string> SaveAsync(IFormFile file, string folder, CancellationToken ct = default)
    {
        var dir = Path.Combine(UploadsRoot, folder);
        Directory.CreateDirectory(dir);

        var fileName = Guid.NewGuid() + Path.GetExtension(file.FileName);
        var path = Path.Combine(dir, fileName);

        await using var stream = new FileStream(path, FileMode.Create);
        await file.CopyToAsync(stream, ct);

        return $"/uploads/{folder}/{fileName}";
    }

    public Task DeleteAsync(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !url.StartsWith("/uploads/", StringComparison.Ordinal))
            return Task.CompletedTask;

        var root = Path.GetFullPath(UploadsRoot);
        var full = Path.GetFullPath(Path.Combine(
            Directory.GetCurrentDirectory(), "wwwroot", url.TrimStart('/').Replace('/', Path.DirectorySeparatorChar)));

        // حماية: ما نحذف إلا شي داخل مجلد uploads
        if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
            File.Delete(full);

        return Task.CompletedTask;
    }
}
