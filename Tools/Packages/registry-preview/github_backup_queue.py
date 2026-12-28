"""Durable asynchronous GitHub Release backup queue with SLA tracking & backlog circuit breaker.

Used with Catalog v4 dual-durability releases (Worker01 + R2 already confirmed) to move
slow GitHub Release uploads off the synchronous critical path while enforcing a strict
fail-closed circuit breaker if backups fall behind SLA (< 5 min default).
"""
from __future__ import annotations

import argparse
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import time
import uuid

from publish_release import prepare_backup

DEFAULT_SLA_SECONDS = 300
DEFAULT_MAX_PENDING = 5
DEFAULT_MAX_SLA_BREACHES = 2
RELEASE_ID_RE = re.compile(r'^[A-Za-z0-9._-]{4,96}$')


class BackupCircuitOpenError(RuntimeError):
    """Raised when the async GitHub backup backlog breaches SLA or max depth."""


def _atomic_write_json(path: Path, payload: dict):
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_name(f'.{path.name}.{uuid.uuid4().hex}.tmp')
    data = (json.dumps(payload, indent=2, sort_keys=True, ensure_ascii=False) + '\n').encode('utf-8')
    try:
        with tmp.open('xb') as stream:
            stream.write(data)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(tmp, path)
    finally:
        tmp.unlink(missing_ok=True)


def _ensure_dirs(queue_dir: Path) -> tuple[Path, Path, Path]:
    root = Path(queue_dir).resolve()
    pending = root / 'pending'
    completed = root / 'completed'
    failed = root / 'failed'
    for folder in (pending, completed, failed):
        folder.mkdir(parents=True, exist_ok=True)
    return pending, completed, failed


def enqueue_backup(
    queue_dir: Path,
    *,
    release_id: str,
    tag: str,
    commit: str,
    catalog_before_path: Path,
    export_dirs: list[Path],
    trust_path: Path,
    output_dir: Path,
    previous_metadata_path: Path | None = None,
    sla_seconds: int = DEFAULT_SLA_SECONDS,
    now_epoch: float | None = None,
) -> dict:
    """Persist an idempotent async GitHub backup job after Worker01 + R2 dual durability."""
    if not RELEASE_ID_RE.fullmatch(release_id):
        raise ValueError('Invalid async backup release_id: ' + repr(release_id))
    pending, completed, _ = _ensure_dirs(queue_dir)
    if (completed / f'{release_id}.json').is_file():
        return json.loads((completed / f'{release_id}.json').read_text(encoding='utf-8'))
    pending_file = pending / f'{release_id}.json'
    if pending_file.is_file():
        return json.loads(pending_file.read_text(encoding='utf-8'))

    now = time.time() if now_epoch is None else float(now_epoch)
    job = {
        'schemaVersion': 1,
        'releaseId': release_id,
        'tag': tag,
        'commit': commit,
        'catalogBeforePath': str(Path(catalog_before_path).resolve()),
        'catalogBeforeSha256': hashlib.sha256(Path(catalog_before_path).read_bytes()).hexdigest(),
        'exportDirs': [str(Path(p).resolve()) for p in export_dirs],
        'trustPath': str(Path(trust_path).resolve()),
        'outputDir': str(Path(output_dir).resolve()),
        'previousMetadataPath': str(Path(previous_metadata_path).resolve()) if previous_metadata_path is not None else None,
        'enqueuedAtEpoch': now,
        'enqueuedAtIso': datetime.fromtimestamp(now, tz=timezone.utc).isoformat(timespec='seconds').replace('+00:00', 'Z'),
        'slaSeconds': int(sla_seconds),
        'attempts': 0,
        'lastError': None,
        'status': 'pending',
    }
    _atomic_write_json(pending_file, job)
    return job


def queue_status(
    queue_dir: Path,
    *,
    max_pending: int = DEFAULT_MAX_PENDING,
    max_sla_breaches: int = DEFAULT_MAX_SLA_BREACHES,
    now_epoch: float | None = None,
) -> dict:
    pending_dir, completed_dir, failed_dir = _ensure_dirs(queue_dir)
    now = time.time() if now_epoch is None else float(now_epoch)
    pending_jobs = []
    sla_breached = []
    for path in sorted(pending_dir.glob('*.json')):
        job = json.loads(path.read_text(encoding='utf-8'))
        age = max(0.0, now - float(job.get('enqueuedAtEpoch', now)))
        job['ageSeconds'] = round(age, 3)
        job['slaBreached'] = age > float(job.get('slaSeconds', DEFAULT_SLA_SECONDS))
        pending_jobs.append(job)
        if job['slaBreached']:
            sla_breached.append(job['releaseId'])
    failed_jobs = [json.loads(p.read_text(encoding='utf-8')) for p in sorted(failed_dir.glob('*.json'))]
    completed_count = len(list(completed_dir.glob('*.json')))
    reasons = []
    if len(pending_jobs) >= max_pending:
        reasons.append(f'pending-backlog:{len(pending_jobs)}>={max_pending}')
    if len(sla_breached) >= max_sla_breaches:
        reasons.append(f'sla-breaches:{len(sla_breached)}>={max_sla_breaches}')
    if failed_jobs:
        reasons.append(f'permanent-failures:{len(failed_jobs)}')
    return {
        'queueDir': str(Path(queue_dir).resolve()),
        'pendingCount': len(pending_jobs),
        'completedCount': completed_count,
        'failedCount': len(failed_jobs),
        'slaBreachedIds': sla_breached,
        'circuitOpen': bool(reasons),
        'circuitReasons': reasons,
        'pending': pending_jobs,
    }


