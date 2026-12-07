using Microsoft.AspNetCore.Http;

namespace Sehatak.Infrastructure.Storage;

/// <summary>مكان واحد لحفظ/حذف الملفات المرفوعة. الافتراضي: القرص المحلي (نفس السلوك القديم).</summary>
public interface IUploadStore
{
    /// <summary>بيحفظ الملف وبيرجّع الرابط/المسار اللي بينخزّن بالقاعدة.</summary>
    Task<string> SaveAsync(IFormFile file, string folder, CancellationToken ct = default);

    /// <summary>بيحذف الملف اللي مخزّن رابطه. ما بيرمي خطأ إذا مش موجود.</summary>
    Task DeleteAsync(string? url);
}

public static class UploadStorage
{
    private static IUploadStore _store = new LocalUploadStore();

    /// <summary>بتنادى مرة وحدة عند تشغيل التطبيق (Program.cs) لتبديل نوع التخزين.</summary>
    public static void Use(IUploadStore store) =>
        _store = store ?? throw new ArgumentNullException(nameof(store));

    public static Task<string> SaveAsync(IFormFile file, string folder, CancellationToken ct = default) =>
        _store.SaveAsync(file, folder, ct);

    public static Task DeleteAsync(string? url) => _store.DeleteAsync(url);
}
