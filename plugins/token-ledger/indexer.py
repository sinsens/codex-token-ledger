"""Incremental usage index. Read only Codex metadata and token counters."""
from __future__ import annotations

import hashlib
import io
import json
import ntpath
import os
import re
import sqlite3
import time
import zlib
from collections import defaultdict
from contextlib import closing
from datetime import datetime
from pathlib import Path

import zstandard as zstd


def readonly(path):
    db = sqlite3.connect(Path(path).resolve().as_uri() + '?mode=ro', uri=True, timeout=1)
    db.execute('PRAGMA query_only=1')
    db.row_factory = sqlite3.Row
    return db


def connect(folder):
    folder.mkdir(parents=True, exist_ok=True)
    db = sqlite3.connect(folder / 'usage.sqlite3', timeout=90)
    db.row_factory = sqlite3.Row
    db.executescript("""
        PRAGMA journal_mode=WAL;
        PRAGMA synchronous=NORMAL;
        CREATE TABLE IF NOT EXISTS parts(
            file TEXT PRIMARY KEY, sid TEXT, parent TEXT, cwd TEXT, seq INTEGER,
            modified INTEGER, size INTEGER, pos INTEGER, tail TEXT, model TEXT,
            prev TEXT, events BLOB, malformed INTEGER, archived INTEGER);
        CREATE INDEX IF NOT EXISTS session_parts ON parts(sid);
        CREATE INDEX IF NOT EXISTS forks ON parts(parent);
        CREATE TABLE IF NOT EXISTS daily(
            sid TEXT, day TEXT, model TEXT, normal INTEGER, cached INTEGER,
            written INTEGER, output INTEGER, reasoning INTEGER, requests INTEGER,
            PRIMARY KEY(sid,day,model)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS options(key TEXT PRIMARY KEY, value TEXT);
        CREATE TABLE IF NOT EXISTS rates(model TEXT PRIMARY KEY, prices TEXT);
        CREATE TABLE IF NOT EXISTS pins(sid TEXT PRIMARY KEY);
    """)
    return db


def clean_path(path):
    if not path:
        return ''
    if path.startswith('/'):
        return os.path.normpath(path)
    path = path.replace('\\\\?\\UNC\\', '\\\\').removeprefix('\\\\?\\')
    return ntpath.normpath(path)


def path_key(path):
    return path if path.startswith('/') else ntpath.normcase(path)


def project_for(cwd, roots):
    key = path_key(clean_path(cwd))
    for base, project in roots:
        if key == base or key.startswith(base.rstrip('\\/') + ('/' if base.startswith('/') else '\\')):
            return project
    return key or 'unknown'


def desktop_projects(home, threads, projects):
    """Resolve the desktop's legacy IDs only when the local project is unambiguous."""
    try:
        with closing(readonly(home / '.codex-global-state.sqlite')) as src:
            settings = {k: json.loads(v) for k, v in src.execute("""
                SELECT key,value FROM settings WHERE key IN
                ('thread-project-assignments','projectless-thread-ids',
                 'app-server-project-id-by-legacy-project-id-by-host')
            """)}
    except (sqlite3.Error, OSError, ValueError, TypeError):
        return
    assignments = settings.get('thread-project-assignments')
    hosts = settings.get('app-server-project-id-by-legacy-project-id-by-host')
    projectless = settings.get('projectless-thread-ids')
    if isinstance(projectless, list):
        for sid in projectless:
            if isinstance(sid, str) and sid in threads:
                threads[sid]['projectless'] = True
    if not isinstance(assignments, dict):
        return
    maps = [m for m in hosts.values() if isinstance(m, dict)] if isinstance(hosts, dict) else []
    for sid, entry in assignments.items():
        meta = threads.get(sid)
        if not meta or meta.get('projectless') or meta.get('project_id') in projects:
            continue
        if not isinstance(entry, dict) or entry.get('projectKind') != 'local':
            continue
        legacy = entry.get('projectId')
        if isinstance(legacy, str):
            candidates = {pid for pid in [legacy, *(m.get(legacy) for m in maps)]
                          if isinstance(pid, str) and pid in projects}
            if len(candidates) == 1:
                meta['project_id'] = candidates.pop()


