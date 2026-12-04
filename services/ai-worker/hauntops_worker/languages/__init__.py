"""
Ecosystem detectors and per-language analyzer support for project discovery.

Language-specific knowledge lives only in this package. The discovery core iterates over DETECTORS and reads
ANALYZER_SUPPORT; it never names a language or framework itself. To support a new ecosystem, add a detector here.
"""

from __future__ import annotations

from hauntops_worker.languages.base import Detector, Findings, RepoView
from hauntops_worker.languages.dotnet import DotnetDetector
from hauntops_worker.languages.extensions import count_languages
from hauntops_worker.languages.node import NodeDetector
from hauntops_worker.languages.python_lang import PythonDetector

DETECTORS: tuple[Detector, ...] = (DotnetDetector(), PythonDetector(), NodeDetector())

# Languages with a code analyzer (symbol index and stack-frame mapping). Every other language gets commit and
# diff evidence only, and discovery says so.
ANALYZER_SUPPORT: dict[str, str] = {}

__all__ = ["ANALYZER_SUPPORT", "DETECTORS", "Detector", "Findings", "RepoView", "count_languages"]
