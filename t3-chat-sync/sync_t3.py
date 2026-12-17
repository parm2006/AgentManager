from __future__ import annotations

import argparse
from datetime import datetime, timezone
import json
import os
from pathlib import Path
import shutil
import sqlite3
import subprocess
import time
import urllib.parse
import uuid

MAX_MESSAGES_PER_THREAD = 500
T3_PROCESS_NAME = "T3 Code (Beta).exe"


def default_t3_db() -> Path:
    t3_home = Path(os.environ.get("T3CODE_HOME") or (Path.home() / ".t3"))
    return t3_home / "userdata" / "statev2.sqlite"


def default_codex_dir() -> Path:
    return Path(os.environ.get("CODEX_HOME") or (Path.home() / ".codex"))


def default_antigravity_dir() -> Path:
    gemini_home = Path(os.environ.get("GEMINI_HOME") or (Path.home() / ".gemini"))
    return gemini_home / "antigravity"


def default_t3_exe() -> Path:
    local_app_data = Path(os.environ.get("LOCALAPPDATA") or (Path.home() / "AppData" / "Local"))
    return local_app_data / "Programs" / "t3code" / T3_PROCESS_NAME


def norm_path(p: str) -> str:
    if not p:
        return ""
    if p.startswith("\\\\?\\"):
        p = p[4:]
    return p.replace("/", "\\").rstrip("\\").lower()


def uri_to_display_path(uri: str) -> str:
    if not uri:
        return ""
    parsed = urllib.parse.urlparse(uri)
    if parsed.scheme == "file":
        path = urllib.parse.unquote(parsed.path)
        if len(path) >= 3 and path[0] == "/" and path[2] == ":":
            path = path[1:]
        path = path.replace("/", "\\").rstrip("\\")
        if len(path) >= 2 and path[1] == ":":
            path = path[0].upper() + path[1:]
        return path
    return uri.replace("/", "\\").rstrip("\\")


def uri_to_path(uri: str) -> str:
    return norm_path(uri_to_display_path(uri))


def iso_from_epoch(ts) -> str:
    if ts is None:
        return datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%S.000Z")
    if isinstance(ts, str):
        s = ts.strip()
        if "T" in s:
            return s if s.endswith("Z") else s + "Z"
        s = s.replace(" ", "T")
        if "+" in s:
            s = s.split("+")[0]
        if "." in s:
            base, frac = s.split(".", 1)
            frac = (frac + "000")[:3]
            return f"{base}.{frac}Z"
        return f"{s}.000Z"
    val = float(ts)
    if val > 1e12:
        val /= 1000.0
    dt = datetime.fromtimestamp(val, tz=timezone.utc)
    return dt.strftime("%Y-%m-%dT%H:%M:%S.") + f"{dt.microsecond // 1000:03d}Z"


def is_t3_running() -> bool:
    if os.name != "nt":
        return False
    res = subprocess.run(
        ["tasklist", "/FI", f"IMAGENAME eq {T3_PROCESS_NAME}", "/NH"],
        capture_output=True,
        text=True,
        creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
    )
    return T3_PROCESS_NAME.lower() in (res.stdout or "").lower()


def stop_t3_app(timeout_sec: float = 10.0) -> None:
    if os.name != "nt" or not is_t3_running():
        return
    subprocess.run(
        ["taskkill", "/IM", T3_PROCESS_NAME],
        capture_output=True,
        creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
    )
    deadline = time.monotonic() + timeout_sec
    while time.monotonic() < deadline:
        if not is_t3_running():
            return
        time.sleep(0.4)
    subprocess.run(
        ["taskkill", "/F", "/IM", T3_PROCESS_NAME],
        capture_output=True,
        creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
    )
    time.sleep(1.0)


def launch_t3_app(t3_exe: Path) -> None:
    if not t3_exe.exists():
        raise FileNotFoundError(f"T3 Code executable not found: {t3_exe}")
    if os.name == "nt":
        subprocess.Popen(
            ["explorer.exe", str(t3_exe)],
            creationflags=getattr(subprocess, "DETACHED_PROCESS", 0),
        )
    else:
        subprocess.Popen([str(t3_exe)])


def load_path_aliases(config_path: Path | None) -> dict[str, str]:
    if not config_path or not config_path.exists():
        return {}
    try:
        data = json.loads(config_path.read_text(encoding="utf-8"))
        raw = data.get("path_aliases", {})
        return {norm_path(k): norm_path(v) for k, v in raw.items() if k and v}
    except Exception:
        return {}


def _table_exists(cur: sqlite3.Cursor, name: str) -> bool:
    row = cur.execute(
        "SELECT 1 FROM sqlite_master WHERE type='table' AND name=?",
        (name,),
    ).fetchone()
    return row is not None


def open_read_only(path: Path) -> sqlite3.Connection:
    return sqlite3.connect(f"{path.resolve().as_uri()}?mode=ro", uri=True)


def _emit_project_created_event(
    cur: sqlite3.Cursor,
    *,
    project_id: str,
    title: str,
    workspace_root: str,
    created_at: str,
    updated_at: str,
) -> int | None:
    if not _table_exists(cur, "orchestration_events"):
        return None
    event_id = f"sync:project:{project_id}:{uuid.uuid4()}"
    payload = {
        "projectId": project_id,
        "title": title,
        "workspaceRoot": workspace_root,
        "defaultModelSelection": None,
        "faviconPath": None,
        "projectIcon": None,
        "scripts": [],
        "createdAt": created_at,
        "updatedAt": updated_at,
    }
    cur.execute(
        """
        INSERT INTO orchestration_events (
            event_id, aggregate_kind, stream_id, stream_version, event_type,
            occurred_at, command_id, causation_event_id, correlation_id,
            actor_kind, payload_json, metadata_json, application_event_version
        ) VALUES (
            ?, 'project', ?,
            COALESCE((SELECT MAX(stream_version) + 1 FROM orchestration_events WHERE aggregate_kind = 'project' AND stream_id = ?), 0),
            'project.created', ?, NULL, NULL, NULL, 'server', ?, '{}', 2
        )
        """,
        (
            event_id,
            project_id,
            project_id,
            created_at,
            json.dumps(payload, ensure_ascii=False),
        ),
    )
    return cur.lastrowid