def metadata(home, hover=False):
    """Return metadata for display only. Never write conversation titles to the usage DB."""
    threads, projects, roots, names = {}, {}, [], {}
    try:
        with (home / 'session_index.jsonl').open('rb') as src:
            for line in src:
                try:
                    obj = json.loads(line)
                    if obj.get('thread_name'):
                        names[obj['id']] = obj['thread_name']
                except (KeyError, ValueError):
                    pass
    except OSError:
        pass
    files = sorted(home.glob('state_*.sqlite'), key=lambda x: x.stat().st_mtime, reverse=True)
    if files:
        try:
            with closing(readonly(files[0])) as src:
                cols = {r[1] for r in src.execute('PRAGMA table_info(threads)')}
                fields = ['id', 'name', 'cwd', 'model', 'project_id', 'agent_nickname', 'archived',
                          'created_at', 'tokens_used', 'recency_at_ms', 'recency_at',
                          'updated_at_ms', 'updated_at']
                select = ','.join(k if k in cols else 'NULL AS '+k for k in fields)
                if {'title', 'first_user_message'} <= cols:
                    select += ',nullif(title,first_user_message) AS label'
                if hover and 'preview' in cols:
                    select += ',substr(preview,1,256) AS sidebar'
                for row in src.execute('SELECT '+select+' FROM threads'):
                    meta = threads[row['id']] = dict(row)
                    # Never expose a prompt-derived title to the dashboard or hover process.
                    title = meta.pop('sidebar', None)
                    if title and not meta.get('name'):
                        text = ' '.join(title.split())
                        variants = {text} if len(text) < 256 else set()
                        if len(text) >= 60:
                            variants.update([text[:59].rstrip()+'…', text[:60].rstrip()+'…'])
                        meta['aliases'] = [hashlib.sha256(s.encode()).hexdigest() for s in variants]
                for pid, title, path in src.execute(
                        'SELECT id,name,path FROM projects JOIN project_roots ON id=project_id'):
                    path = clean_path(path)
                    if path:
                        projects[pid] = (title or ntpath.basename(path), path)
                        roots.append((path_key(path), pid))
        except (sqlite3.Error, OSError):
            pass
    desktop_projects(home, threads, projects)
    roots.sort(key=lambda x: -len(x[0]))
    return threads, names, projects, roots


def discover(home):
    # DirEntry.stat() reuses directory enumeration data on Windows.
    def walk(directory):
        with os.scandir(directory) as entries:
            for entry in entries:
                if entry.is_dir(follow_symlinks=False):
                    yield from walk(entry.path)
                elif entry.name.endswith(('.jsonl', '.jsonl.zst')) and entry.is_file(follow_symlinks=False):
                    yield entry
    for source in ('sessions', 'archived_sessions'):
        directory = home / source
        if directory.is_dir():
            yield from walk(directory)


def fingerprint(f, pos):
    f.seek(max(0, pos - 512))
    return hashlib.blake2s(f.read(min(pos, 512)), digest_size=12).hexdigest()


def counts(value):
    return tuple(max(0, int(value.get(k) or 0)) for k in
                 ('input_tokens', 'cached_input_tokens', 'cache_write_input_tokens',
                  'output_tokens', 'reasoning_output_tokens'))


