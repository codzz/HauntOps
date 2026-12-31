"""
Code investigator.

Deterministic analysis of the project's repository. No model is called, so nothing here can be invented:
every finding comes from git history, source files or the analyzers, and every claim is backed by evidence.

- Lists commits in a look-back window before the incident (from the repository adapter).
- Extracts stack frames from the raw log records behind this investigation's log evidence.
- Maps each frame to a repository symbol with the code analyzers (language-specific parts live in analyzers/).
- Marks commits whose diff changes lines inside a suspect symbol, or inside something its source names. That is a
  correlation, not proof of cause. Commits that change only comments, layout or the names of local variables are marked
  as such instead.
"""

from __future__ import annotations

import re
from collections.abc import Callable
from dataclasses import dataclass
from datetime import datetime, timedelta
from typing import Any

from hauntops_worker.agents.commit_facts import (
    CommitChange,
    called_by_suspects,
    called_summary,
    commits_without_code_effect,
)
from hauntops_worker.analyzers import ANALYZERS, build_index, extract_frames
from hauntops_worker.analyzers.diffs import added_files, edits
from hauntops_worker.contracts.generated.code_analysis_schema import FrameMatch, MatchedBy, StackFrame, Symbol
from hauntops_worker.contracts.generated.code_investigator_output_schema import CodeInvestigatorOutput
from hauntops_worker.db import Origin
from hauntops_worker.evidence import EvidenceDraft
from hauntops_worker.repos import CommitInfo, RepositoryAdapter, RepositoryUnavailable
from hauntops_worker.safety import redact, truncate

AGENT_NAME = "code_investigator"
LOOKBACK = timedelta(days=7)
MAX_COMMITS = 20
MAX_FRAMES = 50
MAX_SUSPECTS = 10
MAX_DIFF_BYTES = 200_000
MAX_EXCERPT_CHARS = 4000
MAX_SOURCE_BYTES = 512_000
MAX_SOURCE_LINES = 60

RELIABILITY_COMMIT = 0.9
RELIABILITY_SOURCE = 0.95
RELIABILITY_MATCH = {MatchedBy.file_and_line: 0.85, MatchedBy.qualified_name: 0.75, MatchedBy.name_only: 0.4}
NOTES_COMMIT = "Read from the repository's git history. A commit close to the incident is a time correlation, not proof of cause."
NOTES_SOURCE = "Source as committed at the head of the default branch. It may differ from what was deployed."
NOTES_MATCH = {
    MatchedBy.file_and_line: "The frame names a file and line inside this declaration.",
    MatchedBy.qualified_name: "The frame names this declaration by its full name; the file is not in the frame.",
    MatchedBy.name_only: "Only the short name matches. The frame may refer to a different declaration.",
}
AMBIGUOUS_NOTE = " Several declarations match equally well, so the match is ambiguous."
DEMO_NOTE = " Demo fixture data, not live evidence."


@dataclass(frozen=True)
class LogSource:
    """A log evidence row of this investigation and the raw messages of the records it cites."""

    evidence_id: str
    origin: Origin
    messages: list[str]


def _diff_for(diff: str, paths: set[str]) -> str:
    """Only the sections of a diff for the given files."""
    keep = [s for s in re.split(r"(?=^diff --git )", diff, flags=re.MULTILINE)
            if any(s.startswith(f"diff --git a/{p} ") for p in paths)]
    return "".join(keep) or diff


def _ts(dt: datetime) -> str:
    return dt.isoformat(timespec="seconds")


def _notes(base: str, origin: Origin) -> str:
    return base + (DEMO_NOTE if origin == "Demo" else "")


