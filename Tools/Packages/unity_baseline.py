"""Supported Editor baseline shared by package validation and test-project creation."""
import re


MINIMUM_UNITY = (6000, 6, 0)
EDITOR_VERSION = "6000.7.0f1"
TEST_FRAMEWORK_VERSION = "1.9.0"


_UNITY_VERSION_RE = re.compile(r"^(\d+)\.(\d+)(?:\.(\d+))?(?:[abfp]\d+(?:c\d+)?)?$")


def unity_version(value):
    if not isinstance(value, str):
        raise ValueError("Invalid Unity version: " + repr(value))
    match = _UNITY_VERSION_RE.fullmatch(value.strip())
    if not match:
        raise ValueError("Invalid Unity version: " + value)
    return tuple(int(part or 0) for part in match.groups())


def require_supported_editor(value):
    if unity_version(value) < MINIMUM_UNITY:
        raise ValueError("ZeroEngine requires Unity 6000.6 or newer: " + value)
