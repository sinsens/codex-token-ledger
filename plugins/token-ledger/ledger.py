"""Local Codex token reports, price settings and dashboard entry point."""
from __future__ import annotations

import argparse
import json
import math
import ntpath
import os
import sqlite3
import sys
from collections import defaultdict
from contextlib import closing
from datetime import date, datetime
from pathlib import Path

from indexer import clean_path, connect, metadata, path_key, project_for, readonly, sync

HOME = Path(os.getenv('CODEX_HOME') or Path.home() / '.codex').resolve()
DATA = Path(os.getenv('TOKEN_LEDGER_DATA') or Path(os.environ.get('LOCALAPPDATA', Path.home())) /
            'CodexTokenLedger' / 'data')
PRICE_DB = Path.home() / '.cc-switch' / 'cc-switch.db'
VIEWS = ('project', 'session', 'day', 'model')
FIELDS = ('normal', 'cached', 'written', 'output', 'reasoning', 'requests')


def valid_prices(values):
    if not isinstance(values, (tuple, list)) or len(values) != 4:
        raise ValueError('需要填写四项单价')
    if any(type(x) not in (int, float) or not 0 <= x <= 1e8 or not math.isfinite(x) for x in values):
        raise ValueError('单价须为非负数，最高为一亿美元')
    return list(values)


def auto_prices(path):
    rates = {}
    try:
        with closing(readonly(path)) as prices:
            for model, *row in prices.execute("""
                SELECT model_id,input_cost_per_million,cache_read_cost_per_million,
                       cache_creation_cost_per_million,output_cost_per_million FROM model_pricing
            """):
                try:
                    rates[model] = valid_prices(list(map(float, row)))
                except (ValueError, TypeError):
                    continue
        return rates
    except (OSError, sqlite3.Error):
        return {}


def setting(db, change):
    if not isinstance(change, dict):
        raise ValueError('无效操作')
    action = change.get('action')
    value = change.get('value')
    with db:
        if action == 'rate':
            model = change.get('model')
            if not isinstance(model, str) or not model.strip() or len(model) > 200:
                raise ValueError('请填写模型名称')
            model = model.strip()
            if value is None:
                db.execute('DELETE FROM rates WHERE model=?', (model,))
            else:
                db.execute('INSERT OR REPLACE INTO rates VALUES(?,?)',
                           (model, json.dumps(valid_prices(value))))
        elif action == 'view' and value in VIEWS:
            db.execute("INSERT OR REPLACE INTO options VALUES('view',?)", (value,))
        elif action in ('only', 'compact') and type(value) is bool:
            db.execute("INSERT OR REPLACE INTO options VALUES(?,?)", (action, '1' if value else '0'))
        elif action == 'pin' and type(value) is bool:
            sid = change.get('sid')
            if not isinstance(sid, str) or not 0 < len(sid) <= 128:
                raise ValueError('找不到会话')
            db.execute('INSERT OR IGNORE INTO pins VALUES(?)' if value else
                       'DELETE FROM pins WHERE sid=?', (sid,))
        else:
            raise ValueError('无效操作')


def snapshot(db, home=HOME, price_db=PRICE_DB, rebuild=False, hover=False):
    stats = sync(db, home, rebuild)
    threads, names, projects, roots = metadata(home, hover)
    auto = auto_prices(price_db)
    manual = {k: json.loads(v) for k, v in db.execute('SELECT * FROM rates')}
    rates = {**auto, **manual}
    pins = {r[0] for r in db.execute('SELECT sid FROM pins')}
    settings = dict(db.execute('SELECT * FROM options'))
    sessions, rows, models = {}, [], set(manual)
    folders = {}
    paths = {s: (c, a, p) for s, c, a, p in db.execute(
        'SELECT sid,max(cwd),max(archived),max(parent) FROM parts GROUP BY sid')}
    stats['missing'] = 0
    for sid in sorted(paths.keys() | threads.keys()):
        cwd, archived, parent = paths.get(sid, ('', False, ''))
        meta = threads.get(sid, {})
        if sid not in threads and not cwd and not db.execute(
                'SELECT 1 FROM daily WHERE sid=? LIMIT 1', (sid,)).fetchone():
            continue
        path = clean_path(cwd or meta.get('cwd'))
        pid = meta.get('project_id')
        if pid not in projects:
            pid = project_for(path, roots)
        name, root = projects.get(pid, (ntpath.basename(path) or path or '未归类', path))
        folders[pid] = [name, root]
        title = meta.get('name') or names.get(sid) or meta.get('label') or meta.get('agent_nickname') or ''
        title = ' '.join(title.split())[:100]
        sessions[sid] = dict(project=pid, name=title or '会话 ' + sid[:12], pin=sid in pins,
                             archived=bool(archived or meta.get('archived')), fork=bool(parent))
        if hover:
            activity = (meta.get('recency_at_ms') or (meta.get('recency_at') or 0) * 1000 or
                        meta.get('updated_at_ms') or (meta.get('updated_at') or 0) * 1000)
            sessions[sid].update(activity=activity, aliases=meta.get('aliases'),
                                 projectless=bool(meta.get('projectless')),
                                 agent=bool(meta.get('agent_nickname')))
    active = set()
    for sid, day, model, *counts in db.execute('SELECT * FROM daily ORDER BY day,sid,model'):
        active.add(sid)
        model = model or threads.get(sid, {}).get('model') or '未知模型'
        models.add(model)
        price = rates.get(model)
        cost = math.fsum(n * r for n, r in zip(counts[:4], price)) / 1_000_000 if price else None
        rows.append(dict(sid=sid, day=day, model=model, total=sum(counts[:4]), cost=cost,
                         **dict(zip(FIELDS, counts))))
    for sid in sessions.keys() - active:
        meta = threads.get(sid, {})
        if sid not in paths and meta.get('tokens_used'):
            stats['missing'] += 1
            continue
        if meta.get('created_at'):
            day = datetime.fromtimestamp(meta['created_at']).date().isoformat()
            rows.append(dict(sid=sid, day=day, model=meta.get('model') or '未使用模型',
                             total=0, cost=0, **dict.fromkeys(FIELDS, 0)))
    rows.sort(key=lambda r: (r['day'], r['sid']))
    if hover:
        folders.update(projects)
    return dict(stats=stats, sessions=sessions, projects=folders, rows=rows,
                desktopProjects=list(projects) if hover else [],
                rates={m: dict(auto=auto.get(m), manual=manual.get(m)) for m in sorted(models)},
                autoCount=len(auto), view=settings.get('view', 'project'), only=settings.get('only') == '1',
                compact=settings.get('compact', '1') == '1',
                today=date.today().isoformat(),
                updated=datetime.now().strftime('%H:%M:%S'))


