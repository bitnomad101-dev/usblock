# usblock

Sistema cliente-servidor para gestionar dispositivos USB (memorias y discos externos) en estaciones de trabajo Windows.

## Componentes

- `server/` - API + panel web de administración (FastAPI + SQLite).
- `agent/` - Agente Windows (servicio .NET 8) que aplica políticas y reporta eventos.

## Inicio rápido (servidor)

### Desarrollo (SQLite)

```bash
docker compose up --build
```

Panel: http://localhost:8000  
Usuario por defecto: `admin` / `admin123`

### Producción (PostgreSQL)

```bash
cp .env.example .env
# editar .env con credenciales reales
docker compose -f docker-compose.prod.yml up --build -d
```

### LXC con systemd, nginx y SSL opcional

Guía completa en [`deploy/lxc/README.md`](deploy/lxc/README.md). Resumen:

```bash
# En el host LXC (contenedor privilegiado/anidado)
lxc launch ubuntu:22.04 usblock -c security.privileged=true -c security.nesting=true
lxc exec usblock -- bash
apt-get update && apt-get install -y git
git clone https://github.com/bitnomad101-dev/usblock.git /opt/usblock-src
cd /opt/usblock-src

# HTTP
USBLOCK_DOMAIN=usblock.local USBLOCK_SSL_MODE=none bash deploy/lxc/install.sh

# HTTPS autofirmado
USBLOCK_DOMAIN=usblock.local USBLOCK_SSL_MODE=self bash deploy/lxc/install.sh

# HTTPS con certificado propio
USBLOCK_DOMAIN=usblock.ejemplo.com USBLOCK_SSL_MODE=provided \
  USBLOCK_SSL_CERT=/etc/ssl/usblock/fullchain.pem \
  USBLOCK_SSL_KEY=/etc/ssl/usblock/privkey.pem \
  bash deploy/lxc/install.sh
```

El script instala Docker + Compose, nginx, genera `/opt/usblock/.env`, crea `usblock.service` y arranca el stack. La imagen del servidor se toma de GHCR (`USBLOCK_VERSION`, por defecto `latest`) y solo escucha en `127.0.0.1:8000`.

### Variables de entorno (servidor)

- `USBLOCK_ADMIN_USER` (default: `admin`)
- `USBLOCK_ADMIN_PASS` (default: `admin123`)
- `USBLOCK_ENROLL_TOKEN` (token que usan los agentes para enrolarse)
- `USBLOCK_SECRET` (secreto de sesión web)
- `USBLOCK_DB_URL` (default: sqlite; en prod se configura a PostgreSQL)

> Cambiar todas las credenciales/tokens antes de usar en producción.

## Flujo básico

1. Levantar el servidor y entrar al panel.
2. Crear/ajustar la política por defecto (ej. `allow_whitelist` o `block`).
3. Configurar el agente en una PC Windows (`agent/UsblockAgent/appsettings.json`) con la URL del servidor y el `enroll_token`.
4. Instalar y arrancar el servicio del agente.
5. El equipo aparece en **Equipos** y los USB detectados en **Dispositivos**.
6. Autorizar dispositivos desde el panel (allowlist global).
7. Revisar auditoría en **Eventos**.

## Gestión manual y autorizaciones temporales

En **Dispositivos** se puede:

- **Añadir un dispositivo manualmente** con su clave estable (`USBSTOR\VID_xxxx&PID_yyyy\SERIAL`), VID/PID, serial y descripción. Queda en el inventario y puede autorizarse antes de que el agente lo detecte.
- **Eliminar un dispositivo** del inventario. Se limpian sus autorizaciones y sus eventos quedan sin referencia al dispositivo (se conserva la auditoría).
- **Autorizar por tiempo definido**: selector rápido (1 h, 4 h, 8 h, 24 h, 7 días, 30 días) o fecha/hora UTC exacta (`datetime-local`). La fecha/hora explícita prevalece sobre el selector.
- **Modificar la expiración** de una autorización existente desde la tabla *Autorizaciones (allowlist)*, o revocarla.

Las autorizaciones vencidas dejan de enviarse a los agentes automáticamente en el siguiente heartbeat (`GET/POST /api/agent/...`), sin necesidad de desactivar la fila manualmente.

## Usuarios y roles

El panel soporta varias cuentas con tres roles:

| Rol | Puede ver | Puede gestionar |
| --- | --- | --- |
| `viewer` | Dashboard, equipos, dispositivos, políticas y eventos | Solo cambiar su propia contraseña |
| `operator` | Todo lo anterior | Equipos, dispositivos, allowlist y políticas |
| `admin` | Todo lo anterior | También usuarios, roles y contraseñas |

