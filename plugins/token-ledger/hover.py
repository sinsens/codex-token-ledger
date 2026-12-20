"""Produce a compact in-memory lookup table for the local Windows tooltip."""
from collections import defaultdict
from contextlib import closing
import json
import math
import sys


def read_theme(home, strict=False):
    """Return the plugin switch and desktop colors, never the full config."""
    import re
    import tomllib

    try:
        config = tomllib.loads((home / 'config.toml').read_text(encoding='utf-8-sig'))
    except (OSError, ValueError, RecursionError):
        if strict:
            raise
        return {}
    plugins = config.get('plugins')
    entry = plugins.get('token-ledger@lumin-local') if isinstance(plugins, dict) else None
    theme = {'disabled': True} if isinstance(entry, dict) and entry.get('enabled') is False else {}
    desktop = config.get('desktop')
    if not isinstance(desktop, dict):
        return theme
    mode = desktop.get('appearanceTheme')
    theme['mode'] = mode if mode in ('dark', 'light') else 'system'
    for variant in ('dark', 'light'):
        colors = desktop.get('appearance' + variant.title() + 'ChromeTheme')
        if isinstance(colors, dict):
            theme[variant] = {key: colors[key] for key in ('surface', 'ink', 'accent')
                              if isinstance(colors.get(key), str)
                              and re.fullmatch(r'#[0-9a-fA-F]{6}', colors[key])}
    return theme


def build(data):
    partial = any(data['stats'].get(k) for k in ('missing', 'errors', 'malformed'))
    groups = defaultdict(list)
    for row in data['rows']:
        sid = row['sid']
        groups['session', sid].append(row)
        groups['project', data['sessions'][sid]['project']].append(row)
    desktop = set(data.get('desktopProjects', []))
    for pid in desktop:
        groups.setdefault(('project', pid), [])

    result = []
    for (kind, ident), rows in groups.items():
        project = path = ''
        aliases = None
        if kind == 'session':
            session = data['sessions'][ident]
            if session['archived']:
                continue
            name = session['name']
            aliases = session.get('aliases')
            if session['project'] in desktop and not session.get('projectless'):
                project = data['projects'][session['project']][0]
        else:
            if ident == 'unknown':
                continue
            name, path = data['projects'][ident]
        members = [data['sessions'][sid] for sid in {r['sid'] for r in rows}]
        activity = max((s.get('activity', 0) for s in members), default=0)
        missing = any(r['cost'] is None for r in rows)
        cost = math.fsum(r['cost'] or 0 for r in rows)
        price = '部分未定价' if missing else (
            '< $0.01' if 0 < cost < .005 else '$' + format(cost, ',.2f'))
        counts = [sum(r[k] for r in rows) for k in ('normal', 'cached', 'written', 'output')]
        result.append(dict(kind=kind, name=name, count=len(members), project=project, path=path,
                           active=sum(not s['archived'] and not s.get('agent') and not s.get('projectless')
                                      for s in members),
                           activity=activity, desktop=kind=='project' and ident in desktop, aliases=aliases,
                           total=sum(counts), values=counts, price=price, compact=data['compact'], partial=partial))
    return result


if __name__ == '__main__':
    if sys.argv[1:] == ['--theme']:
        import os
        from pathlib import Path

        try:
            print(json.dumps(read_theme(Path(os.getenv('CODEX_HOME') or Path.home() / '.codex'), strict=True)))
        except (OSError, ValueError, RecursionError):
            sys.exit(1)
        sys.exit()

    import ledger
    with closing(ledger.connect(ledger.DATA)) as db:
        data = ledger.snapshot(db, hover=True)
        print(json.dumps(build(data), ensure_ascii=True, separators=(',', ':')))
