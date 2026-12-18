# usblock Agent (Windows)

Agente de Windows para **usblock**. Se ejecuta como servicio, detecta dispositivos USB de almacenamiento, reporta eventos al servidor y aplica la política recibida.

## Requisitos

- Windows 10/11 (Pro/Enterprise recomendado)
- .NET 8 SDK (para compilar) o runtime (para ejecutar)
- Permisos de Administrador (necesario para aplicar políticas en el registro)

## Configuración

Editar `UsblockAgent/appsettings.json`:

```json
{
  "Usblock": {
    "ServerUrl": "http://TU-SERVIDOR:8000",
    "EnrollToken": "change-this-enroll-token",
    "HeartbeatSeconds": 60,
    "DataDir": "C:\\ProgramData\\UsblockAgent"
  }
}
```

También se puede configurar por variables de entorno:

- `USBLOCK_SERVER_URL`
- `USBLOCK_ENROLL_TOKEN`
- `USBLOCK_HEARTBEAT_SECONDS`
- `USBLOCK_DATA_DIR`

## Compilar (en Windows)

```powershell
# x64
dotnet publish agent\UsblockAgent\UsblockAgent.csproj -c Release -r win-x64 --self-contained true -o .\publish\win-x64
Copy-Item .\publish\win-x64\UsblockAgent.exe .\publish\win-x64\UsblockAgentGuard.exe -Force

# x86 (32-bit)
dotnet publish agent\UsblockAgent\UsblockAgent.csproj -c Release -r win-x86 --self-contained true -o .\publish\win-x86
Copy-Item .\publish\win-x86\UsblockAgent.exe .\publish\win-x86\UsblockAgentGuard.exe -Force
```

## Instalador (MSI / Setup EXE) con wizard

El proyecto `agent/UsblockAgent.Installer` (WixSharp) genera:

- `UsblockAgent-x64.msi` / `UsblockAgent-x86.msi`: instaladores MSI (soportan UI y modo silencioso).
- `UsblockAgent-SetupWizard-x64.exe` / `UsblockAgent-SetupWizard-x86.exe`: wizard que solicita parámetros y ejecuta el MSI.

### Instalación con wizard

Ejecuta `UsblockAgent-SetupWizard-x64.exe` (o x86) y elige:

1. **Instalar o actualizar**: pide URL del servidor, token y heartbeat, y ejecuta el MSI.
2. **Desinstalar**: ejecuta el MSI en modo desinstalación (requiere el MSI en la misma carpeta).

El instalador registra los servicios de Windows **UsblockAgent** y **UsblockAgentGuard**, crea la tarea programada `UsblockAgentWatchdog` como SYSTEM y escribe `appsettings.json` con esos valores. También crea una entrada en **Inicio > Configuración > Aplicaciones > Usblock Agent** y un acceso en **Menú Inicio > Usblock Agent** para desinstalar.

Si un usuario con cuenta de administrador intenta detener `UsblockAgent`, el guard lo arranca de nuevo en menos de 5 segundos. Si también detiene el guard, la tarea SYSTEM lo restaura en menos de 1 minuto.

### Instalación silenciosa (MSI) por GPO/SCCM/Intune

```powershell
msiexec /i UsblockAgent-x64.msi /qn SERVER_URL="http://servidor:8000" ENROLL_TOKEN="TU_TOKEN" HEARTBEAT_SECONDS="60"

# 32-bit
msiexec /i UsblockAgent-x86.msi /qn SERVER_URL="http://servidor:8000" ENROLL_TOKEN="TU_TOKEN" HEARTBEAT_SECONDS="60"
```

Propiedades soportadas:

- `SERVER_URL` (default: `http://localhost:8000`)
- `ENROLL_TOKEN` (default: `change-this-enroll-token`)
- `HEARTBEAT_SECONDS` (default: `60`)

## Instalar como servicio (PowerShell como Administrador)

```powershell
# Copiar binarios a C:\Program Files\UsblockAgent
New-Item -ItemType Directory -Force -Path "C:\Program Files\UsblockAgent" | Out-Null
Copy-Item -Path ".\publish\*" -Destination "C:\Program Files\UsblockAgent" -Recurse -Force

# Crear servicio
sc.exe create UsblockAgent binPath= "C:\Program Files\UsblockAgent\UsblockAgent.exe" start= auto DisplayName= "Usblock Agent"
sc.exe description UsblockAgent "Agente de control de dispositivos USB para usblock"
sc.exe start UsblockAgent
```