def insert_new_project(
    cur: sqlite3.Cursor,
    *,
    project_id: str,
    title: str,
    workspace_root: str,
    created_at: str,
    updated_at: str,
) -> int | None:
    cols = {r[1] for r in cur.execute("PRAGMA table_info(projection_projects)")}
    values = {
        "project_id": project_id,
        "title": title,
        "workspace_root": workspace_root,
        "scripts_json": "[]",
        "created_at": created_at,
        "updated_at": updated_at,
        "deleted_at": None,
        "default_model_selection_json": None,
        "default_thread_env_mode": None,
        "favicon_path": None,
        "auto_pull": 0,
        "project_icon_json": None,
        "pinned_at": None,
        "archived_at": None,
        "has_custom_title": 0,
        "tracked_folders_json": "[]",
    }
    insert_cols = [c for c in values if c in cols]
    placeholders = ", ".join("?" for _ in insert_cols)
    cur.execute(
        f"INSERT INTO projection_projects ({', '.join(insert_cols)}) VALUES ({placeholders})",
        tuple(values[c] for c in insert_cols),
    )
    return _emit_project_created_event(
        cur,
        project_id=project_id,
        title=title,
        workspace_root=workspace_root,
        created_at=created_at,
        updated_at=updated_at,
    )


def _is_codex_subagent_thread(tr: dict) -> bool:
    src = (tr.get("source") or "").lower()
    tsrc = (tr.get("thread_source") or "").lower()
    if "subagent" in src:
        return True
    if tsrc in ("subagent", "guardian_review"):
        return True
    return False


def _load_codex_projects(
    c_state: sqlite3.Connection,
    lproj: dict,
) -> tuple[dict[str, dict], dict[str, str]]:
    """Return (projects_by_id, legacy_id_to_proj_id) from Codex SQLite + legacy global state."""
    projects: dict[str, dict] = {}
    legacy_to_proj: dict[str, str] = {}

    c_cur = c_state.cursor()
    if _table_exists(c_cur, "projects") and _table_exists(c_cur, "project_roots"):
        roots_map: dict[str, list[str]] = {}
        for r in c_cur.execute(
            "SELECT project_id, path FROM project_roots ORDER BY project_id ASC, position ASC"
        ):
            if r["path"]:
                roots_map.setdefault(r["project_id"], []).append(r["path"])
        for r in c_cur.execute("SELECT id, name, created_at_ms, updated_at_ms FROM projects ORDER BY position ASC"):
            pid = r["id"]
            roots = roots_map.get(pid, [])
            if not roots:
                continue
            projects[pid] = {
                "id": pid,
                "name": (r["name"] or Path(roots[0]).name or "Codex Project").strip(),
                "roots": roots,
                "created_at": iso_from_epoch(r["created_at_ms"]),
                "updated_at": iso_from_epoch(r["updated_at_ms"]),
            }
        if _table_exists(c_cur, "project_idempotency_keys"):
            for r in c_cur.execute("SELECT key, project_id FROM project_idempotency_keys"):
                if r["project_id"] in projects:
                    legacy_to_proj[r["key"]] = r["project_id"]

    # Merge any legacy local-projects not already covered by SQLite projects
    known_primary = {norm_path(p["roots"][0]): pid for pid, p in projects.items()}
    for lpid, pinfo in lproj.items():
        if lpid in legacy_to_proj or lpid in projects:
            continue
        roots = [rp for rp in (pinfo.get("rootPaths") or []) if rp]
        if not roots:
            continue
        prim_norm = norm_path(roots[0])
        if prim_norm in known_primary:
            legacy_to_proj[lpid] = known_primary[prim_norm]
            continue
        now_iso = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%S.000Z")
        projects[lpid] = {
            "id": lpid,
            "name": (pinfo.get("name") or pinfo.get("title") or Path(roots[0]).name or "Codex Project").strip(),
            "roots": roots,
            "created_at": now_iso,
            "updated_at": now_iso,
        }
        known_primary[prim_norm] = lpid

    return projects, legacy_to_proj


def _emit_thread_created_event(
    cur: sqlite3.Cursor,
    *,
    thread_id: str,
    provider_instance_id: str | None,
    occurred_at: str,
    thread_payload: dict,
) -> int | None:
    if not _table_exists(cur, "orchestration_events"):
        return None
    event_id = f"sync:thread:{thread_id}:{uuid.uuid4()}"
    metadata = {"providerInstanceId": provider_instance_id} if provider_instance_id else {}
    cur.execute(
        """
        INSERT INTO orchestration_events (
            event_id, aggregate_kind, stream_id, stream_version, event_type,
            occurred_at, command_id, causation_event_id, correlation_id,
            actor_kind, payload_json, metadata_json, application_event_version
        ) VALUES (
            ?, 'thread', ?,
            COALESCE((SELECT MAX(stream_version) + 1 FROM orchestration_events WHERE aggregate_kind = 'thread' AND stream_id = ?), 0),
            'thread.created', ?, NULL, NULL, NULL, 'server', ?, ?, 2
        )
        """,
        (
            event_id,
            thread_id,
            thread_id,
            occurred_at,
            json.dumps(thread_payload, ensure_ascii=False),
            json.dumps(metadata, ensure_ascii=False),
        ),
    )
    return cur.lastrowid


