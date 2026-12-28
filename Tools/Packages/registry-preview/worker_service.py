"""Fixed-version Worker01 signing service protocol (eliminates ad-hoc ssh python3 -c injection).

Can run as a dedicated systemd service or fixed entry script on Worker01, validating
structured protocol headers (protocolVersion, op, runId, planSha256, toolHashes) before
delegating to the immutable versioned signer release under /opt/zgs-ze-upm-preview/signing/current.
"""
from __future__ import annotations

import json
import re
from typing import Any

from worker_release import TOOLS

PROTOCOL_VERSION = 1
ALLOWED_OPS = frozenset({'sign', 'origin', 'clean', 'health'})
RUN_ID_RE = re.compile(r'^[a-f0-9]{32}$')
SHA256_RE = re.compile(r'^[a-f0-9]{64}$')


def build_request_header(op: str, run_id: str, plan_sha256: str, tool_hashes: dict[str, str]) -> dict[str, Any]:
    header = {
        'protocolVersion': PROTOCOL_VERSION,
        'op': op,
        'runId': run_id,
        'planSha256': plan_sha256,
        'toolHashes': dict(tool_hashes),
    }
    validate_request_header(header)
    return header


def validate_request_header(header: dict[str, Any]) -> dict[str, Any]:
    if not isinstance(header, dict):
        raise ValueError('Worker service request header must be a JSON object')
    if header.get('protocolVersion') != PROTOCOL_VERSION:
        raise ValueError(f"Unsupported worker service protocolVersion: {header.get('protocolVersion')}")
    op = header.get('op')
    if op not in ALLOWED_OPS:
        raise ValueError(f'Unknown worker service op: {op}')
    if op == 'health':
        return header
    run_id = str(header.get('runId') or '')
    plan_sha = str(header.get('planSha256') or '')
    if not RUN_ID_RE.fullmatch(run_id):
        raise ValueError('Invalid worker service runId')
    if not SHA256_RE.fullmatch(plan_sha):
        raise ValueError('Invalid worker service planSha256')
    tool_hashes = header.get('toolHashes')
    if not isinstance(tool_hashes, dict) or set(tool_hashes.keys()) != set(TOOLS):
        raise ValueError('Worker service toolHashes must cover exact immutable TOOLS set')
    for name, digest in tool_hashes.items():
        if not isinstance(digest, str) or not SHA256_RE.fullmatch(digest):
            raise ValueError(f'Invalid tool hash for {name}')
    return header


def encode_request_frame(header: dict[str, Any]) -> bytes:
    validate_request_header(header)
    return (json.dumps(header, sort_keys=True, separators=(',', ':')) + '\n').encode('utf-8')


def decode_request_frame(line: bytes) -> dict[str, Any]:
    header = json.loads(line.decode('utf-8'))
    return validate_request_header(header)
