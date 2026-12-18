from datetime import datetime, timezone
from typing import Optional
from fastapi import APIRouter, Depends, HTTPException, Request, Header
from pydantic import BaseModel
from sqlalchemy.orm import Session
from ..db import get_db
from ..models import Agent, Device, Event, Policy, AllowlistEntry

router = APIRouter(prefix="/api/agent", tags=["agent"])

ENROLL_TOKEN_DEFAULT = "change-this-enroll-token"


def get_enroll_token():
    import os
    return os.getenv("USBLOCK_ENROLL_TOKEN", ENROLL_TOKEN_DEFAULT)


def utcnow():
    return datetime.now(timezone.utc)


def get_agent_from_auth(authorization: Optional[str], db: Session) -> Agent:
    if not authorization or not authorization.lower().startswith("bearer "):
        raise HTTPException(status_code=401, detail="Missing agent token")
    token = authorization.split(" ", 1)[1].strip()
    agent = db.query(Agent).filter(Agent.token == token, Agent.is_active == True).first()  # noqa: E712
    if not agent:
        raise HTTPException(status_code=401, detail="Invalid agent token")
    return agent


def get_effective_policy(agent: Agent, db: Session) -> Policy:
    if agent.policy:
        return agent.policy
    default = db.query(Policy).filter(Policy.is_default == True).first()  # noqa: E712
    if default:
        return default
    # fallback safety: block
    p = Policy(name="__fallback_block__", mode="block", is_default=False)
    return p


def get_allowlist_for_agent(agent: Agent, db: Session) -> list[dict]:
    now = utcnow()
    rows = (
        db.query(AllowlistEntry)
        .filter(AllowlistEntry.active == True)  # noqa: E712
        .filter((AllowlistEntry.agent_id == None) | (AllowlistEntry.agent_id == agent.id))  # noqa: E711
        .all()
    )
    out = []
    for r in rows:
        if r.expires_at:
            exp = r.expires_at
            if exp.tzinfo is None:
                exp = exp.replace(tzinfo=timezone.utc)
            if exp < now:
                continue
        d = r.device
        out.append({
            "device_key": d.device_key,
            "vid": d.vid,
            "pid": d.pid,
            "serial": d.serial,
            "has_serial": d.has_serial,
            "expires_at": r.expires_at.isoformat() if r.expires_at else None,
            "scope": "global" if r.agent_id is None else "agent",
        })
    return out


def policy_payload(policy: Policy, db: Session, agent: Agent) -> dict:
    return {
        "id": policy.id if policy.id else 0,
        "name": policy.name,
        "mode": policy.mode,
        "allowlist": get_allowlist_for_agent(agent, db),
    }


class EnrollRequest(BaseModel):
    hostname: str
    os_version: str = ""
    agent_version: str = ""
    enroll_token: str


class HeartbeatRequest(BaseModel):
    hostname: str = ""
    os_version: str = ""
    agent_version: str = ""
    ip: str = ""
    is_active: bool = True


class DeviceIn(BaseModel):
    device_key: str
    vid: str = ""
    pid: str = ""
    serial: str = ""
    vendor: str = ""
    model: str = ""
    description: str = ""
    device_class: str = "USBStorage"
    has_serial: bool = True


class EventIn(BaseModel):
    event_type: str
    device: Optional[DeviceIn] = None
    windows_user: str = ""
    details: dict = {}


class EventsRequest(BaseModel):
    events: list[EventIn]


@router.post("/enroll")
def enroll(req: EnrollRequest, request: Request, db: Session = Depends(get_db)):
    if req.enroll_token != get_enroll_token():
        raise HTTPException(status_code=403, detail="Invalid enroll token")

    import secrets
    agent = db.query(Agent).filter(Agent.hostname == req.hostname).first()
    if agent:
        # Re-enroll: refresh token and update info
        agent.token = secrets.token_urlsafe(32)
        agent.os_version = req.os_version or agent.os_version
        agent.agent_version = req.agent_version or agent.agent_version
        agent.is_active = True
        agent.last_seen = utcnow()
        agent.last_ip = request.client.host if request.client else ""
    else:
        agent = Agent(
            hostname=req.hostname,
            os_version=req.os_version,
            agent_version=req.agent_version,
            last_seen=utcnow(),
            last_ip=request.client.host if request.client else "",
        )
        db.add(agent)
        db.flush()

    # record enroll event
    ev = Event(agent_id=agent.id, event_type="enroll", hostname=agent.hostname,
               details={"os_version": req.os_version, "agent_version": req.agent_version})
    db.add(ev)
    db.commit()
    db.refresh(agent)

    pol = get_effective_policy(agent, db)
    return {
        "agent_id": agent.id,
        "token": agent.token,
        "policy": policy_payload(pol, db, agent),
    }


@router.post("/heartbeat")
def heartbeat(req: HeartbeatRequest, request: Request, authorization: Optional[str] = Header(None), db: Session = Depends(get_db)):
    agent = get_agent_from_auth(authorization, db)
    agent.last_seen = utcnow()
    if req.hostname:
        agent.hostname = req.hostname
    if req.os_version:
        agent.os_version = req.os_version
    if req.agent_version:
        agent.agent_version = req.agent_version
    agent.last_ip = req.ip or (request.client.host if request.client else agent.last_ip)
    db.commit()
    pol = get_effective_policy(agent, db)
    return {"ok": True, "policy": policy_payload(pol, db, agent), "is_active": agent.is_active}


@router.get("/policy")
def get_policy(authorization: Optional[str] = Header(None), db: Session = Depends(get_db)):
    agent = get_agent_from_auth(authorization, db)
    agent.last_seen = utcnow()
    db.commit()
    pol = get_effective_policy(agent, db)
    return {"policy": policy_payload(pol, db, agent)}


def upsert_device(db: Session, d: DeviceIn) -> Device:
    dev = db.query(Device).filter(Device.device_key == d.device_key).first()
    now = utcnow()
    if dev:
        dev.last_seen = now
        dev.vendor = d.vendor or dev.vendor
        dev.model = d.model or dev.model
        dev.description = d.description or dev.description
        dev.serial = d.serial or dev.serial
        dev.vid = d.vid or dev.vid
        dev.pid = d.pid or dev.pid
        dev.has_serial = d.has_serial
    else:
        dev = Device(
            device_key=d.device_key, vid=d.vid, pid=d.pid, serial=d.serial,
            vendor=d.vendor, model=d.model, description=d.description,
            device_class=d.device_class, has_serial=d.has_serial,
            first_seen=now, last_seen=now,
        )
        db.add(dev)
        db.flush()
    return dev


@router.post("/events")
def report_events(req: EventsRequest, authorization: Optional[str] = Header(None), db: Session = Depends(get_db)):
    agent = get_agent_from_auth(authorization, db)
    agent.last_seen = utcnow()
    stored = 0
    for e in req.events:
        dev = None
        if e.device:
            dev = upsert_device(db, e.device)
        ev = Event(
            agent_id=agent.id,
            device_id=dev.id if dev else None,
            event_type=e.event_type,
            windows_user=e.windows_user,
            hostname=agent.hostname,
            details=e.details or {},
        )
        db.add(ev)
        stored += 1
    db.commit()
    return {"ok": True, "stored": stored}