def _advance_projection_metadata(cur: sqlite3.Cursor, max_sequence: int, now_iso: str) -> None:
    if not _table_exists(cur, "orchestration_v2_projection_metadata"):
        return
    cur.execute(
        """
        INSERT INTO orchestration_v2_projection_metadata (
            projection_name, schema_version, last_sequence, updated_at
        ) VALUES ('thread-projections', 2, ?, ?)
        ON CONFLICT(projection_name) DO UPDATE SET
            schema_version = excluded.schema_version,
            last_sequence = MAX(orchestration_v2_projection_metadata.last_sequence, excluded.last_sequence),
            updated_at = excluded.updated_at
        """,
        (max_sequence, now_iso),
    )


def backup_sqlite(db_path: Path) -> None:
    bak = db_path.with_name(db_path.name + ".sync-bak")
    shutil.copy2(db_path, bak)
    for suffix in ("-wal", "-shm"):
        side = db_path.with_name(db_path.name + suffix)
        if side.exists():
            shutil.copy2(side, bak.with_name(bak.name + suffix))


def _insert_messages_and_items(
    cur: sqlite3.Cursor,
    *,
    thread_id: str,
    messages: list[tuple[str, str, str]],
) -> None:
    capped = messages[-MAX_MESSAGES_PER_THREAD:] if len(messages) > MAX_MESSAGES_PER_THREAD else messages
    for idx, (role, text, msg_ts) in enumerate(capped):
        msg_id = f"{thread_id}:{idx:06d}"
        turn_item_id = f"agent-session-import:v2:turn-item:{thread_id}:{idx:06d}"
        ordinal = idx + 1
        created_by = "user" if role == "user" else "agent"

        msg_payload = {
            "createdBy": created_by,
            "creationSource": "server",
            "id": msg_id,
            "threadId": thread_id,
            "runId": None,
            "nodeId": None,
            "role": role,
            "text": text,
            "attachments": [],
            "streaming": False,
            "createdAt": msg_ts,
            "updatedAt": msg_ts,
        }
        cur.execute(
            """
            INSERT INTO orchestration_v2_projection_messages (
                message_id, thread_id, run_id, node_id, role, streaming,
                created_at, updated_at, payload_json, search_text
            ) VALUES (?, ?, NULL, NULL, ?, 0, ?, ?, ?, NULL)
            """,
            (msg_id, thread_id, role, msg_ts, msg_ts, json.dumps(msg_payload, ensure_ascii=False)),
        )

        if role == "user":
            ti_type = "user_message"
            ti_payload = {
                "id": turn_item_id,
                "threadId": thread_id,
                "runId": None,
                "nodeId": None,
                "providerThreadId": None,
                "providerTurnId": None,
                "nativeItemRef": None,
                "parentItemId": None,
                "ordinal": ordinal,
                "status": "completed",
                "title": None,
                "startedAt": msg_ts,
                "completedAt": msg_ts,
                "updatedAt": msg_ts,
                "createdBy": "user",
                "creationSource": "server",
                "type": "user_message",
                "messageId": msg_id,
                "inputIntent": "turn_start",
                "text": text,
                "attachments": [],
            }
        else:
            ti_type = "assistant_message"
            ti_payload = {
                "id": turn_item_id,
                "threadId": thread_id,
                "runId": None,
                "nodeId": None,
                "providerThreadId": None,
                "providerTurnId": None,
                "nativeItemRef": None,
                "parentItemId": None,
                "ordinal": ordinal,
                "status": "completed",
                "title": None,
                "startedAt": msg_ts,
                "completedAt": msg_ts,
                "updatedAt": msg_ts,
                "type": "assistant_message",
                "messageId": msg_id,
                "text": text,
                "streaming": False,
            }

        cur.execute(
            """
            INSERT INTO orchestration_v2_projection_turn_items (
                turn_item_id, thread_id, run_id, node_id, provider_thread_id,
                provider_turn_id, parent_item_id, ordinal, type, status,
                updated_at, payload_json, inline_work_output
            ) VALUES (?, ?, NULL, NULL, NULL, NULL, NULL, ?, ?, 'completed', ?, ?, 0)
            """,
            (turn_item_id, thread_id, ordinal, ti_type, msg_ts, json.dumps(ti_payload, ensure_ascii=False)),
        )
        cur.execute(
            "INSERT INTO orchestration_v2_turn_item_positions (thread_id, turn_item_id, ordinal) VALUES (?, ?, ?)",
            (thread_id, turn_item_id, ordinal),
        )


