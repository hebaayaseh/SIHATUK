FROM tailscale/tailscale:stable AS tailscale

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY Sehatak.Domain/Sehatak.Domain.csproj Sehatak.Domain/
COPY Sehatak.Application/Sehatak.Application.csproj Sehatak.Application/
COPY Sehatak.Infrastructure/Sehatak.Infrastructure.csproj Sehatak.Infrastructure/
COPY Sehatak.API/Sehatak.API.csproj Sehatak.API/

RUN dotnet restore Sehatak.API/Sehatak.API.csproj

COPY . .
RUN dotnet publish Sehatak.API/Sehatak.API.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app

RUN apt-get update \
    && apt-get install -y --no-install-recommends ca-certificates curl netcat-openbsd tar \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/publish .
COPY --from=tailscale /usr/local/bin/tailscale /usr/local/bin/tailscale
COPY --from=tailscale /usr/local/bin/tailscaled /usr/local/bin/tailscaled

# Install a pinned GOST release and verify its published SHA-256 checksum.
ARG GOST_VERSION=3.3.3
RUN curl -fsSL "https://github.com/go-gost/gost/releases/download/v${GOST_VERSION}/gost_${GOST_VERSION}_linux_amd64.tar.gz" -o /tmp/gost.tar.gz \
    && echo "f4c1255dc892a7014c0ad6e5f1c3573108f7bea4403f04f21873406ab58aa666  /tmp/gost.tar.gz" | sha256sum -c - \
    && mkdir -p /tmp/gost \
    && tar -xzf /tmp/gost.tar.gz -C /tmp/gost \
    && GOST_BIN="$(find /tmp/gost -type f -name gost -print -quit)" \
    && test -n "$GOST_BIN" \
    && install -m 0755 "$GOST_BIN" /usr/local/bin/gost \
    && rm -rf /tmp/gost /tmp/gost.tar.gz

COPY docker-entrypoint.sh /app/docker-entrypoint.sh
RUN chmod +x /app/docker-entrypoint.sh

ENV ASPNETCORE_HTTP_PORTS=10000
ENV ASPNETCORE_FORWARDEDHEADERS_ENABLED=true
EXPOSE 10000

ENTRYPOINT ["/app/docker-entrypoint.sh"]
