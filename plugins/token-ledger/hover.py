"""Produce a compact in-memory lookup table for the local Windows tooltip."""
from collections import defaultdict
from contextlib import closing
import json
import math
import sys

import ledger


def build(data):
    groups = defaultdict(list)
    for row in data['rows']:
        sid = row['sid']
        groups['session', sid].append(row)
        groups['project', data['sessions'][sid]['project']].append(row)

    result = []
    for (kind, ident), rows in groups.items():
        if kind == 'session':
            session = data['sessions'][ident]
            if session['archived']:
                continue
            name = session['name']
        else:
            name = data['projects'][ident][0]
        missing = any(r['cost'] is None for r in rows)
        cost = math.fsum(r['cost'] or 0 for r in rows)
        price = '部分未定价' if missing else (
            '< $0.01' if 0 < cost < .005 else '$' + format(cost, ',.2f'))
        counts = [sum(r[k] for r in rows) for k in ('normal', 'cached', 'written', 'output')]
        result.append(dict(kind=kind, name=name, count=len({r['sid'] for r in rows}),
                           total=sum(counts), values=counts, price=price, compact=data['compact']))
    return result


if __name__ == '__main__':
    with closing(ledger.connect(ledger.DATA)) as db:
        data = ledger.snapshot(db)
        if any(data['stats'][k] for k in ('missing', 'errors', 'malformed')):
            sys.exit(2)
        print(json.dumps(build(data), ensure_ascii=True, separators=(',', ':')))