def insert_new_thread(
    cur: sqlite3.Cursor,
    *,
    thread_id: str,
    project_id: str,
    workspace_root: str,
    title: str,
    provider: str,
    model_slug: str,
    created_at: str,
    updated_at: str,
    messages: list[tuple[str, str, str]],
    native_codex_id: str | None = None,
    codex_rollout_path: str | None = None,
) -> int | None:
    now_iso = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%S.000Z")
    provider_thread_id = None
    if native_codex_id:
        provider_thread_id = f"provider-thread:provider:codex:provider-instance:codex:native-thread:{native_codex_id}"

    thread_payload = {
        "createdBy": "system",
        "creationSource": "server",
        "id": thread_id,
        "projectId": project_id,
        "title": title,
        "providerInstanceId": provider,
        "modelSelection": {"instanceId": provider, "model": model_slug},
        "runtimeMode": "full-access",
        "interactionMode": "default",
        "branch": None,
        "worktreePath": None,
        "linkedPullRequest": None,
        "branchPullRequest": None,
        "activeProviderThreadId": provider_thread_id,
        "historyOrigin": "v1_import",
        "lineage": {
            "parentThreadId": None,
            "relationshipToParent": None,
            "rootThreadId": thread_id,
        },
        "forkedFrom": None,
        "createdAt": created_at,
        "updatedAt": updated_at,
        "archivedAt": None,
        "settledOverride": "active",
        "settledAt": None,
        "unsettledAt": now_iso,
        "autoSettleDisabledAt": now_iso,
        "snoozedUntil": None,
        "snoozedAt": None,
        "pinnedAt": None,
        "pinOrderKey": None,
        "activeOrderKey": None,
        "lastVisitedAt": None,
        "deletedAt": None,
    }

    cur.execute(
        """
        INSERT INTO orchestration_v2_projection_threads (
            thread_id, project_id, title, default_provider, runtime_mode,
            interaction_mode, active_provider_thread_id, created_at, updated_at,
            archived_at, deleted_at, payload_json, provider_instance_id, fork_run_ids_json
        ) VALUES (?, ?, ?, ?, 'full-access', 'default', ?, ?, ?, NULL, NULL, ?, ?, NULL)
        """,
        (
            thread_id,
            project_id,
            title,
            provider,
            provider_thread_id,
            created_at,
            updated_at,
            json.dumps(thread_payload, ensure_ascii=False),
            provider,
        ),
    )

    if native_codex_id and provider_thread_id:
        pt_payload = {
            "id": provider_thread_id,
            "driver": "codex",
            "providerInstanceId": "codex",
            "providerSessionId": None,
            "appThreadId": thread_id,
            "ownerNodeId": None,
            "nativeThreadRef": {
                "driver": "codex",
                "nativeId": native_codex_id,
                "strength": "strong",
            },
            "nativeConversationHeadRef": None,
            "status": "idle",
            "firstRunOrdinal": None,
            "lastRunOrdinal": None,
            "handoffIds": [],
            "forkedFrom": None,
            "pendingBackgroundTasks": [],
            "contextUsage": None,
            "nativeMetadata": None,
            "goal": None,
            "createdAt": created_at,
            "updatedAt": updated_at,
        }
        cur.execute(
            """
            INSERT INTO orchestration_v2_projection_provider_threads (
                provider_thread_id, thread_id, owner_node_id, provider,
                provider_session_id, status, first_run_ordinal, last_run_ordinal,
                updated_at, payload_json, driver, provider_instance_id
            ) VALUES (?, ?, NULL, 'codex', NULL, 'idle', NULL, NULL, ?, ?, 'codex', 'codex')
            """,
            (provider_thread_id, thread_id, updated_at, json.dumps(pt_payload, ensure_ascii=False)),
        )

        imported_transcripts = []
        if codex_rollout_path:
            clean_rp = codex_rollout_path[4:] if codex_rollout_path.startswith("\\\\?\\") else codex_rollout_path
            size = os.path.getsize(clean_rp) if os.path.exists(clean_rp) else 0
            mtime_ms = int(os.path.getmtime(clean_rp) * 1000) if os.path.exists(clean_rp) else 0
            imported_transcripts.append(
                {
                    "provider": "codex",
                    "providerInstanceId": "codex",
                    "providerSessionId": native_codex_id,
                    "filePath": clean_rp,
                    "size": size,
                    "mtimeMs": mtime_ms,
                }
            )
        runtime_payload = {"cwd": workspace_root}
        if imported_transcripts:
            runtime_payload["importedTranscripts"] = imported_transcripts

        cur.execute(
            """
            INSERT OR IGNORE INTO provider_session_runtime (
                thread_id, provider_name, adapter_key, runtime_mode, status,
                last_seen_at, resume_cursor_json, runtime_payload_json, provider_instance_id
            ) VALUES (?, 'codex', 'codex', 'full-access', 'stopped', ?, ?, ?, 'codex')
            """,
            (
                thread_id,
                updated_at,
                json.dumps({"threadId": native_codex_id}),
                json.dumps(runtime_payload, ensure_ascii=False),
            ),
        )

    _insert_messages_and_items(cur, thread_id=thread_id, messages=messages)
    return _emit_thread_created_event(
        cur,
        thread_id=thread_id,
        provider_instance_id=provider,
        occurred_at=now_iso,
        thread_payload=thread_payload,
    )


def refresh_existing_thread(
    cur: sqlite3.Cursor,
    *,
    thread_id: str,
    title: str,
    updated_at: str,
    messages: list[tuple[str, str, str]],
    project_id: str | None = None,
) -> int | None:
    now_iso = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%S.000Z")
    cur.execute("DELETE FROM orchestration_v2_turn_item_positions WHERE thread_id=?", (thread_id,))
    cur.execute("DELETE FROM orchestration_v2_projection_turn_items WHERE thread_id=?", (thread_id,))
    cur.execute("DELETE FROM orchestration_v2_projection_messages WHERE thread_id=?", (thread_id,))

    row = cur.execute(
        "SELECT project_id, payload_json FROM orchestration_v2_projection_threads WHERE thread_id=?",
        (thread_id,),
    ).fetchone()
    emitted_seq: int | None = None
    if row:
        target_project_id = project_id or row[0]
        pj = json.loads(row[1])
        pj["projectId"] = target_project_id
        pj["title"] = title
        pj["updatedAt"] = updated_at
        pj["deletedAt"] = None
        if pj.get("settledOverride") not in ("settled", "active", None):
            pj["settledOverride"] = "active"
        if pj.get("autoSettleDisabledAt") is None:
            pj["autoSettleDisabledAt"] = now_iso
        cur.execute(
            "UPDATE orchestration_v2_projection_threads SET project_id=?, title=?, updated_at=?, deleted_at=NULL, payload_json=? WHERE thread_id=?",
            (target_project_id, title, updated_at, json.dumps(pj, ensure_ascii=False), thread_id),
        )

        pt_rows = cur.execute(
            "SELECT provider_thread_id, payload_json FROM orchestration_v2_projection_provider_threads WHERE thread_id=?",
            (thread_id,),
        ).fetchall()
        for pt_id, pt_raw in pt_rows:
            if pt_raw:
                try:
                    pt_pj = json.loads(pt_raw)
                    pt_pj["updatedAt"] = updated_at
                    pt_json_updated = json.dumps(pt_pj, ensure_ascii=False)
                except Exception:
                    pt_json_updated = pt_raw
            else:
                pt_json_updated = pt_raw
            cur.execute(
                "UPDATE orchestration_v2_projection_provider_threads SET updated_at=?, payload_json=? WHERE provider_thread_id=?",
                (updated_at, pt_json_updated, pt_id),
            )

        cur.execute(
            "UPDATE provider_session_runtime SET last_seen_at=? WHERE thread_id=?",
            (updated_at, thread_id),
        )

        emitted_seq = _emit_thread_created_event(
            cur,
            thread_id=thread_id,
            provider_instance_id=pj.get("providerInstanceId"),
            occurred_at=now_iso,
            thread_payload=pj,
        )

    _insert_messages_and_items(cur, thread_id=thread_id, messages=messages)
    return emitted_seq


