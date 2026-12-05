#!/bin/sh
set -eu

: "${TS_AUTHKEY:?Set TS_AUTHKEY in Render environment variables.}"
SQL_SERVER_TAILSCALE_IP="${SQL_SERVER_TAILSCALE_IP:-100.113.242.43}"
TS_HOSTNAME="${TS_HOSTNAME:-sihatuk-render}"
PORT="${PORT:-10000}"

mkdir -p /var/run/tailscale /tmp/tailscale

echo "[startup] Starting Tailscale userspace networking..."
tailscaled \
  --tun=userspace-networking \
  --socks5-server=127.0.0.1:1055 \
  --state=/tmp/tailscale/tailscaled.state \
  --socket=/var/run/tailscale/tailscaled.sock \
  >/tmp/tailscaled.log 2>&1 &

TAILSCALED_PID=$!

i=0
until [ -S /var/run/tailscale/tailscaled.sock ]; do
  i=$((i + 1))
  if [ "$i" -ge 30 ] || ! kill -0 "$TAILSCALED_PID" 2>/dev/null; then
    echo "[startup] Tailscale daemon did not start. Log follows:"
    cat /tmp/tailscaled.log
    exit 1
  fi
  sleep 1
done

echo "[startup] Authenticating this Render instance to Tailscale..."
tailscale --socket=/var/run/tailscale/tailscaled.sock up \
  --auth-key="$TS_AUTHKEY" \
  --hostname="$TS_HOSTNAME" \
  --accept-dns=false

echo "[startup] Checking reachability of SQL Server Tailscale node..."
if ! tailscale --socket=/var/run/tailscale/tailscaled.sock ping --until-direct=false --c=1 --timeout=20s "$SQL_SERVER_TAILSCALE_IP"; then
  echo "[startup] Cannot reach the SQL Server device through Tailscale."
  echo "[startup] Check that the laptop is online and the tailnet ACL allows TCP 1433."
  cat /tmp/tailscaled.log
  exit 1
fi

echo "[startup] Starting local SQL Server TCP forwarder..."
gost \
  -L "tcp://127.0.0.1:1433/$SQL_SERVER_TAILSCALE_IP:1433" \
  -F "socks5://127.0.0.1:1055" \
  >/tmp/gost.log 2>&1 &

GOST_PID=$!

i=0
until nc -z 127.0.0.1 1433; do
  i=$((i + 1))
  if [ "$i" -ge 20 ] || ! kill -0 "$GOST_PID" 2>/dev/null; then
    echo "[startup] GOST TCP forwarder did not start. Log follows:"
    cat /tmp/gost.log
    exit 1
  fi
  sleep 1
done

export ASPNETCORE_URLS="http://0.0.0.0:$PORT"
export ASPNETCORE_FORWARDEDHEADERS_ENABLED="${ASPNETCORE_FORWARDEDHEADERS_ENABLED:-true}"

echo "[startup] Starting SIHATUK API on port $PORT..."
exec dotnet Sehatak.API.dll
