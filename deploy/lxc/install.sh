#!/usr/bin/env bash
# Instala usblock dentro de un contenedor LXC Ubuntu con systemd.
# Uso: USBLOCK_DOMAIN=usblock.ejemplo.local USBLOCK_SSL_MODE=self bash deploy/lxc/install.sh
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
USBLOCK_DIR="${USBLOCK_DIR:-/opt/usblock}"
USBLOCK_VERSION="${USBLOCK_VERSION:-latest}"
USBLOCK_DOMAIN="${USBLOCK_DOMAIN:-localhost}"
USBLOCK_SSL_MODE="${USBLOCK_SSL_MODE:-none}" # none | self | provided
USBLOCK_SSL_CERT="${USBLOCK_SSL_CERT:-/etc/ssl/usblock/usblock.crt}"
USBLOCK_SSL_KEY="${USBLOCK_SSL_KEY:-/etc/ssl/usblock/usblock.key}"
USBLOCK_ADMIN_USER="${USBLOCK_ADMIN_USER:-admin}"
USBLOCK_ADMIN_PASS="${USBLOCK_ADMIN_PASS:-admin123}"

log() { echo "[usblock] $*"; }

if ! command -v systemctl >/dev/null 2>&1; then
  echo "ERROR: systemd no está disponible. Use un LXC Ubuntu con init/systemd." >&2
  exit 1
fi

log "Instalando paquetes (Docker, Compose, nginx, openssl)"
export DEBIAN_FRONTEND=noninteractive
apt-get update
apt-get install -y --no-install-recommends ca-certificates curl gnupg nginx openssl
install -m 0755 -d /etc/apt/keyrings
if [ ! -f /etc/apt/keyrings/docker.asc ]; then
  curl -fsSL https://download.docker.com/linux/ubuntu/gpg -o /etc/apt/keyrings/docker.asc
fi
chmod a+r /etc/apt/keyrings/docker.asc
. /etc/os-release
echo "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/docker.asc] https://download.docker.com/linux/ubuntu ${VERSION_CODENAME} stable" \
  > /etc/apt/sources.list.d/docker.list
apt-get update
apt-get install -y --no-install-recommends docker-ce docker-ce-cli containerd.io docker-compose-plugin
systemctl enable --now docker

log "Preparando $USBLOCK_DIR"
mkdir -p "$USBLOCK_DIR"
cp "$SCRIPT_DIR/docker-compose.lxc.yml" "$USBLOCK_DIR/docker-compose.yml"

ENV_FILE="$USBLOCK_DIR/.env"
if [ ! -f "$ENV_FILE" ]; then
  rand() { openssl rand -hex 32; }
  cat > "$ENV_FILE" <<EOF
USBLOCK_VERSION=${USBLOCK_VERSION}
POSTGRES_PASSWORD=${POSTGRES_PASSWORD:-$(rand)}
USBLOCK_SECRET=${USBLOCK_SECRET:-$(rand)}
USBLOCK_ADMIN_USER=${USBLOCK_ADMIN_USER}
USBLOCK_ADMIN_PASS=${USBLOCK_ADMIN_PASS}
USBLOCK_ENROLL_TOKEN=${USBLOCK_ENROLL_TOKEN:-$(rand)}
EOF
  chmod 600 "$ENV_FILE"
  log "Creado $ENV_FILE con credenciales aleatorias (guárdelo en lugar seguro)"
else
  log "Conservando $ENV_FILE existente"
fi

log "Instalando unidad systemd usblock.service"
sed "s|__USBLOCK_DIR__|$USBLOCK_DIR|g" "$SCRIPT_DIR/usblock.service" > /etc/systemd/system/usblock.service
systemctl daemon-reload
systemctl enable usblock.service

log "Configurando nginx (SSL_MODE=$USBLOCK_SSL_MODE)"
NGINX_AVAIL=/etc/nginx/sites-available/usblock
NGINX_ENABLED=/etc/nginx/sites-enabled/usblock
rm -f /etc/nginx/sites-enabled/default "$NGINX_ENABLED"

case "$USBLOCK_SSL_MODE" in
  none)
    sed "s|__DOMAIN__|$USBLOCK_DOMAIN|g" "$SCRIPT_DIR/nginx-http.conf.template" > "$NGINX_AVAIL"
    ;;
  self)
    mkdir -p "$(dirname "$USBLOCK_SSL_CERT")"
    if [ ! -f "$USBLOCK_SSL_CERT" ] || [ ! -f "$USBLOCK_SSL_KEY" ]; then
      openssl req -x509 -nodes -days 365 -newkey rsa:2048 \
        -subj "/CN=${USBLOCK_DOMAIN}" \
        -addext "subjectAltName=DNS:${USBLOCK_DOMAIN}" \
        -keyout "$USBLOCK_SSL_KEY" -out "$USBLOCK_SSL_CERT"
      chmod 600 "$USBLOCK_SSL_KEY"
    fi
    sed -e "s|__DOMAIN__|$USBLOCK_DOMAIN|g" \
        -e "s|__CERT__|$USBLOCK_SSL_CERT|g" \
        -e "s|__KEY__|$USBLOCK_SSL_KEY|g" \
        "$SCRIPT_DIR/nginx-https.conf.template" > "$NGINX_AVAIL"
    ;;
  provided)
    [ -f "$USBLOCK_SSL_CERT" ] || { echo "No existe USBLOCK_SSL_CERT=$USBLOCK_SSL_CERT" >&2; exit 1; }
    [ -f "$USBLOCK_SSL_KEY" ] || { echo "No existe USBLOCK_SSL_KEY=$USBLOCK_SSL_KEY" >&2; exit 1; }
    sed -e "s|__DOMAIN__|$USBLOCK_DOMAIN|g" \
        -e "s|__CERT__|$USBLOCK_SSL_CERT|g" \
        -e "s|__KEY__|$USBLOCK_SSL_KEY|g" \
        "$SCRIPT_DIR/nginx-https.conf.template" > "$NGINX_AVAIL"
    ;;
  *)
    echo "USBLOCK_SSL_MODE inválido: $USBLOCK_SSL_MODE (use none|self|provided)" >&2
    exit 1
    ;;
esac

ln -s "$NGINX_AVAIL" "$NGINX_ENABLED"
nginx -t
systemctl enable --now nginx
systemctl reload nginx

log "Arrancando usblock"
systemctl restart usblock.service

log "Instalación completada"
log "Servicio: systemctl status usblock.service"
log "Compose:  docker compose --env-file $ENV_FILE -f $USBLOCK_DIR/docker-compose.yml ps"
log "Panel:    $([ "$USBLOCK_SSL_MODE" = "none" ] && echo http || echo https)://$USBLOCK_DOMAIN"
log "Admin:    $USBLOCK_ADMIN_USER (contraseña en $ENV_FILE)"
