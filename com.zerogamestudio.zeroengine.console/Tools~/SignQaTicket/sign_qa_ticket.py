#!/usr/bin/env python3
"""ZeroEngine Console offline Ed25519 keygen and Signed QA Ticket issuer/verifier (RFC 8032).

Zero third-party dependencies (pure Python stdlib).
Canonical token format: ZGSQA1.<base64url(json)>.<base64url(ed25519_sig)>
Legacy compatibility prefix: --prefix POBQA1

Private keys MUST stay strictly outside any SCM repository
(default: %LOCALAPPDATA%\\ZGSSecrets\\POB\\qa-ticket-ed25519.key or --key).
"""

from __future__ import annotations

import argparse
import base64
import hashlib
import json
import os
import secrets
import sys
import time
from pathlib import Path
from typing import Iterable, Tuple

# RFC 8032 Ed25519 curve parameters
_P = (1 << 255) - 19
_L = (1 << 252) + 27742317777372353535851937790883648493
_D = (-121665 * pow(121666, _P - 2, _P)) % _P
_I = pow(2, (_P - 1) // 4, _P)

_BY = (4 * pow(5, _P - 2, _P)) % _P
_BX_SQ = ((_BY * _BY - 1) * pow(_D * _BY * _BY + 1, _P - 2, _P)) % _P
_BX = pow(_BX_SQ, (_P + 3) // 8, _P)
if (_BX * _BX - _BX_SQ) % _P != 0:
    _BX = (_BX * _I) % _P
if _BX & 1:
    _BX = _P - _BX
_B = (_BX, _BY, 1, (_BX * _BY) % _P)
_NEUTRAL = (0, 1, 1, 0)

CANONICAL_PREFIX = "ZGSQA1"
SUPPORTED_PREFIXES = ("ZGSQA1", "POBQA1")
WILDCARD_APP = "*"
DEFAULT_KID = "pob-qa-2026q4"
MAX_TTL_HOURS = 30 * 24
BUILTIN_SCOPES = ("console.readonly", "console.gameplay", "runner.automation")


def _point_add(p1: Tuple[int, int, int, int], p2: Tuple[int, int, int, int]) -> Tuple[int, int, int, int]:
    x1, y1, z1, t1 = p1
    x2, y2, z2, t2 = p2
    a = ((y1 - x1) * (y2 - x2)) % _P
    b = ((y1 + x1) * (y2 + x2)) % _P
    c = (t1 * 2 * _D * t2) % _P
    d = (2 * z1 * z2) % _P
    e = (b - a) % _P
    f = (d - c) % _P
    g = (d + c) % _P
    h = (b + a) % _P
    return ((e * f) % _P, (g * h) % _P, (f * g) % _P, (e * h) % _P)


def _scalar_mult(s: int, p: Tuple[int, int, int, int]) -> Tuple[int, int, int, int]:
    r = _NEUTRAL
    q = p
    k = s
    while k > 0:
        if k & 1:
            r = _point_add(r, q)
        q = _point_add(q, q)
        k >>= 1
    return r


def _point_encode(p: Tuple[int, int, int, int]) -> bytes:
    x, y, z, _ = p
    zi = pow(z, _P - 2, _P)
    ax = (x * zi) % _P
    ay = (y * zi) % _P
    out = bytearray(ay.to_bytes(32, "little"))
    if ax & 1:
        out[31] |= 0x80
    return bytes(out)


def _point_decode(enc: bytes) -> Tuple[int, int, int, int]:
    if len(enc) != 32:
        raise ValueError("Encoded point must be 32 bytes.")
    sign = (enc[31] >> 7) & 1
    buf = bytearray(enc)
    buf[31] &= 0x7F
    y = int.from_bytes(buf, "little")
    if y >= _P:
        raise ValueError("Non-canonical y coordinate.")
    u = (y * y - 1) % _P
    v = (_D * y * y + 1) % _P
    v3 = (v * v * v) % _P
    v7 = (v3 * v3 * v) % _P
    x = (u * v3 * pow((u * v7) % _P, (_P - 5) // 8, _P)) % _P
    vx2 = (v * x * x) % _P
    if vx2 == u:
        pass
    elif vx2 == (-u) % _P:
        x = (x * _I) % _P
    else:
        raise ValueError("Not a point on Ed25519.")
    if x == 0 and sign == 1:
        raise ValueError("Non-canonical zero x with sign bit 1.")
    if (x & 1) != sign:
        x = _P - x
    return (x, y, 1, (x * y) % _P)


def _clamp_scalar(seed: bytes) -> Tuple[int, bytes]:
    h = hashlib.sha512(seed).digest()
    a = bytearray(h[:32])
    a[0] &= 248
    a[31] &= 127
    a[31] |= 64
    return int.from_bytes(a, "little"), h[32:]


def ed25519_public_key(seed: bytes) -> bytes:
    if len(seed) != 32:
        raise ValueError("Ed25519 seed must be 32 bytes.")
    scalar, _ = _clamp_scalar(seed)
    return _point_encode(_scalar_mult(scalar, _B))


def ed25519_sign(seed: bytes, message: bytes) -> bytes:
    if len(seed) != 32:
        raise ValueError("Ed25519 seed must be 32 bytes.")
    scalar, prefix = _clamp_scalar(seed)
    pub = _point_encode(_scalar_mult(scalar, _B))
    r = int.from_bytes(hashlib.sha512(prefix + message).digest(), "little") % _L
    r_bytes = _point_encode(_scalar_mult(r, _B))
    k = int.from_bytes(hashlib.sha512(r_bytes + pub + message).digest(), "little") % _L
    s = (r + k * scalar) % _L
    return r_bytes + s.to_bytes(32, "little")


def ed25519_verify(public_key: bytes, message: bytes, signature: bytes) -> bool:
    if len(public_key) != 32 or len(signature) != 64:
        return False
    s = int.from_bytes(signature[32:], "little")
    if s >= _L:
        return False
    try:
        a_pt = _point_decode(public_key)
        r_pt = _point_decode(signature[:32])
    except ValueError:
        return False
    k = int.from_bytes(hashlib.sha512(signature[:32] + public_key + message).digest(), "little") % _L
    lhs = _scalar_mult(s, _B)
    rhs = _point_add(r_pt, _scalar_mult(k, a_pt))
    return ((lhs[0] * rhs[2] - rhs[0] * lhs[2]) % _P == 0) and ((lhs[1] * rhs[2] - rhs[1] * lhs[2]) % _P == 0)


def _b64url_encode(data: bytes) -> str:
    return base64.urlsafe_b64encode(data).decode("ascii").rstrip("=")


def _b64url_decode(text: str) -> bytes:
    pad = "=" * ((4 - len(text) % 4) % 4)
    return base64.urlsafe_b64decode(text + pad)


def _default_key_path() -> Path:
    local_app_data = os.environ.get("LOCALAPPDATA")
    if local_app_data:
        studio_key = Path(local_app_data) / "ZGSSecrets" / "ZeroGameStudio" / "qa-ticket-ed25519.key"
        if studio_key.is_file():
            return studio_key
        return Path(local_app_data) / "ZGSSecrets" / "POB" / "qa-ticket-ed25519.key"
    return Path.home() / ".config" / "zgs-secrets" / "qa-ticket-ed25519.key"


def _default_shared_ticket_path() -> Path:
    local_app_data = os.environ.get("LOCALAPPDATA")
    if local_app_data:
        return Path(local_app_data) / "ZeroGameStudio" / "qa-ticket.txt"
    return Path.home() / ".config" / "ZeroGameStudio" / "qa-ticket.txt"


def compute_device_fingerprint(prefix: str, raw_id: str) -> str:
    clean_prefix = prefix.strip().lower()
    clean_raw = raw_id.strip().lower()
    if not clean_prefix or not clean_raw:
        raise ValueError("Device prefix and raw_id must be non-empty.")
    digest = hashlib.sha256(f"zgs-qa-device-v1:{clean_prefix}:{clean_raw}".encode("utf-8")).hexdigest()[:32]
    return f"{clean_prefix}:{digest}"


def detect_local_device_id() -> str:
    if sys.platform == "win32":
        import winreg

        with winreg.OpenKey(
            winreg.HKEY_LOCAL_MACHINE,
            r"SOFTWARE\Microsoft\Cryptography",
            0,
            winreg.KEY_READ | winreg.KEY_WOW64_64KEY,
        ) as key:
            guid, _ = winreg.QueryValueEx(key, "MachineGuid")
        return compute_device_fingerprint("win", str(guid))

    if sys.platform.startswith("linux"):
        for candidate in (Path("/etc/machine-id"), Path("/var/lib/dbus/machine-id")):
            if candidate.is_file():
                text = candidate.read_text(encoding="utf-8").strip()
                if text:
                    return compute_device_fingerprint("linux", text)
        raise RuntimeError("Could not read /etc/machine-id on Linux.")

    if sys.platform == "darwin":
        import re
        import subprocess

        out = subprocess.check_output(["ioreg", "-rd1", "-c", "IOPlatformExpertDevice"], text=True)
        match = re.search(r'"IOPlatformUUID"\s*=\s*"([^"]+)"', out)
        if not match:
            raise RuntimeError("Could not read IOPlatformUUID on macOS.")
        return compute_device_fingerprint("unity", match.group(1))

    raise RuntimeError(f"Unsupported platform for automatic device ID detection: {sys.platform}")


def _is_inside_repo(path: Path) -> bool:
    resolved = path.resolve()
    for parent in (resolved, *resolved.parents):
        if (parent / ".plastic").exists() or (parent / ".git").exists() or (parent / "ProjectSettings" / "ProjectVersion.txt").exists():
            return True
    return False


def _load_seed(key_path: Path) -> bytes:
    raw = key_path.read_text(encoding="utf-8").strip()
    seed = bytes.fromhex(raw)
    if len(seed) != 32:
        raise ValueError(f"Expected 32-byte (64-hex) Ed25519 seed in {key_path}")
    return seed


def build_signed_ticket(
    seed: bytes,
    kid: str,
    ticket_id: str,
    scopes: Iterable[str],
    app: str,
    ttl_hours: float | None = 168.0,
    isolate_save: bool = True,
    iat: int | None = None,
    device: str | None = None,
    steam_id: str | None = None,
    forever: bool = False,
    prefix: str = CANONICAL_PREFIX,
    allow_custom_scopes: bool = False,
) -> Tuple[str, dict]:
    clean_prefix = (prefix or CANONICAL_PREFIX).strip()
    if clean_prefix not in SUPPORTED_PREFIXES:
        raise ValueError(f"Unsupported prefix '{clean_prefix}'. Supported: {SUPPORTED_PREFIXES}")

    scope_list = [s.strip() for s in scopes if s.strip()]
    if not scope_list:
        raise ValueError("At least one scope is required.")
    if not allow_custom_scopes:
        unknown = [s for s in scope_list if s not in BUILTIN_SCOPES]
        if unknown:
            raise ValueError(f"Unknown built-in scope(s): {unknown}. Allowed: {BUILTIN_SCOPES} (or pass --allow-custom-scopes).")

    device_clean = (device or "").strip()
    steam_clean = (steam_id or "").strip()
    if steam_clean and (not steam_clean.isdigit() or len(steam_clean) > 24):
        raise ValueError("steam_id must be a numeric SteamID64 string.")
    is_bound = bool(device_clean or steam_clean)

    app_clean = (app or "").strip()
    if not app_clean:
        raise ValueError("app must be non-empty (e.g. 'pob' or '*').")
    if app_clean == WILDCARD_APP and not is_bound:
        raise ValueError("Wildcard app='*' requires --device/--this-device or --steam-id binding.")

    now = int(time.time()) if iat is None else int(iat)
    if forever:
        if not is_bound:
            raise ValueError("Permanent (--forever) QA tickets require --device/--this-device or --steam-id binding.")
        exp = 0
    else:
        if ttl_hours is None or ttl_hours <= 0:
            raise ValueError("ttl_hours must be positive (or pass --forever for bound tickets).")
        if not is_bound and ttl_hours > MAX_TTL_HOURS:
            raise ValueError(f"Unbound tickets cannot exceed ttl_hours={MAX_TTL_HOURS} (30 days).")
        exp = now + int(round(ttl_hours * 3600))
        if exp <= now or (not is_bound and (exp - now) > MAX_TTL_HOURS * 3600):
            raise ValueError("Computed ticket lifetime is invalid.")

    payload: dict = {
        "v": 1,
        "kid": kid,
        "app": app_clean,
        "id": ticket_id,
        "iat": now,
        "exp": exp,
        "scopes": list(dict.fromkeys(scope_list)),
        "isolate_save": bool(isolate_save),
    }
    if device_clean:
        payload["device"] = device_clean
    if steam_clean:
        payload["steam_id"] = steam_clean

    payload_bytes = json.dumps(payload, separators=(",", ":"), ensure_ascii=True).encode("utf-8")
    payload_b64 = _b64url_encode(payload_bytes)
    signing_input = f"{clean_prefix}.{payload_b64}".encode("ascii")
    sig_b64 = _b64url_encode(ed25519_sign(seed, signing_input))
    token = f"{clean_prefix}.{payload_b64}.{sig_b64}"
    if len(token.encode("ascii")) > 2048:
        raise ValueError("Signed ticket exceeds 2048-byte limit.")
    return token, payload


def verify_ticket_token(pubkey_hex: str, token: str, accepted_prefixes: Iterable[str] = SUPPORTED_PREFIXES) -> dict:
    token = token.strip()
    parts = token.split(".")
    if len(parts) != 3 or parts[0] not in set(accepted_prefixes):
        raise ValueError(f"Malformed ticket format or unsupported prefix (accepted: {tuple(accepted_prefixes)}).")
    pub = bytes.fromhex(pubkey_hex.strip())
    sig = _b64url_decode(parts[2])
    signing_input = f"{parts[0]}.{parts[1]}".encode("ascii")
    if not ed25519_verify(pub, signing_input, sig):
        raise ValueError("Ed25519 signature verification failed.")
    return json.loads(_b64url_decode(parts[1]).decode("utf-8"))


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="ZeroEngine Console offline Ed25519 Signed QA Ticket tool.")
    sub = parser.add_subparsers(dest="cmd", required=True)

    p_gen = sub.add_parser("keygen", help="Generate a new 32-byte Ed25519 private seed outside any repository.")
    p_gen.add_argument("--out", type=Path, default=_default_key_path(), help="Output path for private seed hex.")
    p_gen.add_argument("--overwrite", action="store_true", help="Allow overwriting an existing key file.")

    p_sign = sub.add_parser("sign", help="Sign a time-bounded or device/Steam-bound permanent QA ticket.")
    p_sign.add_argument("--key", type=Path, default=_default_key_path(), help="Private seed hex file path.")
    p_sign.add_argument("--kid", default=DEFAULT_KID, help=f"Key ID matching QaTicketKeyring (default: {DEFAULT_KID}).")
    p_sign.add_argument("--prefix", default=CANONICAL_PREFIX, choices=SUPPORTED_PREFIXES, help=f"Token prefix (default: {CANONICAL_PREFIX}).")
    p_sign.add_argument("--id", dest="ticket_id", required=True, help="Human-readable ticket/issue identifier.")
    p_sign.add_argument("--app", required=True, help="Target app id (e.g. 'pob', or '*' when device/steam bound).")
    p_sign.add_argument("--scopes", required=True, help=f"Comma-separated scopes (built-in: {','.join(BUILTIN_SCOPES)}).")
    p_sign.add_argument("--allow-custom-scopes", action="store_true", help="Allow project-namespaced custom scopes.")
    p_sign.add_argument("--ttl-hours", type=float, default=168.0, help="Validity window in hours (max 720 for unbound tickets).")
    p_sign.add_argument("--forever", action="store_true", help="Never expire (exp=0); requires --device/--this-device or --steam-id.")
    p_sign.add_argument("--device", default=None, help="Bind to a device fingerprint (e.g. from 'device-id' or in-game dialog).")
    p_sign.add_argument("--this-device", action="store_true", help="Automatically bind to this machine's device fingerprint.")
    p_sign.add_argument("--steam-id", default=None, help="Bind to a numeric SteamID64.")
    p_sign.add_argument("--no-isolate-save", action="store_true", help="Request isolate_save=false (host policy may still enforce isolation).")
    p_sign.add_argument("--iat", type=int, default=None, help="Override issued-at UTC Unix timestamp.")
    p_sign.add_argument("--out", type=Path, default=None, help="Optional output file (e.g. zgs-qa-ticket.txt).")

    sub.add_parser("device-id", help="Print this machine's deterministic QA ticket device fingerprint and shared ticket path.")

    p_inst = sub.add_parser("install-local", help="Install a permanent device-bound studio ticket into the shared user folder on this PC.")
    p_inst.add_argument("--key", type=Path, default=_default_key_path(), help="Private seed hex file path.")
    p_inst.add_argument("--kid", default=DEFAULT_KID, help=f"Key ID matching QaTicketKeyring (default: {DEFAULT_KID}).")
    p_inst.add_argument("--prefix", default=CANONICAL_PREFIX, choices=SUPPORTED_PREFIXES, help=f"Token prefix (default: {CANONICAL_PREFIX}).")
    p_inst.add_argument("--id", dest="ticket_id", default=None, help="Ticket label (default: dev-<hostname>).")
    p_inst.add_argument("--scopes", default=",".join(BUILTIN_SCOPES), help="Comma-separated scopes (default: all built-in).")
    p_inst.add_argument("--no-isolate-save", action="store_true", help="Set isolate_save=false.")
    p_inst.add_argument("--out", type=Path, default=_default_shared_ticket_path(), help="Target shared ticket path.")

    p_ver = sub.add_parser("verify", help="Verify a QA ticket against a 64-hex Ed25519 public key.")
    p_ver.add_argument("--pubkey-hex", required=True, help="64-hex Ed25519 public key.")
    p_ver.add_argument("--token", required=True, help="Ticket string or path to file containing the ticket.")

    args = parser.parse_args(argv)

    if args.cmd == "device-id":
        print(json.dumps({
            "device_id": detect_local_device_id(),
            "shared_ticket_path": str(_default_shared_ticket_path()),
        }, indent=2))
        return 0

    if args.cmd == "keygen":
        out_path: Path = args.out.expanduser()
        if _is_inside_repo(out_path):
            print(f"ERROR: Refusing to write private key inside a repository: {out_path}", file=sys.stderr)
            return 2
        if out_path.exists() and not args.overwrite:
            print(f"ERROR: Key file already exists (pass --overwrite to replace): {out_path}", file=sys.stderr)
            return 2
        out_path.parent.mkdir(parents=True, exist_ok=True)
        seed = secrets.token_bytes(32)
        pub = ed25519_public_key(seed)
        out_path.write_text(seed.hex() + "\n", encoding="utf-8")
        try:
            os.chmod(out_path, 0o600)
        except OSError:
            pass
        print(json.dumps({
            "private_key_path": str(out_path.resolve()),
            "public_key_hex": pub.hex(),
            "warning": "Keep private_key_path outside SCM. Paste ONLY public_key_hex into QaTicketKeyring."
        }, indent=2))
        return 0

    if args.cmd == "install-local":
        seed = _load_seed(args.key.expanduser())
        local_device = detect_local_device_id()
        import socket
        label = args.ticket_id or f"dev-{socket.gethostname().lower()}"
        token, payload = build_signed_ticket(
            seed=seed,
            kid=args.kid,
            ticket_id=label,
            scopes=args.scopes.split(","),
            app=WILDCARD_APP,
            ttl_hours=None,
            isolate_save=not args.no_isolate_save,
            device=local_device,
            forever=True,
            prefix=args.prefix,
        )
        out_path = args.out.expanduser()
        out_path.parent.mkdir(parents=True, exist_ok=True)
        out_path.write_text(token + "\n", encoding="utf-8")
        print(json.dumps({
            "installed_path": str(out_path.resolve()),
            "prefix": args.prefix,
            "device_id": local_device,
            "payload": payload,
            "public_key_hex": ed25519_public_key(seed).hex(),
        }, indent=2))
        return 0

    if args.cmd == "sign":
        seed = _load_seed(args.key.expanduser())
        device = detect_local_device_id() if args.this_device else args.device
        token, payload = build_signed_ticket(
            seed=seed,
            kid=args.kid,
            ticket_id=args.ticket_id,
            scopes=args.scopes.split(","),
            app=args.app,
            ttl_hours=args.ttl_hours,
            isolate_save=not args.no_isolate_save,
            iat=args.iat,
            device=device,
            steam_id=args.steam_id,
            forever=args.forever,
            prefix=args.prefix,
            allow_custom_scopes=args.allow_custom_scopes,
        )
        if args.out is not None:
            args.out.parent.mkdir(parents=True, exist_ok=True)
            args.out.write_text(token + "\n", encoding="utf-8")
        print(json.dumps({
            "token": token,
            "prefix": args.prefix,
            "payload": payload,
            "public_key_hex": ed25519_public_key(seed).hex(),
            "output_file": str(args.out.resolve()) if args.out else None,
        }, indent=2))
        return 0

    if args.cmd == "verify":
        candidate = Path(args.token)
        token_text = candidate.read_text(encoding="utf-8").strip() if candidate.is_file() else args.token.strip()
        payload = verify_ticket_token(args.pubkey_hex, token_text)
        print(json.dumps({"valid": True, "payload": payload}, indent=2))
        return 0

    return 2


if __name__ == "__main__":
    raise SystemExit(main())