def extract_codex_messages(hist_con: sqlite3.Connection, native_id: str) -> list[tuple[str, str, str]]:
    rows = hist_con.execute(
        """
        SELECT item_type, created_at_ms, item_json
        FROM thread_items
        WHERE thread_id = ? AND item_type IN ('userMessage', 'agentMessage')
        ORDER BY rollout_ordinal ASC
        """,
        (native_id,),
    ).fetchall()
    msgs: list[tuple[str, str, str]] = []
    for item_type, created_at_ms, item_json in rows:
        try:
            obj = json.loads(item_json)
        except Exception:
            continue
        if item_type == "userMessage":
            parts = [
                b["text"]
                for b in obj.get("content", [])
                if isinstance(b, dict) and b.get("type") in ("text", "input_text") and b.get("text")
            ]
            text = "\n".join(parts).strip()
            if text:
                msgs.append(("user", text, iso_from_epoch(created_at_ms)))
        elif item_type == "agentMessage":
            text = (obj.get("text") or "").strip()
            if text:
                msgs.append(("assistant", text, iso_from_epoch(created_at_ms)))
    return msgs


def _slice_offsets(body: str, offsets_raw) -> list[tuple[int, str]]:
    if not body or not offsets_raw:
        return []
    offsets_str = offsets_raw.decode("utf-8", errors="replace") if isinstance(offsets_raw, (bytes, bytearray)) else str(offsets_raw)
    try:
        offsets = json.loads(offsets_str)
    except Exception:
        return []
    if not offsets:
        return []
    body_bytes = body.encode("utf-8")
    out: list[tuple[int, str]] = []
    for i, entry in enumerate(offsets):
        step_idx, start_b = int(entry[0]), int(entry[1])
        end_b = int(offsets[i + 1][1]) if i + 1 < len(offsets) else len(body_bytes)
        if end_b <= start_b:
            continue
        seg = body_bytes[start_b:end_b].decode("utf-8", errors="replace").strip()
        if seg:
            out.append((step_idx, seg))
    return out


def extract_antigravity_chat(agy_con: sqlite3.Connection, cid: str, fallback_ts: str) -> tuple[str | None, list[tuple[str, str, str]]]:
    rows = agy_con.execute(
        """
        SELECT chunk_index, title, user_body, agent_body, user_step_byte_offsets, agent_step_byte_offsets
        FROM conversations_fts
        WHERE conversation_id = ?
        ORDER BY chunk_index ASC
        """,
        (cid,),
    ).fetchall()
    fts_title = None
    turns: list[tuple[int, str, str]] = []
    for chunk_index, title, user_body, agent_body, u_off, a_off in rows:
        if chunk_index == -1 and title and title.strip():
            fts_title = title.strip()
            continue
        for step_idx, text in _slice_offsets(user_body or "", u_off):
            turns.append((step_idx, "user", text))
        for step_idx, text in _slice_offsets(agent_body or "", a_off):
            turns.append((step_idx, "assistant", text))
    turns.sort(key=lambda x: x[0])
    merged: list[tuple[str, str, str]] = []
    for _, role, text in turns:
        if merged and merged[-1][0] == role:
            prev_role, prev_text, prev_ts = merged[-1]
            merged[-1] = (prev_role, prev_text + "\n\n" + text, prev_ts)
        else:
            merged.append((role, text, fallback_ts))
    return fts_title, merged


