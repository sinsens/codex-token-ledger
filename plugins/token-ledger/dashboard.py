"""An ephemeral, loopback-only dashboard with a per-launch capability."""
import json
import os
import secrets
import sqlite3
import subprocess
import time
import webbrowser
from contextlib import closing
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from threading import Lock

from indexer import connect
from hover import read_theme

ASSETS = {'/': ('index.html', 'text/html'), '/ui.js': ('ui.js', 'text/javascript'),
          '/ui.css': ('ui.css', 'text/css'), '/mark.svg': ('mark.svg', 'image/svg+xml')}


def hover_control(change):
    if change == {'action': 'hover-status'}:
        action = 'Status'
    elif change == {'action': 'hover-restart'}:
        action = 'Restart'
    elif set(change) == {'action', 'value'} and change['action'] == 'hover' and type(change['value']) is bool:
        action = 'Enable' if change['value'] else 'Disable'
    else:
        raise ValueError('无效的悬浮设置')
    root = Path(os.environ['LOCALAPPDATA']) / 'CodexTokenLedger'
    shell = Path(os.environ['ProgramFiles']) / 'PowerShell' / '7' / 'pwsh.exe'
    try:
        raw = subprocess.run(
            [str(shell) if shell.is_file() else 'pwsh.exe', '-NoProfile', '-NonInteractive', '-File', str(root / 'hover.ps1'),
             '-Action', action, '-Json'], cwd=root, capture_output=True,
            timeout=20, check=True, creationflags=subprocess.CREATE_NO_WINDOW)
        status = json.loads(raw.stdout)
    except (subprocess.SubprocessError, ValueError) as exc:
        raise OSError('无法更新悬浮提示') from exc
    desktop = read_theme(Path(os.getenv('CODEX_HOME') or Path.home() / '.codex'))
    return dict(enabled=status['Autostart'], running=bool(status['ProcessId']), blocked=status['Blocked'],
                paused=desktop.get('disabled', False))


def serve(data, snapshot, setting, opener=webbrowser.open, ttl=180, control=None):
    token = secrets.token_urlsafe(32)
    lock = Lock()
    last = time.monotonic()

    class Handler(BaseHTTPRequestHandler):
        timeout = 8

        def log_message(self, *args):
            pass

        def send(self, status, content=b'', mime='application/json'):
            self.send_response(status)
            self.send_header('Content-Type', mime + '; charset=utf-8')
            self.send_header('Content-Length', str(len(content)))
            self.send_header('Cache-Control', 'no-store')
            self.send_header('Referrer-Policy', 'no-referrer')
            self.send_header('X-Content-Type-Options', 'nosniff')
            self.send_header('Content-Security-Policy', "default-src 'self'; style-src 'self' 'unsafe-inline'; "
                             "base-uri 'none'; frame-ancestors 'none'; form-action 'none'; object-src 'none'")
            self.end_headers()
            self.wfile.write(content)

        def do_GET(self):
            if self.headers.get('Host') != host or self.path not in ASSETS:
                return self.send(404)
            name, mime = ASSETS[self.path]
            self.send(200, (Path(__file__).parent / 'web' / name).read_bytes(), mime)

        def do_POST(self):
            nonlocal last
            if (self.path != '/api' or self.headers.get('Host') != host or
                    self.headers.get('Origin') != 'http://' + host or
                    not secrets.compare_digest(self.headers.get('X-Ledger', '').encode(), token.encode())):
                return self.send(403)
            try:
                size = int(self.headers.get('Content-Length', '0'))
                if not 0 < size < 4096:
                    return self.send(400)
                change = json.loads(self.rfile.read(size))
                if not isinstance(change, dict):
                    return self.send(400)
                last = time.monotonic()
                if change == {'action': 'ping'}:
                    return self.send(204)
                if change.get('action') in ('hover', 'hover-status', 'hover-restart'):
                    if control is None:
                        return self.send(404)
                    with lock:
                        state = control(change)
                    return self.send(200, json.dumps(state).encode())
                with lock, closing(connect(data)) as db:
                    if change != {'action': 'get'}:
                        setting(db, change)
                        if change.get('action') == 'compact':
                            (data / 'units.changed').touch()
                    result = snapshot(db)
                    last = time.monotonic()
                self.send(200, json.dumps(result, ensure_ascii=False).encode())
            except (ValueError, TypeError, RecursionError):
                self.send(400)
            except (sqlite3.Error, OSError):
                self.send(503)

    with ThreadingHTTPServer(('127.0.0.1', 0), Handler) as srv:
        host = '127.0.0.1:' + str(srv.server_port)
        srv.timeout = min(3, ttl)
        if opener('http://' + host + '/#' + token) is False:
            raise OSError('无法打开默认浏览器')
        while lock.locked() or time.monotonic() - last < ttl:
            srv.handle_request()
