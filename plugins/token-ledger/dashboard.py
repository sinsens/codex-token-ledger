"""An ephemeral, loopback-only dashboard with a per-launch capability."""
import json
import secrets
import sqlite3
import time
import webbrowser
from contextlib import closing
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from threading import Lock

from indexer import connect

ASSETS = {'/': ('index.html', 'text/html'), '/ui.js': ('ui.js', 'text/javascript'),
          '/ui.css': ('ui.css', 'text/css'), '/mark.svg': ('mark.svg', 'image/svg+xml')}


def serve(data, snapshot, setting, opener=webbrowser.open, ttl=180):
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
                last = time.monotonic()
                if change == {'action': 'ping'}:
                    return self.send(204)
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