def run_sync(
    *,
    t3_db: Path,
    codex_dir: Path,
    antigravity_dir: Path,
    path_aliases: dict[str, str] | None = None,
    dry_run: bool = False,
    force_refresh: bool = False,
) -> dict[str, int]:
    if not t3_db.exists():
        raise FileNotFoundError(f"T3 Code database not found: {t3_db}")

    aliases = path_aliases or {}
    stats = {
        "projects_added": 0,
        "codex_added": 0,
        "codex_updated": 0,
        "t3_to_codex_assigned": 0,
        "antigravity_added": 0,
        "antigravity_updated": 0,
    }

    t3_ro = open_read_only(t3_db) if dry_run else sqlite3.connect(t3_db)
    t3_ro.row_factory = sqlite3.Row
    cur = t3_ro.cursor()

    threads_with_create_event: set[str] | None = None
    if _table_exists(cur, "orchestration_events"):
        threads_with_create_event = {
            r[0]
            for r in cur.execute(
                """
                SELECT DISTINCT stream_id
                FROM orchestration_events
                WHERE aggregate_kind = 'thread'
                  AND application_event_version = 2
                  AND event_type = 'thread.created'
                """
            )
        }

    max_emitted_seq: int | None = None

    def _record_seq(seq: int | None) -> None:
        nonlocal max_emitted_seq
        if seq is not None and (max_emitted_seq is None or seq > max_emitted_seq):
            max_emitted_seq = seq

    proj_by_path: dict[str, tuple[str, str, str]] = {}
    proj_by_id: dict[str, tuple[str, str]] = {}
    for r in cur.execute("SELECT project_id, title, workspace_root FROM projection_projects WHERE deleted_at IS NULL"):
        np = norm_path(r["workspace_root"])
        proj_by_path[np] = (r["project_id"], r["workspace_root"], r["title"])
        proj_by_id[r["project_id"]] = (np, r["title"])

    existing_threads: dict[str, tuple[str, int, str, str | None]] = {}
    for r in cur.execute(
        """
        SELECT t.thread_id, t.updated_at, t.project_id, t.deleted_at, COUNT(m.message_id) AS msg_count
        FROM orchestration_v2_projection_threads t
        LEFT JOIN orchestration_v2_projection_messages m ON m.thread_id = t.thread_id
        GROUP BY t.thread_id
        """
    ):
        existing_threads[r["thread_id"]] = (r["updated_at"], int(r["msg_count"]), r["project_id"], r["deleted_at"])

    native_t3_codex_ids: set[str] = set()
    for r in cur.execute(
        """
        SELECT r.thread_id, r.resume_cursor_json
        FROM provider_session_runtime r
        JOIN orchestration_v2_projection_threads t ON t.thread_id = r.thread_id
        WHERE r.provider_name = 'codex'
          AND t.deleted_at IS NULL
        """
    ):
        if r["thread_id"].startswith("import:codex:") or not r["resume_cursor_json"]:
            continue
        try:
            cid = json.loads(r["resume_cursor_json"]).get("threadId")
            if cid:
                native_t3_codex_ids.add(cid)
        except Exception:
            pass

    if not dry_run:
        backup_sqlite(t3_db)

    # --- Sync 1: Codex -> T3 Code (incremental) ---
    codex_global_path = codex_dir / ".codex-global-state.json"
    codex_state_path = codex_dir / "state_5.sqlite"
    codex_hist_path = codex_dir / "thread_history_1.sqlite"

    codex_threads: dict[str, dict] = {}
    gs: dict = {}
    if codex_state_path.exists() and codex_hist_path.exists():
        if codex_global_path.exists():
            gs = json.loads(codex_global_path.read_text(encoding="utf-8"))
        tpa = gs.get("thread-project-assignments", {})
        lproj = gs.get("local-projects", {})

        c_state = open_read_only(codex_state_path)
        c_state.row_factory = sqlite3.Row
        codex_threads = {r["id"]: dict(r) for r in c_state.execute("SELECT * FROM threads")}
        codex_projects, legacy_to_proj = _load_codex_projects(c_state, lproj)
        c_state.close()

        # Map normalized root paths -> Codex project_id (primary roots take precedence over secondary roots)
        primary_root_owner: dict[str, str] = {}
        root_to_codex_proj: dict[str, str] = {}
        for cpid, pinfo in codex_projects.items():
            prim_norm = norm_path(pinfo["roots"][0])
            prim_norm = aliases.get(prim_norm, prim_norm)
            primary_root_owner.setdefault(prim_norm, cpid)
            root_to_codex_proj.setdefault(prim_norm, cpid)
        for cpid, pinfo in codex_projects.items():
            for rp in pinfo["roots"][1:]:
                rn = norm_path(rp)
                rn = aliases.get(rn, rn)
                root_to_codex_proj.setdefault(rn, cpid)

        # Resolve each active non-subagent Codex thread to a Codex project_id:
        # 1) explicit threads.project_id (if set in state_5.sqlite)
        # 2) legacy thread-project-assignments
        # 3) threads.cwd matching a Codex project root
        thread_to_codex_proj: dict[str, str] = {}
        for native_id, tr in codex_threads.items():
            if tr.get("archived") or _is_codex_subagent_thread(tr) or native_id in native_t3_codex_ids:
                continue
            resolved_cpid: str | None = None
            db_pid = tr.get("project_id")
            if db_pid:
                cand = legacy_to_proj.get(db_pid, db_pid)
                if cand in codex_projects:
                    resolved_cpid = cand
            if not resolved_cpid and native_id in tpa:
                val = tpa[native_id]
                raw_pid = val.get("projectId") if isinstance(val, dict) else val
                if raw_pid:
                    cand = legacy_to_proj.get(raw_pid, raw_pid)
                    if cand in codex_projects:
                        resolved_cpid = cand
            if not resolved_cpid and tr.get("cwd"):
                cwd_norm = norm_path(tr["cwd"])
                cwd_norm = aliases.get(cwd_norm, cwd_norm)
                resolved_cpid = root_to_codex_proj.get(cwd_norm)
            if resolved_cpid:
                thread_to_codex_proj[native_id] = resolved_cpid

        active_codex_projs = set(thread_to_codex_proj.values())

        # Resolve each Codex project to a T3 Code project, auto-creating missing ones
        codex_proj_to_t3: dict[str, tuple[str, str, str]] = {}
        for cpid, pinfo in codex_projects.items():
            matched_t3: tuple[str, str, str] | None = None
            for idx, rp in enumerate(pinfo["roots"]):
                rn = norm_path(rp)
                rn = aliases.get(rn, rn)
                if idx > 0 and primary_root_owner.get(rn) not in (None, cpid):
                    continue
                if rn in proj_by_path:
                    matched_t3 = proj_by_path[rn]
                    break
            if not matched_t3:
                chosen_root: str | None = None
                for rp in pinfo["roots"]:
                    if os.path.isdir(rp):
                        chosen_root = rp
                        break
                if chosen_root is None and cpid in active_codex_projs:
                    chosen_root = pinfo["roots"][0]
                if chosen_root is not None:
                    new_t3_pid = str(uuid.uuid4())
                    title = pinfo["name"]
                    stats["projects_added"] += 1
                    if not dry_run:
                        _record_seq(
                            insert_new_project(
                                cur,
                                project_id=new_t3_pid,
                                title=title,
                                workspace_root=chosen_root,
                                created_at=pinfo["created_at"],
                                updated_at=pinfo["updated_at"],
                            )
                        )
                    rn = norm_path(chosen_root)
                    matched_t3 = (new_t3_pid, chosen_root, title)
                    proj_by_path[rn] = matched_t3
                    proj_by_id[new_t3_pid] = (rn, title)
            if matched_t3:
                codex_proj_to_t3[cpid] = matched_t3

        c_hist = open_read_only(codex_hist_path)

        for native_id, cpid in thread_to_codex_proj.items():
            t3_proj = codex_proj_to_t3.get(cpid)
            if not t3_proj:
                continue
            tr = codex_threads[native_id]

            msgs = extract_codex_messages(c_hist, native_id)
            if not msgs:
                continue

            t3_project_id, t3_ws_root, _ = t3_proj
            t3_thread_id = f"import:codex:{native_id}"
            title = (tr.get("name") or tr.get("title") or "Imported Codex chat").strip()
            if len(title) > 120:
                title = title[:117] + "..."
            created_at = iso_from_epoch(tr.get("created_at_ms") or tr.get("created_at"))
            updated_at = iso_from_epoch(tr.get("updated_at_ms") or tr.get("updated_at"))
            model_slug = tr.get("model") or "gpt-6.3-astra"
            expected_msgs = min(len(msgs), MAX_MESSAGES_PER_THREAD)

            if t3_thread_id not in existing_threads:
                stats["codex_added"] += 1
                if not dry_run:
                    _record_seq(
                        insert_new_thread(
                            cur,
                            thread_id=t3_thread_id,
                            project_id=t3_project_id,
                            workspace_root=t3_ws_root,
                            title=title,
                            provider="codex",
                            model_slug=model_slug,
                            created_at=created_at,
                            updated_at=updated_at,
                            messages=msgs,
                            native_codex_id=native_id,
                            codex_rollout_path=tr.get("rollout_path"),
                        )
                    )
                existing_threads[t3_thread_id] = (updated_at, expected_msgs, t3_project_id, None)
            else:
                prev_upd, prev_cnt, prev_pid, prev_del = existing_threads[t3_thread_id]
                missing_create = (
                    threads_with_create_event is not None and t3_thread_id not in threads_with_create_event
                )
                needs_restore = prev_del is not None or prev_pid != t3_project_id
                if force_refresh or expected_msgs > prev_cnt or updated_at > prev_upd or missing_create or needs_restore:
                    stats["codex_updated"] += 1
                    if not dry_run:
                        _record_seq(
                            refresh_existing_thread(
                                cur,
                                thread_id=t3_thread_id,
                                project_id=t3_project_id,
                                title=title,
                                updated_at=updated_at,
                                messages=msgs,
                            )
                        )
                        if threads_with_create_event is not None:
                            threads_with_create_event.add(t3_thread_id)
                    existing_threads[t3_thread_id] = (updated_at, expected_msgs, t3_project_id, None)
        c_hist.close()

    # --- Sync 2: T3 Code -> Codex sidebar project assignments (2-way) ---
    if codex_global_path.exists() and codex_threads:
        lproj = gs.get("local-projects", {})
        tpa = gs.setdefault("thread-project-assignments", {})
        codex_proj_by_root: dict[str, str] = {}
        for cpid, pinfo in lproj.items():
            for rp in pinfo.get("rootPaths", []):
                codex_proj_by_root.setdefault(norm_path(rp), cpid)

        gs_changed = False
        for r in cur.execute(
            """
            SELECT r.thread_id, r.resume_cursor_json, t.project_id
            FROM provider_session_runtime r
            JOIN orchestration_v2_projection_threads t ON t.thread_id = r.thread_id
            WHERE r.provider_name = 'codex'
              AND t.deleted_at IS NULL
            """
        ):
            if not r["resume_cursor_json"]:
                continue
            try:
                cursor = json.loads(r["resume_cursor_json"])
            except Exception:
                continue
            native_id = cursor.get("threadId")
            if not native_id or native_id in tpa:
                continue
            tr = codex_threads.get(native_id)
            if not tr or tr.get("archived"):
                continue
            proj_info = proj_by_id.get(r["project_id"])
            if not proj_info:
                continue
            codex_pid = codex_proj_by_root.get(proj_info[0])
            if not codex_pid:
                continue

            tpa[native_id] = {"projectKind": "local", "projectId": codex_pid}
            gs_changed = True
            stats["t3_to_codex_assigned"] += 1

        if gs_changed and not dry_run:
            shutil.copy2(codex_global_path, codex_global_path.with_name(codex_global_path.name + ".sync-bak"))
            tmp_path = codex_global_path.with_name(codex_global_path.name + ".sync-tmp")
            tmp_path.write_text(json.dumps(gs, ensure_ascii=False), encoding="utf-8")
            os.replace(tmp_path, codex_global_path)

    # --- Sync 3: Antigravity -> T3 Code (incremental 1-way) ---
    agy_db_path = antigravity_dir / "conversation_summaries.db"
    if agy_db_path.exists():
        agy_con = open_read_only(agy_db_path)
        agy_con.row_factory = sqlite3.Row
        for r in agy_con.execute(
            """
            SELECT conversation_id, title, workspace_uris, project_id, parent_conversation_id, last_modified_time
            FROM conversation_summaries
            WHERE parent_conversation_id = ''
              AND project_id != 'outside-of-project'
              AND workspace_uris != ''
              AND workspace_uris != '[]'
            ORDER BY last_modified_time DESC
            """
        ):
            cid = r["conversation_id"]
            try:
                uris = json.loads(r["workspace_uris"])
            except Exception:
                uris = []
            matched = None
            for u in uris:
                np = uri_to_path(u)
                np = aliases.get(np, np)
                if np in proj_by_path:
                    matched = proj_by_path[np]
                    break
            ts_iso = iso_from_epoch(r["last_modified_time"])
            fts_title = None
            msgs: list[tuple[str, str, str]] | None = None
            if not matched and r["project_id"] not in ("", "outside-of-project", "default-cli-project"):
                fts_title, msgs = extract_antigravity_chat(agy_con, cid, ts_iso)
                if not msgs:
                    continue
                for u in uris:
                    disp = uri_to_display_path(u)
                    if not disp:
                        continue
                    np = norm_path(disp)
                    np = aliases.get(np, np)
                    new_t3_pid = str(uuid.uuid4())
                    proj_title = Path(disp).name or "Antigravity Project"
                    stats["projects_added"] += 1
                    if not dry_run:
                        _record_seq(
                            insert_new_project(
                                cur,
                                project_id=new_t3_pid,
                                title=proj_title,
                                workspace_root=disp,
                                created_at=ts_iso,
                                updated_at=ts_iso,
                            )
                        )
                    matched = (new_t3_pid, disp, proj_title)
                    proj_by_path[np] = matched
                    proj_by_id[new_t3_pid] = (np, proj_title)
                    break
            if not matched:
                continue

            if msgs is None:
                fts_title, msgs = extract_antigravity_chat(agy_con, cid, ts_iso)
            if not msgs:
                continue

            t3_project_id, t3_ws_root, _ = matched
            t3_thread_id = f"import:antigravity:{cid}"
            title = (r["title"] or fts_title or "").strip()
            if not title:
                first_line = msgs[0][1].strip().splitlines()[0] if msgs[0][1].strip() else "Imported Antigravity chat"
                title = first_line[:80]
            if len(title) > 120:
                title = title[:117] + "..."
            expected_msgs = min(len(msgs), MAX_MESSAGES_PER_THREAD)

            if t3_thread_id not in existing_threads:
                stats["antigravity_added"] += 1
                if not dry_run:
                    _record_seq(
                        insert_new_thread(
                            cur,
                            thread_id=t3_thread_id,
                            project_id=t3_project_id,
                            workspace_root=t3_ws_root,
                            title=title,
                            provider="antigravity",
                            model_slug="gemini-4-neon",
                            created_at=ts_iso,
                            updated_at=ts_iso,
                            messages=msgs,
                        )
                    )
                existing_threads[t3_thread_id] = (ts_iso, expected_msgs, t3_project_id, None)
            else:
                prev_upd, prev_cnt, prev_pid, prev_del = existing_threads[t3_thread_id]
                missing_create = (
                    threads_with_create_event is not None and t3_thread_id not in threads_with_create_event
                )
                needs_restore = prev_del is not None or prev_pid != t3_project_id
                if force_refresh or expected_msgs > prev_cnt or ts_iso > prev_upd or missing_create or needs_restore:
                    stats["antigravity_updated"] += 1
                    if not dry_run:
                        _record_seq(
                            refresh_existing_thread(
                                cur,
                                thread_id=t3_thread_id,
                                project_id=t3_project_id,
                                title=title,
                                updated_at=ts_iso,
                                messages=msgs,
                            )
                        )
                        if threads_with_create_event is not None:
                            threads_with_create_event.add(t3_thread_id)
                    existing_threads[t3_thread_id] = (ts_iso, expected_msgs, t3_project_id, None)
        agy_con.close()

    if not dry_run:
        if max_emitted_seq is not None:
            now_iso = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%S.000Z")
            _advance_projection_metadata(cur, max_emitted_seq, now_iso)
        t3_ro.commit()
        integrity = cur.execute("PRAGMA integrity_check").fetchone()[0]
        if integrity != "ok":
            t3_ro.close()
            raise RuntimeError(f"SQLite integrity check failed after sync: {integrity}")
    t3_ro.close()
    return stats


