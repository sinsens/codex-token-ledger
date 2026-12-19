import json
import sqlite3
import sys
import tempfile
import unittest
from contextlib import closing
from datetime import datetime
from pathlib import Path

import zstandard

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'plugins' / 'token-ledger'))
import ledger
import indexer
import hover


def line(kind, when='2026-10-05', **p):
    return (json.dumps({'timestamp': when+'T12:00:00Z', 'type': kind, 'payload': p})+'\n').encode()


def meta(sid, cwd=r'\\?\D:\dev\alpha', parent='', ordinal=0):
    return line('session_meta', id=sid, cwd=cwd, forked_from_id=parent)


def turn(name):
    return line('turn_context', model=name)


def usage(n=1, day='2026-10-05', per=1, last=True):
    def counts(m):
        return dict(input_tokens=m*100, output_tokens=20*m, cached_input_tokens=70*m,
                    cache_write_input_tokens=m*10, reasoning_output_tokens=8*m, total_tokens=120*m)
    info = dict(total_token_usage=counts(n))
    if last:
        info['last_token_usage'] = counts(per)
    return line('event_msg', day, type='token_count', info=info)


def mock_price(path):
    with closing(sqlite3.connect(path)) as cc, cc:
        cc.execute('CREATE TABLE model_pricing (model_id,input_cost_per_million,'
                   'cache_read_cost_per_million,cache_creation_cost_per_million,output_cost_per_million)')
        cc.execute("INSERT INTO model_pricing VALUES('one',2,0.5,3,10)")


