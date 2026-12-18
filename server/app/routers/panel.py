import os
from datetime import datetime, timezone, timedelta
from urllib.parse import quote
from fastapi import APIRouter, Depends, Request, Form
from fastapi.responses import HTMLResponse, RedirectResponse
from fastapi.templating import Jinja2Templates
from sqlalchemy.orm import Session
from ..db import get_db
from ..models import AdminUser, Agent, Device, Policy, AllowlistEntry, Event
from ..auth import (
    verify_password, hash_password, create_session, get_optional_admin,
    role_at_least, VALID_ROLES, SESSION_COOKIE
)

router = APIRouter()
TEMPLATES_DIR = os.path.join(os.path.dirname(os.path.dirname(__file__)), "templates")
templates = Jinja2Templates(directory=TEMPLATES_DIR)


def utcnow():
    return datetime.now(timezone.utc)


def online_cutoff():
    return utcnow() - timedelta(minutes=5)


def is_online(agent: Agent) -> bool:
    if not agent.last_seen:
        return False
    ls = agent.last_seen
    if ls.tzinfo is None:
        ls = ls.replace(tzinfo=timezone.utc)
    return ls >= online_cutoff()


def require_role(request: Request, db: Session, min_role: str = "viewer"):
    """Devuelve (usuario, None) o (None, respuesta de redirección)."""
    user = get_optional_admin(request, db)
    if not user:
        return None, RedirectResponse("/login", status_code=302)
    if not role_at_least(user, min_role):
        return None, RedirectResponse(
            "/?error=No+tienes+permisos+para+esta+acci%C3%B3n", status_code=302
        )
    return user, None


def active_admin_count(db: Session, exclude_id: int | None = None) -> int:
    q = db.query(AdminUser).filter(
        AdminUser.is_active == True,  # noqa: E712
        AdminUser.role == "admin",
    )
    if exclude_id is not None:
        q = q.filter(AdminUser.id != exclude_id)
    return q.count()


def render(request: Request, name: str, ctx: dict):
    ctx.setdefault("request", request)
    ctx.setdefault("now", utcnow())
    return templates.TemplateResponse(request, name, ctx)


def get_enroll_token():
    return os.getenv("USBLOCK_ENROLL_TOKEN", "change-this-enroll-token")


@router.get("/login", response_class=HTMLResponse)
def login_page(request: Request, db: Session = Depends(get_db)):
    if get_optional_admin(request, db):
        return RedirectResponse("/", status_code=302)
    return render(request, "login.html", {"error": None})


@router.post("/login")
def login(request: Request, username: str = Form(...), password: str = Form(...), db: Session = Depends(get_db)):
    user = db.query(AdminUser).filter(AdminUser.username == username, AdminUser.is_active == True).first()  # noqa: E712
    if not user or not verify_password(password, user.password_hash):
        return render(request, "login.html", {"error": "Usuario o contraseña incorrectos."})
    resp = RedirectResponse("/", status_code=302)
    resp.set_cookie(SESSION_COOKIE, create_session(user.username), httponly=True, samesite="lax")
    return resp


@router.get("/logout")
def logout():
    resp = RedirectResponse("/login", status_code=302)
    resp.delete_cookie(SESSION_COOKIE)
    return resp


def _base_ctx(request: Request, db: Session, active: str, title: str):
    admin = get_optional_admin(request, db)
    if not admin:
        return None, RedirectResponse("/login", status_code=302)
    return {
        "admin": admin,
        "active": active,
        "title": title,
        "msg": request.query_params.get("msg"),
        "error": request.query_params.get("error"),
        "now_input": utcnow().strftime("%Y-%m-%dT%H:%M"),
        "can_manage": role_at_least(admin, "operator"),
        "is_admin": role_at_least(admin, "admin"),
    }, None


