"""
Ecosystem detectors for project discovery.

Language-specific knowledge lives only in this package and in hauntops_worker.analyzers. The discovery core iterates
over DETECTORS; it never names a language or framework itself. To support a new ecosystem, add a detector here.
"""

from __future__ import annotations

from hauntops_worker.languages.base import Detector, Findings, RepoView
from hauntops_worker.languages.dotnet import DotnetDetector
from hauntops_worker.languages.extensions import count_languages
from hauntops_worker.languages.go import GoDetector
from hauntops_worker.languages.java import JavaDetector
from hauntops_worker.languages.node import NodeDetector
from hauntops_worker.languages.python_lang import PythonDetector

DETECTORS: tuple[Detector, ...] = (DotnetDetector(), PythonDetector(), NodeDetector(), GoDetector(), JavaDetector())

__all__ = ["DETECTORS", "Detector", "Findings", "RepoView", "count_languages"]