def report(data, args):
    totals = defaultdict(int)
    groups = defaultdict(lambda: defaultdict(int))
    missing, sessions = set(), set()
    if args.current:
        if not os.environ.get('CODEX_THREAD_ID'):
            raise ValueError('当前环境没有 Codex 会话 ID')
        args.session = os.environ['CODEX_THREAD_ID']
    if args.cwd:
        here = path_key(clean_path(str(Path.cwd())))
        matching = [path_key(p[1]) for p in data['projects'].values() if p[1] and
                    (here == path_key(p[1]) or here.startswith(path_key(p[1]).rstrip('\\/') + os.sep))]
        current_root = max(matching, key=len, default=None)
    for row in data['rows']:
        sid = row['sid']
        session = data['sessions'][sid]
        pid = session['project']
        title, path = data['projects'][pid]
        if args.project and args.project.casefold() not in (title + '\n' + path).casefold():
            continue
        if args.cwd and path_key(path) != current_root:
            continue
        if args.session and not (sid.startswith(args.session) or args.session.casefold() in session['name'].casefold()):
            continue
        if args.model and args.model != row['model']:
            continue
        if not args.start <= row['day'] <= args.end:
            continue
        sessions.add(sid)
        key = {'project': pid, 'day': row['day'], 'model': row['model'], 'session': sid}[args.group]
        group = groups[key]
        if args.group == 'project':
            group.update(name=title, path=path)
        elif args.group == 'session':
            group.update(name=session['name'], project=title)
        if row['cost'] is None:
            missing.add(row['model'])
        for agg in (totals, group):
            for k in (*FIELDS, 'total'):
                agg[k] += row[k]
            agg['usd'] += row['cost'] or 0
            agg['unpriced'] += row['total'] if row['cost'] is None else 0
    for agg in [totals, *groups.values()]:
        agg['usd'] = None if agg['unpriced'] == agg['total'] and agg['total'] else round(agg['usd'], 8)
    keys = sorted(groups, reverse=True, key=None if args.group == 'day' else lambda k: groups[k]['total'])
    return dict(totals=dict(totals), session_count=len(sessions), missing_models=sorted(missing),
                group_count=len(groups), group_by=args.group,
                results=[dict(key=k, **groups[k]) for k in keys[:args.limit]], sync=data['stats'])


def main():
    parser = argparse.ArgumentParser(description='Codex 用量账本')
    parser.add_argument('--open', action='store_true', help='打开本地面板')
    parser.add_argument('--rebuild', action='store_true', help='重建历史索引，保留价格和显示设置')
    parser.add_argument('--group', choices=VIEWS, default='project')
    parser.add_argument('--start', type=lambda x: date.fromisoformat(x).isoformat(), default='0001-01-01')
    parser.add_argument('--end', type=lambda x: date.fromisoformat(x).isoformat(), default='9999-12-31')
    parser.add_argument('--limit', type=int, default=20)
    parser.add_argument('--model')
    parser.add_argument('--session')
    parser.add_argument('--current', action='store_true')
    parser.add_argument('--project')
    parser.add_argument('--cwd', action='store_true')
    args = parser.parse_args()
    if args.open:
        from dashboard import serve, hover_control
        serve(DATA, snapshot, setting, control=hover_control if os.name == 'nt' else None)
        return
    if args.end < args.start or args.limit < 0:
        parser.error('请核对起止日期和条数')
    if sys.stdout:
        sys.stdout.reconfigure(encoding='utf-8')
    with closing(connect(DATA)) as db:
        try:
            data = snapshot(db, rebuild=args.rebuild)
            print(json.dumps(report(data, args), ensure_ascii=False))
        except ValueError as e:
            parser.error(str(e))


if __name__ == '__main__':
    main()