@router.get("/", response_class=HTMLResponse)
def dashboard(request: Request, db: Session = Depends(get_db)):
    ctx, redir = _base_ctx(request, db, "dashboard", "Dashboard")
    if redir:
        return redir
    agents = db.query(Agent).all()
    online = sum(1 for a in agents if is_online(a))
    devices = db.query(Device).all()
    # allowed global
    now = utcnow()
    allow_rows = db.query(AllowlistEntry).filter(AllowlistEntry.active == True, AllowlistEntry.agent_id == None).all()  # noqa: E712,E711
    allowed_global_ids = set()
    for r in allow_rows:
        if _is_expired(r, now):
            continue
        allowed_global_ids.add(r.device_id)
    since = now - timedelta(hours=24)
    events_24h = db.query(Event).filter(Event.created_at >= since).count()
    blocked_24h = db.query(Event).filter(Event.created_at >= since, Event.event_type == "blocked").count()
    default_policy = db.query(Policy).filter(Policy.is_default == True).first()  # noqa: E712

    recent_events = db.query(Event).order_by(Event.id.desc()).limit(10).all()
    recent_agents = db.query(Agent).order_by(Agent.last_seen.desc().nullslast(), Agent.id.desc()).limit(8).all()
    for a in recent_agents:
        a.is_online = is_online(a)

    ctx.update({
        "stats": {
            "agents": len(agents),
            "agents_online": online,
            "devices": len(devices),
            "devices_allowed": len(allowed_global_ids),
            "events_24h": events_24h,
            "blocked_24h": blocked_24h,
            "default_policy": f"{default_policy.name} ({default_policy.mode})" if default_policy else "Ninguna",
        },
        "recent_events": recent_events,
        "recent_agents": recent_agents,
    })
    return render(request, "dashboard.html", ctx)


@router.get("/agents", response_class=HTMLResponse)
def agents_page(request: Request, db: Session = Depends(get_db)):
    ctx, redir = _base_ctx(request, db, "agents", "Equipos")
    if redir:
        return redir
    agents = db.query(Agent).order_by(Agent.hostname.asc()).all()
    for a in agents:
        a.is_online = is_online(a)
    policies = db.query(Policy).order_by(Policy.name.asc()).all()
    ctx.update({"agents": agents, "policies": policies, "enroll_token": get_enroll_token()})
    return render(request, "agents.html", ctx)


@router.post("/agents/{agent_id}/policy")
def agent_set_policy(agent_id: int, request: Request, policy_id: str = Form(""), db: Session = Depends(get_db)):
    admin, denied = require_role(request, db, "operator")
    if denied:
        return denied
    agent = db.query(Agent).filter(Agent.id == agent_id).first()
    if agent:
        agent.policy_id = int(policy_id) if policy_id else None
        db.commit()
    return RedirectResponse("/agents?msg=Pol%C3%ADtica+actualizada", status_code=302)


@router.post("/agents/{agent_id}/toggle")
def agent_toggle(agent_id: int, request: Request, db: Session = Depends(get_db)):
    admin, denied = require_role(request, db, "operator")
    if denied:
        return denied
    agent = db.query(Agent).filter(Agent.id == agent_id).first()
    if agent:
        agent.is_active = not agent.is_active
        db.commit()
    return RedirectResponse("/agents?msg=Estado+actualizado", status_code=302)


def _is_expired(entry, now):
    if not entry.expires_at:
        return False
    exp = entry.expires_at
    if exp.tzinfo is None:
        exp = exp.replace(tzinfo=timezone.utc)
    return exp < now


@router.get("/devices", response_class=HTMLResponse)
def devices_page(request: Request, db: Session = Depends(get_db)):
    ctx, redir = _base_ctx(request, db, "devices", "Dispositivos")
    if redir:
        return redir
    devices = db.query(Device).order_by(Device.last_seen.desc()).all()
    allowlist = db.query(AllowlistEntry).filter(AllowlistEntry.active == True).order_by(AllowlistEntry.id.desc()).all()  # noqa: E712
    now = utcnow()
    # annotate
    global_allowed = set()
    any_allowed = set()
    for e in allowlist:
        e.is_expired = _is_expired(e, now)
        if e.is_expired:
            continue
        any_allowed.add(e.device_id)
        if e.agent_id is None:
            global_allowed.add(e.device_id)
    for d in devices:
        d.allowed_global = d.id in global_allowed
        d.allowed_any = d.id in any_allowed
    ctx.update({"devices": devices, "allowlist": allowlist})
    return render(request, "devices.html", ctx)