En **Usuarios y roles** (solo visible para `admin`) se pueden crear cuentas, cambiar roles, activar/desactivar usuarios, restablecer contraseñas y eliminar cuentas. No se puede desactivar, degradar ni eliminar la última cuenta `admin` activa, ni gestionar la propia cuenta desde esas acciones. Todos los usuarios tienen **Mi cuenta** en la navegación para cambiar su contraseña. La sesión queda invalidada en cuanto la cuenta se desactiva o se elimina.

## Tema claro y oscuro

El panel detecta la preferencia del sistema la primera vez y guarda el cambio en `localStorage` (`usblock-theme`). El botón **Claro/Oscuro** de la barra superior (también disponible en el login) alterna entre ambos temas sin recargar la página.

## Modos de política

- `block`: bloquea almacenamiento USB.
- `read_only`: permite lectura, bloquea escritura.
- `allow_whitelist`: solo permite dispositivos autorizados.
- `allow_all`: permite todo (modo auditoría).

## Releases (CI)

Al publicar un release en GitHub (`.github/workflows/release.yml`):

- Se construye y publica la imagen Docker del servidor en GHCR: `ghcr.io/bitnomad101-dev/usblock-server:<tag>`.
- Se compila el agente Windows para **x64 y x86** (self-contained) y se adjunta al release:
  - `usblock-agent-win-x64.zip` / `usblock-agent-win-x86.zip` (portable)
  - `UsblockAgent-x64.msi` / `UsblockAgent-x86.msi` (instalador MSI, soporta parámetros)
  - `UsblockAgent-SetupWizard-x64.exe` / `UsblockAgent-SetupWizard-x86.exe` (wizard para instalar el MSI con parámetros)

Parámetros MSI para despliegue silencioso:

```powershell
msiexec /i UsblockAgent-x64.msi /qn SERVER_URL="http://servidor:8000" ENROLL_TOKEN="TU_TOKEN" HEARTBEAT_SECONDS="60"
```

También se puede ejecutar manualmente con `workflow_dispatch`.

## Estado del proyecto

MVP funcional inicial:
- [x] Enrolamiento de agentes
- [x] Heartbeat y entrega de política
- [x] Inventario de dispositivos USB detectados
- [x] Allowlist global desde panel
- [x] Excepciones temporales (expiración por horas en UI)
- [x] Registro de eventos
- [x] Aplicación de política en Windows (registro, modo estricto para allow_whitelist)
- [x] Despliegue con Docker Compose (dev SQLite / prod PostgreSQL)
- [x] Despliegue en LXC con systemd + nginx (HTTP/HTTPS opcional)
- [x] Dispositivos manuales (alta/baja desde el panel)
- [x] Autorizaciones temporales por horas o fecha/hora exacta
- [x] Protección del servicio del agente (guard + tarea SYSTEM)
- [x] Restablecimiento de acceso USB al desinstalar
- [x] Empaquetado MSI / wizard para Windows x64 y x86
- [x] Usuarios y roles (`viewer`, `operator`, `admin`) con permisos aplicados en el panel
- [x] Tema claro/oscuro con preferencia persistente
- [ ] Integración AD/LDAP
- [ ] Notificaciones (correo/webhook)

## Seguridad del agente y desinstalación

El MSI instala dos servicios:

- `UsblockAgent`: aplica políticas, reporta eventos y hace heartbeat.
- `UsblockAgentGuard`: vigila `UsblockAgent` cada 5 segundos y lo arranca si alguien lo detiene, incluso desde una cuenta con privilegios de administrador.

Además crea la tarea programada `UsblockAgentWatchdog`, ejecutada como **SYSTEM** cada minuto, que arranca ambos servicios si también se detuvo el guard. Para evitar un bucle durante la desinstalación, el MSI elimina la tarea y restablece el acceso USB antes de retirar los servicios.

Al desinstalar se restablece el funcionamiento normal de los dispositivos USB:

- `USBSTOR\Start` vuelve a `3` (manual/habilitado).
- Se eliminan `Deny_Read`, `Deny_Write` y `Deny_Execute` de la directiva de almacenamiento extraíble.
- Se eliminan `DenyRemovableDevices`, `AllowDeviceIDs`, `DenyDeviceIDs` y `DenyDeviceIDsRetroactive` (y sus claves de listas) de `DeviceInstall\Restrictions`.

## Seguridad (producción)

- Poner el servidor detrás de HTTPS (reverse proxy; ver modo LXC con `SSL_MODE=self|provided`).
- Cambiar `USBLOCK_SECRET`, credenciales admin y `USBLOCK_ENROLL_TOKEN`.
- Restringir acceso al panel por red/VPN.
- Rotar tokens de agentes si se comprometen.
- Usar PostgreSQL para despliegues multiusuario.
