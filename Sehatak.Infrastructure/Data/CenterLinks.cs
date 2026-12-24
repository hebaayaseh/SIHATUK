namespace Sehatak.Infrastructure.Data
{
    public static class CenterLinks
    {
        private static string BaseUrl =>
            (Environment.GetEnvironmentVariable("Frontend__BaseUrl") ?? "https://sihatuk-frontend.onrender.com")
            .TrimEnd('/');

        public static string StaffLogin(int centerId) => $"{BaseUrl}/c/{centerId}/staff/login";
    }
}