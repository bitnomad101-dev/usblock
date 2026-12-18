import os
from fastapi import FastAPI
from fastapi.staticfiles import StaticFiles
from .db import Base, engine, SessionLocal
from .models import AdminUser, Policy
from .auth import hash_password
from .routers import agents_api, panel

app = FastAPI(title="usblock", version="0.3.0")

# Static files
static_dir = os.path.join(os.path.dirname(__file__), "static")
app.mount("/static", StaticFiles(directory=static_dir), name="static")

app.include_router(agents_api.router)
app.include_router(panel.router)


def bootstrap():
    Base.metadata.create_all(bind=engine)
    db = SessionLocal()
    try:
        # default admin
        admin_user = os.getenv("USBLOCK_ADMIN_USER", "admin")
        admin_pass = os.getenv("USBLOCK_ADMIN_PASS", "admin123")
        if not db.query(AdminUser).filter(AdminUser.username == admin_user).first():
            db.add(AdminUser(username=admin_user, password_hash=hash_password(admin_pass), role="admin"))
            db.commit()
            print(f"[usblock] Admin creado: {admin_user} / {admin_pass} (cámbialo en producción)")

        # default policy
        if not db.query(Policy).filter(Policy.is_default == True).first():  # noqa: E712
            if not db.query(Policy).first():
                db.add(Policy(
                    name="Bloqueo total USB",
                    description="Bloquea almacenamiento USB en todos los equipos sin política específica.",
                    mode="block",
                    is_default=True,
                ))
                db.commit()
                print("[usblock] Política por defecto creada: Bloqueo total USB")
    finally:
        db.close()


@app.on_event("startup")
def on_startup():
    bootstrap()


@app.get("/health")
def health():
    return {"status": "ok"}
