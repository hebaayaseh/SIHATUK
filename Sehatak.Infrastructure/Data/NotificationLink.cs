namespace Sehatak.Infrastructure.Data
{
    /// <summary>
    /// يبني قيمة EventDate للإشعارات (تاريخ ووقت الموعد بتوقيت المركز).
    /// </summary>
    public static class NotificationLink
    {
        public static DateTime At(DateOnly date, TimeOnly? time = null)
            => date.ToDateTime(time ?? TimeOnly.MinValue);
    }
}
