using Microsoft.Extensions.Caching.Memory;

namespace Sehatak.Infrastructure.Security
{
    /// <summary>The key of the per-user "is this account still active" cache used by the JWT check, and a way to drop it at once.</summary>
    public static class AccountActiveCache
    {
        public static string Key(string? centerText, int userId) => $"account-active:{centerText ?? "sa"}:{userId}";

        public static void Evict(IMemoryCache? cache, int centerId, int userId) =>
            cache?.Remove(Key(centerId.ToString(), userId));
    }
}