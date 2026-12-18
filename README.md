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
- [ ] Roles de admin (modelo listo, UI pendiente)
- [ ] Integración AD/LDAP
- [ ] Empaquetado MSI / despliegue GPO
- [ ] Notificaciones (correo/webhook)

## Seguridad (producción)

- Poner el servidor detrás de HTTPS (reverse proxy).
- Cambiar `USBLOCK_SECRET`, credenciales admin y `USBLOCK_ENROLL_TOKEN`.
- Restringir acceso al panel por red/VPN.
- Rotar tokens de agentes si se comprometen.
- Usar PostgreSQL para despliegues multiusuario.