def parse_expiry(expires_at_raw: str, expires_hours_raw: str):
    """Devuelve (datetime|None, error_msg). La fecha explícita prevalece sobre las horas."""
    now = utcnow()
    if expires_at_raw and expires_at_raw.strip():
        raw = expires_at_raw.strip().replace("Z", "+00:00")
        try:
            parsed = datetime.fromisoformat(raw)
        except ValueError:
            return None, "Fecha de expiración inválida"
        if parsed.tzinfo is None:
            parsed = parsed.replace(tzinfo=timezone.utc)
        else:
            parsed = parsed.astimezone(timezone.utc)
        if parsed <= now:
            return None, "La fecha de expiración debe ser futura"
        return parsed, None
    if expires_hours_raw and expires_hours_raw.strip():
        try:
            hours = float(expires_hours_raw)
            if hours <= 0:
                raise ValueError("hours must be positive")
            return now + timedelta(hours=hours), None
        except ValueError:
            return None, "Horas de expiración inválidas"
    return None, None


@router.post("/devices/{device_id}/allow")
def device_allow(
    device_id: int,
    request: Request,
    scope: str = Form("global"),
    notes: str = Form(""),
    expires_hours: str = Form(""),
    expires_at: str = Form(""),
    db: Session = Depends(get_db),
):
    admin, denied = require_role(request, db, "operator")
    if denied:
        return denied
    device = db.query(Device).filter(Device.id == device_id).first()
    if not device:
        return RedirectResponse("/devices?error=Dispositivo+no+encontrado", status_code=302)

    expiry, error = parse_expiry(expires_at, expires_hours)
    if error:
        return RedirectResponse(f"/devices?error={quote(error)}", status_code=302)

    # global only for MVP
    existing = db.query(AllowlistEntry).filter(
        AllowlistEntry.device_id == device_id, AllowlistEntry.agent_id == None, AllowlistEntry.active == True  # noqa: E711,E712
    ).first()
    if existing:
        existing.notes = notes or existing.notes
        existing.approved_by = admin.username
        existing.expires_at = expiry
        existing.active = True
    else:
        entry = AllowlistEntry(
            device_id=device_id,
            agent_id=None,
            approved_by=admin.username,
            notes=notes,
            expires_at=expiry,
            active=True,
        )
        db.add(entry)
    db.commit()
    return RedirectResponse("/devices?msg=Dispositivo+autorizado", status_code=302)


@router.post("/devices/create")
def device_create(
    request: Request,
    device_key: str = Form(...),
    vid: str = Form(""),
    pid: str = Form(""),
    serial: str = Form(""),
    vendor: str = Form(""),
    model: str = Form(""),
    description: str = Form(""),
    device_class: str = Form("USBStorage"),
    has_serial: str = Form(""),
    db: Session = Depends(get_db),
):
    admin, denied = require_role(request, db, "operator")
    if denied:
        return denied
    key = device_key.strip().upper()
    if not key:
        return RedirectResponse("/devices?error=" + quote("La clave de dispositivo es obligatoria"), status_code=302)
    if db.query(Device).filter(Device.device_key == key).first():
        return RedirectResponse("/devices?error=" + quote("Ya existe un dispositivo con esa clave"), status_code=302)

    now = utcnow()
    dev = Device(
        device_key=key,
        vid=vid.strip().upper(),
        pid=pid.strip().upper(),
        serial=serial.strip(),
        vendor=vendor.strip(),
        model=model.strip(),
        description=description.strip() or f"Dispositivo manual {key}",
        device_class=device_class.strip() or "USBStorage",
        has_serial=has_serial == "1" and bool(serial.strip()),
        first_seen=now,
        last_seen=now,
    )
    db.add(dev)
    db.flush()
    db.add(Event(
        agent_id=None,
        device_id=dev.id,
        event_type="device_added_manual",
        hostname="manual",
        windows_user=admin.username,
        details={"device_key": key, "source": "panel"},
    ))
    db.commit()
    return RedirectResponse("/devices?msg=Dispositivo+a%C3%B1adido", status_code=302)


