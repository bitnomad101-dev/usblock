# usblock en LXC (systemd + nginx + SSL opcional)

El contenedor LXC ejecuta:

- **systemd** con la unidad `usblock.service`, que gestiona Docker Compose.
- **Docker Compose** con PostgreSQL + `ghcr.io/bitnomad101-dev/usblock-server:<versión>`.
- **nginx** como proxy inverso en `127.0.0.1:8000`, con HTTP o HTTPS.

> Requisito: LXC **privilegiado** o con `security.nesting=true` para poder usar Docker dentro.

## 1. Crear el LXC (en el host Proxmox/LXD)

```bash
lxc launch ubuntu:22.04 usblock \
  -c security.privileged=true \
  -c security.nesting=true
lxc exec usblock -- bash
```

Dentro del contenedor:

```bash
apt-get update && apt-get install -y git
git clone https://github.com/bitnomad101-dev/usblock.git /opt/usblock-src
cd /opt/usblock-src
```

## 2. Instalar

HTTP simple:

```bash
USBLOCK_DOMAIN=usblock.local USBLOCK_SSL_MODE=none \
  bash deploy/lxc/install.sh
```

HTTPS con certificado autofirmado:

```bash
USBLOCK_DOMAIN=usblock.local USBLOCK_SSL_MODE=self \
  USBLOCK_ADMIN_PASS='CambiaEstaClave' USBLOCK_ENROLL_TOKEN='token-largo-y-secreto' \
  bash deploy/lxc/install.sh
```

HTTPS con certificado propio:

```bash
USBLOCK_DOMAIN=usblock.ejemplo.com USBLOCK_SSL_MODE=provided \
  USBLOCK_SSL_CERT=/etc/ssl/usblock/fullchain.pem \
  USBLOCK_SSL_KEY=/etc/ssl/usblock/privkey.pem \
  bash deploy/lxc/install.sh
```

Variables principales:

| Variable | Default | Descripción |
|---|---|---|
| `USBLOCK_DIR` | `/opt/usblock` | Destino de compose y `.env` |
| `USBLOCK_VERSION` | `latest` | Tag de la imagen del servidor en GHCR |
| `USBLOCK_DOMAIN` | `localhost` | `server_name` de nginx y CN del certificado |
| `USBLOCK_SSL_MODE` | `none` | `none`, `self` o `provided` |
| `USBLOCK_SSL_CERT` | `/etc/ssl/usblock/usblock.crt` | Certificado en modo `provided` |
| `USBLOCK_SSL_KEY` | `/etc/ssl/usblock/usblock.key` | Clave en modo `provided` |
| `USBLOCK_ADMIN_USER` | `admin` | Usuario del panel |
| `USBLOCK_ADMIN_PASS` | `admin123` | Contraseña del panel (cambiar) |
| `USBLOCK_ENROLL_TOKEN` | aleatorio | Token para enrolar agentes |

Si `/opt/usblock/.env` ya existe, el script **no lo sobrescribe**: ahí están las credenciales generadas la primera vez.

## 3. Operación

```bash
systemctl status usblock.service
systemctl restart usblock.service
docker compose --env-file /opt/usblock/.env -f /opt/usblock/docker-compose.yml logs -f server
nginx -t && systemctl reload nginx
```

El servidor solo escucha en `127.0.0.1:8000`; todo el acceso externo pasa por nginx.

## 4. Actualizar a otra versión

```bash
sed -i "s/^USBLOCK_VERSION=.*/USBLOCK_VERSION=0.2.0/" /opt/usblock/.env
systemctl restart usblock.service
docker compose --env-file /opt/usblock/.env -f /opt/usblock/docker-compose.yml pull server
```

## 5. Desinstalar el servicio (conservando datos)

```bash
systemctl disable --now usblock.service
rm -f /etc/systemd/system/usblock.service /etc/nginx/sites-enabled/usblock /etc/nginx/sites-available/usblock
systemctl daemon-reload
systemctl reload nginx
```

El volumen `usblock_pgdata` conserva la base de datos; elimínelo explícitamente solo si desea borrar todo.