def _before(incident_at: datetime, at: datetime) -> str:
    minutes = int((incident_at - at).total_seconds() // 60)
    if minutes < 0:
        return f"{-minutes} minutes after the incident start"
    if minutes < 120:
        return f"{minutes} minutes before the incident start"
    return f"{minutes // 60} hours before the incident start"


def _unavailable(reason: str, window: dict[str, datetime]) -> CodeInvestigatorOutput:
    return CodeInvestigatorOutput.model_validate({
        "schemaVersion": 1, "agent": AGENT_NAME, "status": "unavailable",
        "summary": "The repository could not be read, so there is no code evidence.",
        "findings": [], "evidenceIds": [], "errors": [],
        "missingInformation": ["Source code and commit history of the affected services."],
        "limitations": [truncate(reason, 1000)],
        "repository": None, "commitWindow": window, "commitsExamined": 0, "framesFound": 0, "framesMatched": 0, "suspects": [],
    })


def investigate(
    open_repo: Callable[[], RepositoryAdapter], *, branch: str, incident_at: datetime, window_end: datetime,
    logs: list[LogSource], project_origin: Origin,
) -> tuple[CodeInvestigatorOutput, list[EvidenceDraft]]:
    window = {"start": incident_at - LOOKBACK, "end": window_end}
    try:
        repo = open_repo()
        head = repo.resolve(branch)
    except RepositoryUnavailable as ex:
        return _unavailable(str(ex), window), []

    findings: list[str] = []
    limitations: list[str] = []
    missing: list[str] = []
    evidence: list[EvidenceDraft] = []
    log_origin: Origin = "Demo" if any(s.origin == "Demo" for s in logs) else "Live"
    origin: Origin = "Demo" if project_origin == "Demo" or log_origin == "Demo" else "Live"

    # 1. Stack frames from the raw log records behind this investigation's log evidence.
    frames: list[StackFrame] = []
    cited_by: dict[tuple[str, str | None, int | None, str | None], set[str]] = {}
    for source in logs:
        for message in source.messages:
            for f in extract_frames(message, MAX_FRAMES):
                frame_key = (f.language, f.path, f.line, f.symbol)
                if frame_key not in cited_by:
                    if len(frames) >= MAX_FRAMES:
                        continue
                    frames.append(f)
                    cited_by[frame_key] = set()
                cited_by[frame_key].add(source.evidence_id)
    if not logs:
        missing.append("No log evidence in this investigation, so there are no stack frames to map to code.")
    elif not frames:
        missing.append("The log evidence contains no stack frames in a supported format, so errors cannot be mapped to code.")

    # 2. Symbol index at the head commit, and frame matching.
    tree = repo.list_files(head, 20_000)
    if tree.truncated:
        limitations.append("The repository listing was truncated; some files were not indexed.")
    index = build_index(repo, head, tree.files, ANALYZERS)
    limitations.extend(index.limitations[:10])
    matches: list[FrameMatch] = [index.match(f) for f in frames]
    unmatched = [m for m in matches if m.symbol is None]
    if unmatched:
        findings.append(f"{len(unmatched)} of {len(matches)} stack frames match no repository symbol "
                        "(library or runtime frames, or files the analyzers could not read).")

    suspects: dict[tuple[str, str], tuple[Symbol, FrameMatch, set[str]]] = {}
    for m in matches:
        if m.symbol is None:
            continue
        key = (m.symbol.path, m.symbol.qualifiedName)
        sources = cited_by[(m.frame.language, m.frame.path, m.frame.line, m.frame.symbol)]
        if key in suspects:
            suspects[key][2].update(sources)
            continue
        if len(suspects) < MAX_SUSPECTS:
            suspects[key] = (m.symbol, m, set(sources))

    # 3. Commits in the look-back window, and which of them change a suspect symbol.
    commits: list[CommitInfo] = repo.commits(head, window["start"], window["end"], MAX_COMMITS + 1)
    if len(commits) > MAX_COMMITS:
        limitations.append(f"More than {MAX_COMMITS} commits in the window; only the {MAX_COMMITS} most recent were examined.")
        commits = commits[:MAX_COMMITS]
    if not commits:
        findings.append(f"No commits on {branch} between {_ts(window['start'])} and {_ts(window['end'])}.")
    limitations.append("Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, "
                       "so a change detected in an older commit is approximate.")
    if commits:
        missing.append("Deployment records are not connected, so it is unknown which of these commits were running at the incident.")

    changes: list[CommitChange] = []
    for c in commits:
        diff, cut = repo.diff(c.sha, MAX_DIFF_BYTES)
        changes.append(CommitChange(c, diff, cut, edits(diff), frozenset(added_files(diff))))
    suspect_symbols = [sym for sym, _, _ in suspects.values()]
    # Everything needed from the head commit is read before older versions: hosted adapters keep only two versions.
    source_texts = repo.read_files(head, sorted({s.path for s in suspect_symbols}), MAX_SOURCE_BYTES) if suspects else {}
    called, call_limits = called_by_suspects(repo, index, (f.path for f in tree.files), suspect_symbols, source_texts, changes)
    without_effect, effect_limits = commits_without_code_effect(repo, changes)
    limitations += call_limits + effect_limits

    changed_by: dict[tuple[str, str], list[str]] = {k: [] for k in suspects}
    commit_drafts: list[tuple[int, EvidenceDraft]] = []
    for change in changes:
        c, diff, cut, created = change.info, change.diff, change.truncated, change.created
        no_effect = c.sha in without_effect
        called_changes = [] if no_effect else called[c.sha]
        called_names = list(dict.fromkeys(t.name for t in called_changes))
        touched = []
        introduced = [sym.qualifiedName for sym, _, _ in suspects.values() if sym.path in created]
        for key, (sym, _, _) in suspects.items():
            changed = [] if no_effect or sym.path in created else change.edits.get(sym.path, [])
            if any(e.start <= sym.endLine and e.end >= sym.startLine for e in changed):
                touched.append(sym)
                changed_by[key].append(c.sha)
        relevant_files = {s.path for s in touched} | {t.path for t in called_changes}
        excerpt = _diff_for(diff, relevant_files) if relevant_files else diff
        when = _before(incident_at, c.committed_at)
        summary = (f"Committed {_ts(c.committed_at)} ({when}) by {c.author_name}. Changed {len(c.files_changed)} file(s): "
                   f"{', '.join(c.files_changed[:10])}{' …' if len(c.files_changed) > 10 else ''}.")
        if touched:
            summary += " Changes lines inside " + ", ".join(s.qualifiedName for s in touched) + ", named by stack frames in the logs."
        summary += called_summary(called_changes)
        if no_effect:
            summary += " Changes only comments, layout or the names of local variables, so it cannot have changed what the code does."
        if introduced:
            summary += " Creates the file(s) that declare " + ", ".join(introduced) + "."
        draft = EvidenceDraft(
            type="Commit", provider=AGENT_NAME,
            title=truncate(f"Commit {c.sha[:10]}: {redact(c.subject)}", 300),
            summary=truncate(redact(summary), 2000),
            reliability=RELIABILITY_COMMIT, reliability_notes=_notes(NOTES_COMMIT, origin), origin=origin,
            source_ref=f"{repo.display_name}@{c.sha}", occurred_at=c.committed_at,
            excerpt=truncate(redact(excerpt), MAX_EXCERPT_CHARS),
            metadata={"commit": c.sha, "parents": list(c.parents), "author": c.author_name, "committedAt": _ts(c.committed_at),
                      "filesChanged": list(c.files_changed[:50]), "diffTruncated": cut,
                      "touchesSuspects": [s.qualifiedName for s in touched], "introducesSuspects": introduced,
                      "noCodeEffect": no_effect, "calledBySuspects": called_names},
        )
        commit_drafts.append((0 if touched else 1 if called_names else 2, draft))
        if touched:
            findings.append(truncate(
                f"Commit {c.sha[:10]} \"{redact(c.subject)}\" ({when}) changed {', '.join(s.qualifiedName for s in touched)}. "
                "This is a correlation with the failing code path, not proof of cause.", 1000))

    # 4. Evidence for each suspect symbol: the frame-to-symbol mapping and the source as committed.
    # Suspects changed most recently before the incident come first (commits are newest first), then those cited by
    # more log evidence. Frame order is not used: languages disagree on whether the innermost frame is printed first.
    order = list(suspects)
    position = {c.sha: i for i, c in enumerate(commits)}

    def recency(key: tuple[str, str]) -> int:
        return min((position[sha] for sha in changed_by[key]), default=len(commits))

    ranked = sorted(suspects.items(), key=lambda kv: (recency(kv[0]), -len(kv[1][2]), order.index(kv[0])))
    suspect_items: list[dict[str, Any]] = []
    symbol_drafts: list[EvidenceDraft] = []
    suspect_findings: list[str] = []
    for key, (sym, match, sources) in ranked:
        matched_by = match.matchedBy
        reliability = RELIABILITY_MATCH[matched_by] - (0.15 if match.candidates > 1 else 0.0)
        mapping = EvidenceDraft(
            type="Analyzer", provider=AGENT_NAME,
            title=truncate(f"Stack frame maps to {sym.qualifiedName} ({sym.path}:{sym.startLine})", 300),
            summary=truncate(redact(f"{match.note} Seen in {len(sources)} log evidence item(s).") , 2000),
            reliability=round(max(reliability, 0.1), 2),
            reliability_notes=_notes(NOTES_MATCH[matched_by] + (AMBIGUOUS_NOTE if match.candidates > 1 else ""), origin),
            origin=origin, source_ref=f"{repo.display_name}@{head}:{sym.path}#L{sym.startLine}-L{sym.endLine}",
            excerpt=truncate(redact(match.frame.raw), 1000),
            metadata={"frameMatch": match.model_dump(mode="json"), "logEvidenceIds": sorted(sources), "commit": head,
                      "analyzer": next((f"{a.name} {a.version}" for a in ANALYZERS if a.language == sym.language), None)},
        )
        text = source_texts.get(sym.path)
        lines = text.splitlines() if text else []
        last = min(sym.endLine, sym.startLine + MAX_SOURCE_LINES - 1)
        source_excerpt = "\n".join(f"{n:>5}  {lines[n - 1]}" for n in range(sym.startLine, min(last, len(lines)) + 1))
        if sym.endLine > last:
            source_excerpt += f"\n      … {sym.endLine - last} more lines"
        source_file = EvidenceDraft(
            type="SourceFile", provider=AGENT_NAME,
            title=truncate(f"Source of {sym.qualifiedName} at {head[:10]}", 300),
            summary=truncate(f"{sym.kind.value} {sym.qualifiedName} in {sym.path}, lines {sym.startLine}-{sym.endLine}.", 2000),
            reliability=RELIABILITY_SOURCE, reliability_notes=_notes(NOTES_SOURCE, origin), origin=origin,
            source_ref=f"{repo.display_name}@{head}:{sym.path}#L{sym.startLine}-L{sym.endLine}",
            excerpt=truncate(redact(source_excerpt), MAX_EXCERPT_CHARS) if source_excerpt else None,
            metadata={"symbol": sym.model_dump(mode="json"), "commit": head, "changedBy": changed_by[key]},
        )
        symbol_drafts += [mapping, source_file]
        suspect_items.append({"qualifiedName": sym.qualifiedName, "path": sym.path, "startLine": sym.startLine,
                              "endLine": sym.endLine, "language": sym.language, "matchedBy": matched_by.value,
                              "changedBy": changed_by[key], "evidenceId": mapping.id})
        suspect_findings.append(truncate(f"Stack frames in the logs map to {sym.qualifiedName} in {sym.path} "
                                         f"(lines {sym.startLine}-{sym.endLine}, matched by {matched_by.value.replace('_', ' ')}).", 1000))
    findings = suspect_findings + findings

    # Display order: suspect mappings and their source, commits that touch suspects, commits that change what suspects
    # call, then other commits.
    evidence = symbol_drafts + [d for _, d in sorted(commit_drafts, key=lambda pair: pair[0])]
    for rank, item in enumerate(evidence):
        item.metadata["rank"] = rank

    summary = (f"Examined {len(commits)} commit(s) on {branch} from {_ts(window['start'])} to {_ts(window['end'])}, "
               f"indexed {index.files_indexed} source file(s), and mapped {len(matches) - len(unmatched)} of {len(matches)} "
               f"stack frame(s) to {len(suspects)} repository symbol(s).")
    output = CodeInvestigatorOutput.model_validate({
        "schemaVersion": 1, "agent": AGENT_NAME, "status": "completed", "summary": summary,
        "findings": findings[:20], "evidenceIds": [e.id for e in evidence], "missingInformation": missing[:20],
        "limitations": limitations[:30], "errors": [],
        "repository": {"name": repo.display_name, "branch": branch, "headCommit": head},
        "commitWindow": window, "commitsExamined": len(commits), "framesFound": len(frames),
        "framesMatched": len(matches) - len(unmatched), "suspects": suspect_items,
    })
    return output, evidence