@router.post("/devices/{device_id}/delete")
def device_delete(device_id: int, request: Request, db: Session = Depends(get_db)):
    admin, denied = require_role(request, db, "operator")
    if denied:
        return denied
    device = db.query(Device).filter(Device.id == device_id).first()
    if not device:
        return RedirectResponse("/devices?error=Dispositivo+no+encontrado", status_code=302)

    db.query(AllowlistEntry).filter(AllowlistEntry.device_id == device_id).delete(synchronize_session=False)
    db.query(Event).filter(Event.device_id == device_id).update({Event.device_id: None}, synchronize_session=False)
    db.add(Event(
        agent_id=None,
        device_id=None,
        event_type="device_deleted_manual",
        hostname="manual",
        windows_user=admin.username,
        details={"device_key": device.device_key},
    ))
    db.delete(device)
    db.commit()
    return RedirectResponse("/devices?msg=Dispositivo+eliminado", status_code=302)


@router.post("/devices/{device_id}/revoke")
def device_revoke(device_id: int, request: Request, scope: str = Form("global"), db: Session = Depends(get_db)):
    admin, denied = require_role(request, db, "operator")
    if denied:
        return denied
    rows = db.query(AllowlistEntry).filter(
        AllowlistEntry.device_id == device_id, AllowlistEntry.agent_id == None, AllowlistEntry.active == True  # noqa: E711,E712
    ).all()
    for r in rows:
        r.active = False
    db.commit()
    return RedirectResponse("/devices?msg=Autorizaci%C3%B3n+revocada", status_code=302)


@router.post("/allowlist/{entry_id}/revoke")
def allowlist_revoke(entry_id: int, request: Request, db: Session = Depends(get_db)):
    admin, denied = require_role(request, db, "operator")
    if denied:
        return denied
    row = db.query(AllowlistEntry).filter(AllowlistEntry.id == entry_id).first()
    if row:
        row.active = False
        db.commit()
    return RedirectResponse("/devices?msg=Autorizaci%C3%B3n+revocada", status_code=302)


@router.post("/allowlist/{entry_id}/expiry")
def allowlist_set_expiry(
    entry_id: int,
    request: Request,
    expires_at: str = Form(""),
    expires_hours: str = Form(""),
    db: Session = Depends(get_db),
):
    admin, denied = require_role(request, db, "operator")
    if denied:
        return denied
    row = db.query(AllowlistEntry).filter(AllowlistEntry.id == entry_id).first()
    if not row:
        return RedirectResponse("/devices?error=Autorizaci%C3%B3n+no+encontrada", status_code=302)
    expiry, error = parse_expiry(expires_at, expires_hours)
    if error:
        return RedirectResponse(f"/devices?error={quote(error)}", status_code=302)
    row.expires_at = expiry
    row.approved_by = admin.username
    db.commit()
    return RedirectResponse("/devices?msg=Expiraci%C3%B3n+actualizada", status_code=302)


@router.get("/policies", response_class=HTMLResponse)
def policies_page(request: Request, db: Session = Depends(get_db)):
    ctx, redir = _base_ctx(request, db, "policies", "Políticas")
    if redir:
        return redir
    policies = db.query(Policy).order_by(Policy.is_default.desc(), Policy.name.asc()).all()
    ctx.update({"policies": policies})
    return render(request, "policies.html", ctx)