def append_log(log_path: Path, message: str) -> None:
    stamp = datetime.now().strftime("%Y-%m-%d %H:%M:%S")
    with log_path.open("a", encoding="utf-8") as f:
        f.write(f"[{stamp}] {message}\n")


def main() -> int:
    parser = argparse.ArgumentParser(description="Incremental chat sync between Codex, Antigravity, and T3 Code.")
    parser.add_argument("--if-closed", action="store_true", help="Exit cleanly without syncing if T3 Code is running.")
    parser.add_argument("--stop-and-launch", action="store_true", help="Stop T3 Code if running, sync, then relaunch.")
    parser.add_argument("--dry-run", action="store_true", help="Report planned changes without modifying any files.")
    parser.add_argument(
        "--force-refresh",
        action="store_true",
        help="Re-sync all imported threads and emit thread.created events to invalidate client caches.",
    )
    parser.add_argument("--t3-db", type=Path, default=default_t3_db())
    parser.add_argument("--codex-dir", type=Path, default=default_codex_dir())
    parser.add_argument("--antigravity-dir", type=Path, default=default_antigravity_dir())
    parser.add_argument("--config", type=Path, default=Path(__file__).with_name("local_config.json"))
    parser.add_argument("--t3-exe", type=Path, default=default_t3_exe())
    parser.add_argument("--log-file", type=Path, default=Path(__file__).with_name("sync_t3.log"))
    args = parser.parse_args()

    if args.if_closed and is_t3_running():
        append_log(args.log_file, "SKIP (--if-closed): T3 Code is currently running.")
        print("T3 Code is running; skipping background sync.")
        return 0

    if args.stop_and_launch and not args.dry_run:
        stop_t3_app()

    aliases = load_path_aliases(args.config)
    stats = run_sync(
        t3_db=args.t3_db,
        codex_dir=args.codex_dir,
        antigravity_dir=args.antigravity_dir,
        path_aliases=aliases,
        dry_run=args.dry_run,
        force_refresh=args.force_refresh,
    )
    summary = (
        f"{'DRY-RUN ' if args.dry_run else ''}OK: "
        f"projects+{stats['projects_added']}, "
        f"codex+{stats['codex_added']}/~{stats['codex_updated']}, "
        f"t3->codex+{stats['t3_to_codex_assigned']}, "
        f"antigravity+{stats['antigravity_added']}/~{stats['antigravity_updated']}"
    )
    append_log(args.log_file, summary)
    print(summary)

    if args.stop_and_launch and not args.dry_run:
        launch_t3_app(args.t3_exe)

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
