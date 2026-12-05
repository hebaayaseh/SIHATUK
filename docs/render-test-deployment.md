# SIHATUK Render test deployment

This branch adds deployment-only support for running the API on Render while reaching the existing SQL Server on the development laptop through Tailscale.

## Runtime path

Render API -> local GOST TCP forwarder -> Tailscale userspace SOCKS5 proxy -> laptop Tailscale IP:1433 -> SQL Server.

The API continues to connect to 127.0.0.1:1433 inside the container. No application business logic or EF migrations are changed by these deployment files.

## Render environment variables

Set these in the Render service dashboard. Never commit secret values to Git.

Required:
- `TS_AUTHKEY`: reusable, ephemeral Tailscale auth key. Keep it secret.
- `ConnectionStrings__SharedDb`: full SQL Server connection string for database `sihatuk_shared`.
- `ConnectionStrings__TenantDbTemplate`: SQL Server connection string template without a Database/Initial Catalog segment; the application appends `Database=sehatak_center_{centerId}`.

Recommended connection string shape (replace the password in Render only):
- Shared: `Server=127.0.0.1,1433;Database=sihatuk_shared;User ID=sihatuk_api;Password=<SQL_PASSWORD>;Encrypt=True;TrustServerCertificate=True;`
- Tenant template: `Server=127.0.0.1,1433;User ID=sihatuk_api;Password=<SQL_PASSWORD>;Encrypt=True;TrustServerCertificate=True;`

Other:
- `SQL_SERVER_TAILSCALE_IP`: laptop Tailscale IPv4 address. Defaults to `100.113.242.43`.
- `TS_HOSTNAME`: optional Tailscale device name. Defaults to `sihatuk-render`.
- `PORT`: supplied by Render; defaults to 10000.
- `ASPNETCORE_FORWARDEDHEADERS_ENABLED`: defaults to true for Render's TLS-terminating proxy.

The API also needs these configuration values supplied securely through Render environment variables:\n- `Jwt__SecretKey`: a strong random secret of at least 32 bytes. Use the same value for token creation and validation.\n- `Jwt__Issuer` and `Jwt__Audience`: stable values used consistently by token creation and validation.\n- `Email__Password`: the Gmail App Password used by the configured SMTP account, if email/OTP flows are being tested.\n- `SuperAdminSetup__SetupKey`: the setup key expected by the SuperAdmin registration flow, if that flow is being tested.\n- `Cors__AllowedOrigins__2`: add the exact deployed frontend origin if the frontend is hosted at a new URL. The existing appsettings already allows `http://localhost:3000` and `https://sehatak.ps`.\n\nFor temporary Swagger UI access on this test service, set `ASPNETCORE_ENVIRONMENT=Development` in Render. Remove it before treating the service as production. Firebase credentials are optional for startup in the current Program.cs; push notifications remain disabled if the credentials file is absent.

## Before deploying

1. Keep the laptop powered on, connected to the internet, and connected to Tailscale.
2. Confirm SQL Server TCP/IP listens on port 1433.
3. Confirm the laptop firewall allows TCP 1433 only on the Tailscale interface from the tailnet.
4. Confirm the Tailscale ACL/grants permit the Render node to reach the laptop on TCP 1433.
5. Add the required Render environment variables. Do not paste passwords or auth keys into GitHub.
6. Keep Render's health check path set to `/health`.

## Important limitations

- This is a test bridge to SQL Server on the laptop, not durable production database hosting. The API will lose database connectivity whenever the laptop, SQL Server, internet connection, or Tailscale node is offline.
- Render Free services can sleep when idle; the first request after sleeping can take time.
- The Render Tailscale node is configured with ephemeral state in the container filesystem. It may register as a new ephemeral node after restarts.
- Swagger is currently enabled by the API only when `ASPNETCORE_ENVIRONMENT=Development`. Set that only for the temporary test service if Swagger UI is required; do not use Development mode for a public production deployment.
- Creating a new center still requires the SQL login to have database-creation permission and the new database's EF migrations to succeed.

## Local verification

Build the image from the repository root:

```bash
docker build -t sihatuk-render-test .
```

A successful image build does not prove the Tailscale-to-SQL path works. Verify the Render logs show successful Tailscale authentication, peer reachability, GOST startup, and API startup before testing API endpoints.