@router.post("/policies/create")
def policy_create(
    request: Request,
    name: str = Form(...),
    mode: str = Form(...),
    description: str = Form(""),
    is_default: str = Form(""),
    db: Session = Depends(get_db),
):
    admin, denied = require_role(request, db, "operator")
    if denied:
        return denied
    if mode not in {"block", "read_only", "allow_all", "allow_whitelist"}:
        return RedirectResponse("/policies?error=Modo+inv%C3%A1lido", status_code=302)
    existing = db.query(Policy).filter(Policy.name == name).first()
    if existing:
        return RedirectResponse("/policies?error=Ya+existe+una+pol%C3%ADtica+con+ese+nombre", status_code=302)
    make_default = is_default == "1"
    if make_default:
        db.query(Policy).update({Policy.is_default: False})
    p = Policy(name=name, mode=mode, description=description, is_default=make_default)
    db.add(p)
    db.commit()
    return RedirectResponse("/policies?msg=Pol%C3%ADtica+creada", status_code=302)


@router.post("/policies/{policy_id}/default")
def policy_set_default(policy_id: int, request: Request, db: Session = Depends(get_db)):
    admin, denied = require_role(request, db, "operator")
    if denied:
        return denied
    p = db.query(Policy).filter(Policy.id == policy_id).first()
    if p:
        db.query(Policy).update({Policy.is_default: False})
        p.is_default = True
        db.commit()
    return RedirectResponse("/policies?msg=Pol%C3%ADtica+por+defecto+actualizada", status_code=302)


@router.get("/events", response_class=HTMLResponse)
def events_page(request: Request, event_type: str = "", db: Session = Depends(get_db)):
    ctx, redir = _base_ctx(request, db, "events", "Eventos")
    if redir:
        return redir
    q = db.query(Event).order_by(Event.id.desc())
    if event_type:
        q = q.filter(Event.event_type == event_type)
    events = q.limit(300).all()
    ctx.update({"events": events, "event_type": event_type})
    return render(request, "events.html", ctx)


# ---------------------------------------------------------------------------
# Usuarios y roles
# ---------------------------------------------------------------------------

@router.get("/users", response_class=HTMLResponse)
def users_page(request: Request, db: Session = Depends(get_db)):
    ctx, redir = _base_ctx(request, db, "users", "Usuarios y roles")
    if redir:
        return redir
    if not ctx["is_admin"]:
        ctx["title"] = "Mi cuenta"
    users = db.query(AdminUser).order_by(AdminUser.id.asc()).all() if ctx["is_admin"] else []
    ctx.update({
        "users": users,
        "roles": VALID_ROLES,
        "current_user_id": ctx["admin"].id,
    })
    return render(request, "users.html", ctx)


@router.post("/users/create")
def user_create(
    request: Request,
    username: str = Form(...),
    password: str = Form(...),
    role: str = Form("viewer"),
    is_active: str = Form(""),
    db: Session = Depends(get_db),
):
    current, denied = require_role(request, db, "admin")
    if denied:
        return denied
    name = username.strip()
    role = role.strip().lower()
    if not name:
        return RedirectResponse("/users?error=" + quote("El usuario es obligatorio"), status_code=302)
    if role not in VALID_ROLES:
        return RedirectResponse("/users?error=" + quote("Rol inválido"), status_code=302)
    if len(password) < 8:
        return RedirectResponse("/users?error=" + quote("La contraseña debe tener al menos 8 caracteres"), status_code=302)
    if db.query(AdminUser).filter(AdminUser.username == name).first():
        return RedirectResponse("/users?error=" + quote("Ya existe ese usuario"), status_code=302)

    db.add(AdminUser(
        username=name,
        password_hash=hash_password(password),
        role=role,
        is_active=is_active == "1",
        created_at=utcnow(),
    ))
    db.commit()
    return RedirectResponse("/users?msg=Usuario+creado", status_code=302)