class Tests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.home = Path(temp.name)
        self.db = indexer.connect(self.home/'cache')
        self.addCleanup(self.db.close)
        self.cc = self.home/'prices.db'
        mock_price(self.cc)
        self.sessions = self.home/'sessions'
        self.sessions.mkdir()
        self.file = self.sessions/'one.jsonl'
        self.file.write_bytes(meta('a')+turn('one')+usage()+usage())

    def report(self, rebuild=False):
        return ledger.snapshot(self.db, self.home, self.cc, rebuild)

    def test_incremental_and_model_switch(self):
        data = self.report()
        r, = data['rows']
        self.assertEqual([r[k] for k in ledger.FIELDS], [20,70,10,20,8,1])
        self.assertEqual(r['total'],120)
        self.assertAlmostEqual(r['cost'],.000305)
        self.assertEqual(self.report()['stats']['bytes'],0)
        with self.file.open('ab') as f:
            f.write(turn('two')+usage(2,'2026-10-06')[:-1])
        self.assertEqual(len(self.report()['rows']),1)
        with self.file.open('ab') as f:
            f.write(b'\n')
        data = self.report()
        self.assertEqual(data['stats']['appended'],1)
        self.assertIsNone(data['rows'][1]['cost'])
        self.assertEqual([r['model'] for r in data['rows']],['one','two'])
        self.assertEqual(data['rows'], self.report(True)['rows'])

    def test_hover_totals(self):
        (self.sessions/'b.jsonl').write_bytes(meta('b')+turn('one')+usage(2, per=2))
        data = self.report()
        data['sessions']['b']['archived'] = True
        entries = {r['kind']:r for r in hover.build(data)}
        self.assertEqual(entries['session']['total'], 120)
        self.assertEqual(entries['project']['total'], 360)
        self.assertEqual(entries['project']['count'], 2)
        self.assertEqual(entries['project']['values'], [60,210,30,60])
        self.assertEqual(entries['project']['price'], '< $0.01')
        self.cc.unlink()
        self.assertTrue(all(e['price']=='部分未定价' for e in hover.build(self.report())))

    def test_display_units(self):
        before=self.report()
        self.assertTrue(before['compact'])
        self.assertTrue(all(r['compact'] for r in hover.build(before)))
        ledger.setting(self.db,dict(action='compact',value=False))
        after=self.report(True)
        self.assertFalse(after['compact'])
        self.assertFalse(any(r['compact'] for r in hover.build(after)))
        self.assertEqual(before['rows'],after['rows'])
        with self.assertRaises(ValueError):
            ledger.setting(self.db,dict(action='compact',value='false'))
        ledger.setting(self.db,dict(action='compact',value=True))
        self.assertTrue(self.report()['compact'])

    def test_truncate_rewrite_and_archive(self):
        self.report()
        self.file.write_bytes(meta('a')+turn('two')+usage())
        self.assertEqual(self.report()['rows'][0]['model'],'two')
        self.file.write_bytes(meta('a')+turn('one')+usage()+usage(2)+usage(3))
        self.assertEqual(self.report()['rows'][0]['total'],360)
        folder = self.home/'archived_sessions'
        folder.mkdir()
        (folder/'copy.jsonl.zst').write_bytes(zstandard.ZstdCompressor().compress(self.file.read_bytes()))
        self.assertEqual(self.report()['rows'][0]['total'],360)
        self.file.unlink()
        data = self.report()
        self.assertTrue(data['sessions']['a']['archived'])
        self.assertEqual(data['rows'][0]['total'],360)

    def test_continuation_and_fork(self):
        (self.sessions/'b.jsonl').write_bytes(meta('a')+turn('one')+usage()+usage(2))
        (self.sessions/'c.jsonl').write_bytes(meta('b',parent='a')+meta('a')+turn('one')+usage()+usage(2)+usage(3))
        self.assertEqual([(r['sid'],r['total']) for r in self.report()['rows']], [('a',240),('b',120)])

    def test_resets_gap_and_no_last(self):
        self.file.write_bytes(meta('a')+turn('one')+usage()+usage(3)+usage(4,last=False)+usage(0)
                              +usage(1,'2026-10-06',last=False))
        self.assertEqual(sum(r['total'] for r in self.report()['rows']),600)

    def test_settings(self):
        data=self.report()
        ledger.setting(self.db,dict(action='pin',sid='a',value=True))
        ledger.setting(self.db,dict(action='rate',model='one',value=[0,0,0,5]))
        ledger.setting(self.db,dict(action='view',value='session'))
        ledger.setting(self.db,dict(action='only',value=True))
        data=self.report(True)
        self.assertEqual(data['view'],'session')
        self.assertTrue(data['only'])
        self.assertTrue(data['sessions']['a']['pin'])
        self.assertAlmostEqual(data['rows'][0]['cost'],.0001)
        ledger.setting(self.db,dict(action='rate',model='one',value=None))
        self.assertAlmostEqual(self.report()['rows'][0]['cost'],.000305)
        for bad in ([1,2,3], [1,-1,3,4], [0,0,float('nan'),1], [0,1,2,False]):
            with self.assertRaises(ValueError):
                ledger.setting(self.db,dict(action='rate',model='one',value=bad))
        with closing(sqlite3.connect(self.cc)) as cc,cc:
            cc.execute('UPDATE model_pricing SET output_cost_per_million=20')
        self.assertAlmostEqual(self.report()['rows'][0]['cost'],.000505)
        self.cc.unlink()
        self.assertIsNone(self.report()['rows'][0]['cost'])

    def test_project_and_bad_record(self):
        self.file.write_bytes(meta('a')+b'{"type":"event_msg","payload":{"type":"token_count",BAD\n'
                              +turn('one')+usage())
        self.assertEqual(self.report()['stats']['malformed'],1)
        roots = [(r'd:\dev\alpha','A'),(r'd:\dev','B')]
        self.assertEqual(indexer.project_for(r'\\?\D:\DEV\alpha\work',roots),'A')
        self.assertEqual(indexer.project_for(r'D:\dev\alphabet',roots),'B')
        self.assertEqual(indexer.project_for(r'E:\dev\alpha',roots),r'e:\dev\alpha')

    def test_empty_indexed_session_and_missing_log(self):
        with closing(sqlite3.connect(self.home/'state_5.sqlite')) as db,db:
            db.execute('CREATE TABLE threads(id,name,created_at,cwd,tokens_used)')
            db.executemany("INSERT INTO threads VALUES(?,?,?,?,?)", [
                ('empty','new',1700000000,'D:\\dev',0),
                ('missing','missing',1700000000,'D:\\dev',300)])
        data = self.report()
        self.assertEqual(data['stats']['missing'], 1)
        self.assertEqual([(r['sid'],r['total']) for r in data['rows']], [('empty',0),('a',120)])

    def test_live_tail_and_large_media(self):
        self.file.write_bytes(meta('a') + turn('one') + b'X' * (3 * 1024**2) + b'\n' + usage())
        self.assertEqual(self.report()['rows'][0]['total'], 120)
        with self.file.open('ab') as f:
            f.write(usage(2))
        result = self.report()
        self.assertLess(result['stats']['bytes'], 1024)
        self.assertEqual(result['rows'][0]['total'], 240)


if __name__=='__main__':
    unittest.main()
