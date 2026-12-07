using CloudinaryDotNet;
using CloudinaryDotNet.Actions;
using Microsoft.AspNetCore.Http;
using System.Text.RegularExpressions;

namespace Sehatak.Infrastructure.Storage;

/// <summary>بيرفع الملفات على Cloudinary وبيرجّع رابط https كامل.</summary>
public class CloudinaryUploadStore : IUploadStore
{
    private readonly Cloudinary _cloudinary;

    public CloudinaryUploadStore(string cloudName, string apiKey, string apiSecret)
    {
        _cloudinary = new Cloudinary(new Account(cloudName, apiKey, apiSecret));
        _cloudinary.Api.Secure = true;
    }

    public async Task<string> SaveAsync(IFormFile file, string folder, CancellationToken ct = default)
    {
        var ext = Path.GetExtension(file.FileName);
        var isImageOrPdf = file.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
                           || string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase);

        // للملفات من نوع raw لازم الامتداد يكون جزء من الـ public id
        var publicId = isImageOrPdf ? Guid.NewGuid().ToString() : Guid.NewGuid() + ext;

        await using var stream = file.OpenReadStream();
        var result = await _cloudinary.UploadAsync(new AutoUploadParams
        {
            File = new FileDescription(publicId, stream),
            Folder = $"sehatak/{folder}",
            PublicId = publicId,
            Overwrite = false
        }, ct);

        if (result.Error != null || result.SecureUrl == null)
            throw new InvalidOperationException($"Cloudinary upload failed: {result.Error?.Message ?? result.StatusCode.ToString()}");

        return result.SecureUrl.ToString();
    }

    public async Task DeleteAsync(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !url.Contains("res.cloudinary.com", StringComparison.OrdinalIgnoreCase))
            return;

        // https://res.cloudinary.com/{cloud}/{resource_type}/upload/v123/sehatak/folder/id.ext
        var m = Regex.Match(url, @"/(image|raw|video)/upload/(?:v\d+/)?(?<id>[^?]+)");
        if (!m.Success) return;

        var resourceType = m.Groups[1].Value switch
        {
            "raw" => ResourceType.Raw,
            "video" => ResourceType.Video,
            _ => ResourceType.Image
        };

        var publicId = Uri.UnescapeDataString(m.Groups["id"].Value);
        if (resourceType == ResourceType.Image)
            publicId = Path.ChangeExtension(publicId, null); // الصور: بدون امتداد

        await _cloudinary.DestroyAsync(new DeletionParams(publicId) { ResourceType = resourceType });
    }
}