@router.post("/users/{user_id}/role")
def user_set_role(
    user_id: int,
    request: Request,
    role: str = Form(...),
    db: Session = Depends(get_db),
):
    current, denied = require_role(request, db, "admin")
    if denied:
        return denied
    target = db.query(AdminUser).filter(AdminUser.id == user_id).first()
    role = role.strip().lower()
    if not target or role not in VALID_ROLES:
        return RedirectResponse("/users?error=" + quote("Usuario o rol inválido"), status_code=302)
    if target.id == current.id:
        return RedirectResponse("/users?error=" + quote("No puedes cambiar tu propio rol"), status_code=302)
    if role != "admin" and target.role == "admin" and active_admin_count(db, target.id) == 0:
        return RedirectResponse("/users?error=" + quote("No puedes quitar el último administrador activo"), status_code=302)
    target.role = role
    db.commit()
    return RedirectResponse("/users?msg=Rol+actualizado", status_code=302)


@router.post("/users/{user_id}/toggle")
def user_toggle(user_id: int, request: Request, db: Session = Depends(get_db)):
    current, denied = require_role(request, db, "admin")
    if denied:
        return denied
    target = db.query(AdminUser).filter(AdminUser.id == user_id).first()
    if not target:
        return RedirectResponse("/users?error=" + quote("Usuario no encontrado"), status_code=302)
    if target.id == current.id:
        return RedirectResponse("/users?error=" + quote("No puedes desactivar tu propia cuenta"), status_code=302)
    if target.is_active and target.role == "admin" and active_admin_count(db, target.id) == 0:
        return RedirectResponse("/users?error=" + quote("No puedes desactivar el último administrador activo"), status_code=302)
    target.is_active = not target.is_active
    db.commit()
    return RedirectResponse("/users?msg=Estado+actualizado", status_code=302)


@router.post("/users/{user_id}/delete")
def user_delete(user_id: int, request: Request, db: Session = Depends(get_db)):
    current, denied = require_role(request, db, "admin")
    if denied:
        return denied
    target = db.query(AdminUser).filter(AdminUser.id == user_id).first()
    if not target:
        return RedirectResponse("/users?error=" + quote("Usuario no encontrado"), status_code=302)
    if target.id == current.id:
        return RedirectResponse("/users?error=" + quote("No puedes eliminar tu propia cuenta"), status_code=302)
    if target.is_active and target.role == "admin" and active_admin_count(db, target.id) == 0:
        return RedirectResponse("/users?error=" + quote("No puedes eliminar el último administrador activo"), status_code=302)
    db.delete(target)
    db.commit()
    return RedirectResponse("/users?msg=Usuario+eliminado", status_code=302)


@router.post("/users/{user_id}/reset-password")
def user_reset_password(
    user_id: int,
    request: Request,
    new_password: str = Form(...),
    db: Session = Depends(get_db),
):
    current, denied = require_role(request, db, "admin")
    if denied:
        return denied
    target = db.query(AdminUser).filter(AdminUser.id == user_id).first()
    if not target:
        return RedirectResponse("/users?error=" + quote("Usuario no encontrado"), status_code=302)
    if target.id == current.id:
        return RedirectResponse("/users?error=" + quote("Usa 'Mi cuenta' para cambiar tu contraseña"), status_code=302)
    if len(new_password) < 8:
        return RedirectResponse("/users?error=" + quote("La contraseña debe tener al menos 8 caracteres"), status_code=302)
    target.password_hash = hash_password(new_password)
    db.commit()
    return RedirectResponse("/users?msg=Contrase%C3%B1a+actualizada", status_code=302)


@router.post("/users/me/password")
def change_my_password(
    request: Request,
    current_password: str = Form(...),
    new_password: str = Form(...),
    db: Session = Depends(get_db),
):
    user, denied = require_role(request, db, "viewer")
    if denied:
        return denied
    if not verify_password(current_password, user.password_hash):
        return RedirectResponse("/users?error=" + quote("Contraseña actual incorrecta"), status_code=302)
    if len(new_password) < 8:
        return RedirectResponse("/users?error=" + quote("La contraseña debe tener al menos 8 caracteres"), status_code=302)
    user.password_hash = hash_password(new_password)
    db.commit()
    return RedirectResponse("/?msg=Contrase%C3%B1a+actualizada", status_code=302)
