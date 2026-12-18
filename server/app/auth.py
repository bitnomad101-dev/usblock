import os
from fastapi import Request, HTTPException, Depends
from itsdangerous import URLSafeSerializer, BadSignature
from passlib.context import CryptContext
from sqlalchemy.orm import Session
from .db import get_db
from .models import AdminUser

pwd = CryptContext(schemes=["bcrypt"], deprecated="auto")
SECRET = os.getenv("USBLOCK_SECRET", "change-this-secret-in-production")
serializer = URLSafeSerializer(SECRET, salt="usblock-session")
SESSION_COOKIE = "usblock_session"

# Jerarquía de roles: viewer < operator < admin
ROLE_RANKS = {"viewer": 0, "operator": 1, "admin": 2}
VALID_ROLES = tuple(ROLE_RANKS.keys())


def role_at_least(user: AdminUser, role: str) -> bool:
    """Comprueba que el usuario tenga al menos el rol indicado."""
    current = ROLE_RANKS.get((user.role or "viewer").lower(), 0)
    return current >= ROLE_RANKS.get(role, 99)


def hash_password(password: str) -> str:
    return pwd.hash(password)


def verify_password(password: str, hashed: str) -> bool:
    return pwd.verify(password, hashed)


def create_session(username: str) -> str:
    return serializer.dumps({"u": username})


def read_session(token: str) -> str | None:
    try:
        data = serializer.loads(token)
        return data.get("u")
    except BadSignature:
        return None


def get_current_admin(request: Request, db: Session = Depends(get_db)) -> AdminUser:
    token = request.cookies.get(SESSION_COOKIE)
    if not token:
        raise HTTPException(status_code=401, detail="Not authenticated")
    username = read_session(token)
    if not username:
        raise HTTPException(status_code=401, detail="Invalid session")
    user = db.query(AdminUser).filter(AdminUser.username == username, AdminUser.is_active == True).first()  # noqa: E712
    if not user:
        raise HTTPException(status_code=401, detail="User not found")
    return user


def get_optional_admin(request: Request, db: Session) -> AdminUser | None:
    token = request.cookies.get(SESSION_COOKIE)
    if not token:
        return None
    username = read_session(token)
    if not username:
        return None
    return db.query(AdminUser).filter(AdminUser.username == username, AdminUser.is_active == True).first()  # noqa: E712