def usage(info, previous, previous_call=None, interleaved=False):
    """A repeated cumulative snapshot is not a second API call."""
    cumulative = info.get('total_token_usage')
    total = counts(cumulative) if cumulative else None
    last = info.get('last_token_usage')
    if total and total == previous:
        return None, total
    if last:
        values = counts(last)
        if total and previous and not interleaved:
            delta = tuple(a - b for a, b in zip(total, previous))
            # A missing sample can be recovered from a monotone counter. A few
            # versions also attach the previous call to a corrected snapshot.
            if all(d >= v for d, v in zip(delta, values)) or (
                    values == previous_call and min(delta) >= 0):
                values = delta
    elif total:
        values = total
        if previous and all(a >= b for a, b in zip(total, previous)):
            values = tuple(a - b for a, b in zip(total, previous))
    else:
        return None, previous
    inp, cached, written, out, reasoning = values
    if not inp + out:
        return None, total or previous
    cached = min(cached, inp)
    written = min(written, inp - cached)
    return [inp - cached - written, cached, written, out, min(reasoning, out)], total or previous


# Avoid decoding entire tool outputs, images or messages. Only the small event header is inspected.
_HEADER = re.compile(rb'"type"\s*:\s*"(session_meta|turn_context|event_msg)"')
_TOKEN = re.compile(rb'"type"\s*:\s*"token_count"')


def read_part(path, stat, old, counters):
    zipped = path.suffix == '.zst'
    sid = parent = cwd = model = ''
    prev = previous_call = None
    interleaved = False
    seq = pos = malformed = 0
    events = []
    tail = ''
    with path.open('rb') as raw:
        if not zipped and old and stat.st_size > old['size'] and old['pos'] and (
                fingerprint(raw, old['pos']) == old['tail']):
            sid, parent, cwd, model, seq, pos, malformed = (
                old[k] for k in ('sid', 'parent', 'cwd', 'model', 'seq', 'pos', 'malformed'))
            state = json.loads(old['prev'])
            prev = tuple(state['total'] or ()) or None
            previous_call = tuple(state['call'] or ()) or None
            interleaved = state['mixed']
            events = json.loads(zlib.decompress(old['events']))
            counters['appended'] += 1
        else:
            counters['rebuilt'] += 1
        raw.seek(pos)
        counters['bytes'] += stat.st_size - pos
        if zipped:
            stream = io.BufferedReader(zstd.ZstdDecompressor().stream_reader(
                raw, read_across_frames=True, closefd=False), buffer_size=256 * 1024)
        else:
            stream = raw
        # Limit per-line memory even for embedded media. Oversized lines are skipped in chunks.
        while line := stream.readline(2**20):
            oversized = False
            consumed = len(line)
            while not line.endswith(b'\n') and len(line) == 2**20:
                oversized = True
                line = stream.readline(2**20)
                consumed += len(line)
            if not zipped and not line.endswith(b'\n'):
                break  # writer has not finished this record
            pos += consumed
            if oversized:
                continue
            head = line[:240]
            match = _HEADER.search(head)
            if not match:
                continue
            kind = match[1]
            if kind == b'event_msg' and not _TOKEN.search(head):
                continue
            try:
                obj = json.loads(line)
                p = obj['payload']
                if obj['type'] == 'session_meta' and not sid:
                    # A continuation can have a different filename. A fork may contain its parent's metadata.
                    sid = p['id']
                    cwd = p.get('cwd') or ''
                    parent = p.get('forked_from_id') or p.get('parent_thread_id') or ''
                    seq = obj.get('ordinal') or 0
                elif obj['type'] == 'turn_context':
                    model = p.get('model') or model
                elif obj['type'] == 'event_msg' and p.get('type') == 'token_count' and p.get('info'):
                    values, new = usage(p['info'], prev, previous_call, interleaved)
                    if prev and new and new[0] + new[3] < prev[0] + prev[3]:
                        interleaved = True
                    previous_call = counts(p['info'].get('last_token_usage') or {})
                    if values:
                        day = datetime.fromisoformat(obj['timestamp']).astimezone().date().isoformat()
                        # Match a copied record even if a fork stamped a new time on the original.
                        key = list(new) if p['info'].get('total_token_usage') else [obj['timestamp']]
                        events.append([day, model, key, values])
                    prev = new
            except (TypeError, KeyError, ValueError, AttributeError, OverflowError):
                malformed += 1
        if zipped:
            stream.close()
        else:
            tail = fingerprint(raw, pos)
    if not sid:
        m = re.search(r'([0-9a-fA-F-]{36})\.jsonl', path.name)
        sid = m[1] if m else path.name.split('.jsonl')[0]
    blob = zlib.compress(json.dumps(events, separators=(',', ':')).encode(), 1)
    return (str(path), sid, parent, cwd, seq, stat.st_mtime_ns, stat.st_size, pos, tail, model,
            json.dumps(dict(total=prev, call=previous_call, mixed=interleaved)),
            blob, malformed, int('archived_sessions' in path.parts))


