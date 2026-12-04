using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using NSubstitute;
using Sehatak.Application.Interfaces.IPushNotification;
using Sehatak.Infrastructure.Data;
using Shouldly;

namespace Sehatak.UnitTests;

public class TenantDbContextAccessorTests
{
    private static TenantDbContextAccessor Make(HttpContext? ctx, string? template = "Server=db;Trusted_Connection=True;")
    {
        var http = Substitute.For<IHttpContextAccessor>();
        http.HttpContext.Returns(ctx);
        var cfg = new Dictionary<string, string?>();
        if (template != null) cfg["ConnectionStrings:TenantDbTemplate"] = template;
        return new TenantDbContextAccessor(new ConfigurationBuilder().AddInMemoryCollection(cfg).Build(), http, Substitute.For<IPushNotification>());
    }

    private static HttpContext WithClaims(params Claim[] claims) =>
        new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) };

    [Fact]
    public void Without_a_request_there_is_no_user()
    {
        var ex = Should.Throw<UnauthorizedAccessException>(() => Make(null).GetCurrentTenantDb());
        ex.Message.ShouldContain("not authenticated");
    }

    [Fact]
    public void A_token_without_a_center_is_refused()
    {
        var ex = Should.Throw<UnauthorizedAccessException>(() => Make(WithClaims(new Claim(ClaimTypes.NameIdentifier, "1"))).GetCurrentTenantDb());
        ex.Message.ShouldContain("CenterId");
    }

    [Fact]
    public void A_missing_connection_template_is_a_clear_error()
    {
        var ex = Should.Throw<Exception>(() => Make(WithClaims(new Claim("CenterId", "7")), template: null).GetCurrentTenantDb());
        ex.Message.ShouldContain("TenantDbTemplate");
    }

    [Fact]
    public void The_database_of_the_centers_in_the_token_is_used()
    {
        using var db = Make(WithClaims(new Claim("CenterId", "7"))).GetCurrentTenantDb();
        db.Database.GetConnectionString()!.ShouldContain("Database=sehatak_center_7");
    }
}