## Desinstalar

Si se instaló con el MSI, desinstálelo desde:

- **Inicio > Configuración > Aplicaciones > Usblock Agent** (recomendado)
- **Menú Inicio > Usblock Agent > Desinstalar Usblock Agent**
- El wizard (`UsblockAgent-SetupWizard-*.exe`, opción **Desinstalar**, con el MSI en la misma carpeta)
- Línea de comandos:

```powershell
msiexec /x UsblockAgent-x64.msi
```

El MSI elimina la tarea `UsblockAgentWatchdog`, retira ambos servicios y restablece el acceso USB normal (ver sección siguiente).

Para una instalación manual sin MSI:

```powershell
schtasks /Delete /TN "UsblockAgentWatchdog" /F
sc.exe stop UsblockAgentGuard
sc.exe delete UsblockAgentGuard
sc.exe stop UsblockAgent
sc.exe delete UsblockAgent

# Restablecer acceso USB
reg add "HKLM\SYSTEM\CurrentControlSet\Services\USBSTOR" /v Start /t REG_DWORD /d 3 /f
reg delete "HKLM\SOFTWARE\Policies\Microsoft\Windows\RemovableStorageDevices\{53f5630d-b6bf-11d0-94f2-00a0c91efb8b}" /v Deny_Read /f
reg delete "HKLM\SOFTWARE\Policies\Microsoft\Windows\RemovableStorageDevices\{53f5630d-b6bf-11d0-94f2-00a0c91efb8b}" /v Deny_Write /f
reg delete "HKLM\SOFTWARE\Policies\Microsoft\Windows\RemovableStorageDevices\{53f5630d-b6bf-11d0-94f2-00a0c91efb8b}" /v Deny_Execute /f
reg delete "HKLM\SOFTWARE\Policies\Microsoft\Windows\DeviceInstall\Restrictions" /v DenyRemovableDevices /f
reg delete "HKLM\SOFTWARE\Policies\Microsoft\Windows\DeviceInstall\Restrictions" /v AllowDeviceIDs /f
reg delete "HKLM\SOFTWARE\Policies\Microsoft\Windows\DeviceInstall\Restrictions" /v DenyDeviceIDs /f
reg delete "HKLM\SOFTWARE\Policies\Microsoft\Windows\DeviceInstall\Restrictions" /v DenyDeviceIDsRetroactive /f
```

## Qué hace el agente

- Se enrola en el servidor con el `EnrollToken`.
- Envía heartbeat cada N segundos y recibe la política vigente + allowlist.
- Detecta dispositivos de almacenamiento USB conectados (WMI `Win32_DiskDrive`, `InterfaceType=USB`).
- Reporta eventos: `enroll`, `connected`, `blocked`, `disconnected`, `policy_applied`, `error`.
- Aplica la política localmente mediante registro de Windows:
  - `block`: deshabilita `USBSTOR`, deniega dispositivos removibles (DeviceInstall Restrictions) y aplica denegación de lectura/escritura/ejecución para almacenamiento removible.
  - `read_only`: habilita `USBSTOR` y aplica `Deny_Write` (lectura permitida, escritura bloqueada).
  - `allow_all`: habilita `USBSTOR` y elimina restricciones.
  - `allow_whitelist`: habilita `USBSTOR`, deniega dispositivos removibles por defecto y permite solo IDs autorizados (DeviceInstall Restrictions, con `DenyDeviceIDsRetroactive=1`). Si la allowlist está vacía, se comporta como `block`.

## Notas importantes

- El agente debe correr como **LocalSystem/Administrador** para modificar políticas de dispositivo.
- El guard y la tarea SYSTEM están pensados para que un administrador local no pueda dejar el servicio detenido de forma persistente; aun así, alguien con control total del equipo (ej. TrustedInstaller o arranque alternativo) podría eliminar los mecanismos. Monitoree también el estado "offline" desde el panel.
- Algunos dispositivos USB no exponen serial único; en esos casos la allowlist por VID/PID es menos precisa.
- El enforcement por registro es efectivo para el MVP; una versión futura puede usar un minifiltro/kernel driver para control más granular.