def records(db, sid):
    for part, in db.execute('SELECT events FROM parts WHERE sid=? ORDER BY seq,file', (sid,)):
        for day, model, key, values in json.loads(zlib.decompress(part)):
            yield day, model, (tuple(key), tuple(values)), values


def aggregate(db, sid, parent):
    seen = set()
    while parent and parent != sid and parent not in seen:
        seen.add(parent)
        seen.update(e[2] for e in records(db, parent))
        row = db.execute('SELECT parent FROM parts WHERE sid=? LIMIT 1', (parent,)).fetchone()
        parent = row[0] if row else ''
    totals = defaultdict(lambda: [0] * 6)
    last_model = ''
    for day, model, key, values in records(db, sid):
        last_model = model or last_model
        if key in seen:
            continue
        seen.add(key)
        target = totals[day, last_model]
        for i, n in enumerate(values):
            target[i] += n
        target[-1] += 1
    db.execute('DELETE FROM daily WHERE sid=?', (sid,))
    db.executemany('INSERT INTO daily VALUES(?,?,?,?,?,?,?,?,?)',
                   ((sid, day, model, *values) for (day, model), values in totals.items()))


def sync(db, home, rebuild=False):
    start = time.perf_counter()
    counters = dict(rebuilt=0, appended=0, bytes=0, errors=0)
    with db:
        db.execute('BEGIN IMMEDIATE')
        if rebuild:
            db.execute('DELETE FROM parts')
            db.execute('DELETE FROM daily')
        files = {r['file']: r for r in db.execute('SELECT file,modified,size,sid FROM parts')}
        dirty = set()
        for entry in discover(home):
            old = files.pop(entry.path, None)
            try:
                stat = entry.stat()
                if old and stat.st_mtime_ns == old['modified'] and stat.st_size == old['size']:
                    continue
                if old:
                    old = db.execute('SELECT * FROM parts WHERE file=?', (entry.path,)).fetchone()
                part = read_part(Path(entry.path), stat, old, counters)
                db.execute('INSERT OR REPLACE INTO parts VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?)', part)
                dirty.add(part[1])
                if old:
                    dirty.add(old['sid'])
            except (OSError, zstd.ZstdError, zlib.error):
                counters['errors'] += 1
        for key, old in files.items():
            db.execute('DELETE FROM parts WHERE file=?', (key,))
            dirty.add(old['sid'])
        if dirty:
            parents = dict(db.execute("SELECT sid,max(parent) FROM parts GROUP BY sid"))
            # Revisit descendants when their source segments are replaced or moved.
            pending = list(dirty)
            while pending:
                item = pending.pop()
                for (child,) in db.execute('SELECT DISTINCT sid FROM parts WHERE parent=?', (item,)):
                    if child not in dirty:
                        dirty.add(child)
                        pending.append(child)
            for sid in dirty:
                aggregate(db, sid, parents.get(sid))
        counters['files'], counters['malformed'] = db.execute(
            'SELECT count(*),coalesce(sum(malformed),0) FROM parts').fetchone()
    counters['ms'] = round((time.perf_counter() - start) * 1000, 1)
    return counters