def check_admission_allowed(
    queue_dir: Path,
    *,
    max_pending: int = DEFAULT_MAX_PENDING,
    max_sla_breaches: int = DEFAULT_MAX_SLA_BREACHES,
    now_epoch: float | None = None,
) -> dict:
    st = queue_status(queue_dir, max_pending=max_pending, max_sla_breaches=max_sla_breaches, now_epoch=now_epoch)
    if st['circuitOpen']:
        raise BackupCircuitOpenError(
            'Async GitHub backup circuit breaker OPEN (drain backlog before admitting new releases): '
            + ', '.join(st['circuitReasons'])
        )
    return st


def drain_queue(
    queue_dir: Path,
    *,
    uploader=None,
    max_jobs: int | None = None,
    max_attempts: int = 5,
    now_epoch: float | None = None,
) -> dict:
    """Process pending backup jobs FIFO with idempotent resume and SLA verification."""
    pending_dir, completed_dir, failed_dir = _ensure_dirs(queue_dir)
    def _default_upload(job):
        prev_meta = None
        pm_path = job.get('previousMetadataPath')
        if pm_path and Path(pm_path).is_file():
            prev_meta = json.loads(Path(pm_path).read_text(encoding='utf-8'))
        return prepare_backup(
            Path(job['catalogBeforePath']),
            [Path(p) for p in job['exportDirs']],
            job['tag'],
            Path(job['outputDir']),
            Path(job['trustPath']),
            previous_metadata=prev_meta,
        )

    runner = uploader or _default_upload
    processed = []
    files = sorted(pending_dir.glob('*.json'))
    if max_jobs is not None:
        files = files[:max_jobs]
    for path in files:
        job = json.loads(path.read_text(encoding='utf-8'))
        job['attempts'] = int(job.get('attempts', 0)) + 1
        started = time.monotonic()
        try:
            receipt = runner(job)
            finished = time.time() if now_epoch is None else float(now_epoch)
            age = max(0.0, finished - float(job.get('enqueuedAtEpoch', finished)))
            done = {
                **job,
                'status': 'completed',
                'completedAtEpoch': finished,
                'elapsedSeconds': round(time.monotonic() - started, 3),
                'ageSeconds': round(age, 3),
                'withinSla': age <= float(job.get('slaSeconds', DEFAULT_SLA_SECONDS)),
                'receipt': receipt,
                'lastError': None,
            }
            _atomic_write_json(completed_dir / path.name, done)
            path.unlink(missing_ok=True)
            processed.append({'releaseId': job['releaseId'], 'status': 'completed', 'withinSla': done['withinSla']})
        except Exception as exc:
            job['lastError'] = f'{type(exc).__name__}: {exc}'
            if job['attempts'] >= max_attempts:
                job['status'] = 'failed'
                _atomic_write_json(failed_dir / path.name, job)
                path.unlink(missing_ok=True)
                processed.append({'releaseId': job['releaseId'], 'status': 'failed', 'error': job['lastError']})
            else:
                _atomic_write_json(path, job)
                processed.append({'releaseId': job['releaseId'], 'status': 'retrying', 'attempts': job['attempts'], 'error': job['lastError']})
    return {'processed': processed, 'status': queue_status(queue_dir, now_epoch=now_epoch)}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest='cmd', required=True)
    st = sub.add_parser('status')
    st.add_argument('--queue-dir', type=Path, required=True)
    dr = sub.add_parser('drain')
    dr.add_argument('--queue-dir', type=Path, required=True)
    dr.add_argument('--max-jobs', type=int)
    args = parser.parse_args()
    if args.cmd == 'status':
        print(json.dumps(queue_status(args.queue_dir), indent=2, ensure_ascii=False))
    else:
        print(json.dumps(drain_queue(args.queue_dir, max_jobs=args.max_jobs), indent=2, ensure_ascii=False))


if __name__ == '__main__':
    main()
