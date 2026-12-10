"""Offline portability contract; no real account, Steam call or production data."""
import copy
import json
from pathlib import Path
import sqlite3
import tempfile
import unittest

from ze_leaderboards.catalog import (
    CatalogIsolationPolicy,
    CatalogStore,
    ChannelDeploymentBinding,
)
from ze_leaderboards.common import AuthenticationRejected, Rejected, WriteNotSent
from ze_leaderboards.core import RunService
from ze_leaderboards.steam import SteamPublisher


class StageGame(RunService):
    """Independent synthetic game: its score rule is deliberately not POB's."""
    @staticmethod
    def validate_policies(config):
        result = {}
        for policy in config['profiles']:
            if policy['mode'] != 'stages' or policy['pointsPerStage'] <= 0:
                raise ValueError('Explicit game scoring policy required')
            result[policy['board']] = copy.deepcopy(policy)
        return result

    def _apply_progress(self, db, row, body, policy):
        index, room, kind, elapsed = (body[k] for k in ('roomIndex', 'room', 'kind', 'battleMs'))
        if room not in policy['rooms'] or elapsed < row['battle_ms'] or elapsed > (self.clock()-row['started'])*1000+2000:
            raise Rejected('progress_invalid', 403)
        cleared, state, score = row['cleared'], 'active', None
        if kind == 'enter':
            if index != row['room_index']+1 or (row['room_index'] and not cleared):
                raise Rejected('room_sequence_invalid', 403)
            cleared = 0
        else:
            if index != row['room_index'] or room != row['room']:
                raise Rejected('room_mismatch', 403)
            if kind == 'clear':
                if cleared:
                    raise Rejected('clear_invalid', 403)
                cleared = 1
            elif kind == 'finish':
                if not cleared:
                    raise Rejected('completion_invalid', 403)
                state, score = 'ready', index*policy['pointsPerStage']
            else:
                state = 'revoked'
        return cleared, state, score, policy, {'findings': []}


class Sink:
    def __init__(self):
        self.writes = []
        self.failure = None

    def set_score(self, policy, subject, score):
        if self.failure:
            raise self.failure
        self.writes.append((policy['targetBoard'], subject, score))


class PortabilityTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix='ze-ranked-contract-')
        self.addCleanup(self.temp.cleanup)
        self.clock = 1700000000
        self.sink = Sink()

    def make(self, game='another-game', key=b'isolated-other-game-signing-key-32-bytes', auth=None):
        config = {'enabled': True, 'profiles': [{
            'board': 'SeasonOne', 'targetBoard': game+'.ranked', 'boardId': 11,
            'mode': 'stages', 'pointsPerStage': 75, 'maxAgeSeconds': 3600, 'publish': True,
            'builds': ['one'], 'rules': ['stage-v1'], 'content': ['map-v1'], 'rooms': {'arena': True},
        }]}
        def verify(ticket):
            if ticket != 'verified-mobile-fixture':
                raise AuthenticationRejected()
            return 'mobile:fixture-player'
        return StageGame(str(Path(self.temp.name)/(game+'.sqlite3')), key, config,
                         self.sink, lambda: self.clock, authenticator=auth or verify)

    @staticmethod
    def request(**changes):
        return {'clientRunId': 'd'*32, 'board': 'SeasonOne', 'build': 'one',
                'rules': 'stage-v1', 'content': 'map-v1', 'seed': 'stage-seed',
                'ticket': 'verified-mobile-fixture', **changes}

    def event(self, service, receipt, kind, **changes):
        result = service.event(receipt['runId'], receipt['token'], {
            'sequence': receipt['sequence']+1, 'nonce': receipt['nonce'],
            'kind': kind, 'roomIndex': 1, 'room': 'arena', 'battleMs': 1000, **changes})
        result['token'] = receipt['token']
        return result

    def finished(self, service):
        receipt = service.start(self.request())
        receipt = self.event(service, receipt, 'enter')
        receipt = self.event(service, receipt, 'clear')
        finish = {'sequence': receipt['sequence']+1, 'nonce': receipt['nonce'],
                  'kind': 'finish', 'roomIndex': 1, 'room': 'arena', 'battleMs': 1000}
        return receipt, finish, service.event(receipt['runId'], receipt['token'], finish)

    def test_mobile_identity_and_non_steam_sink_can_finish_and_replay(self):
        service = self.make()
        receipt, finish, published = self.finished(service)
        self.assertEqual(('published', 75), (published['state'], published['score']))
        self.assertEqual([('another-game.ranked', 'mobile:fixture-player', 75)], self.sink.writes)
        self.assertEqual(published, service.event(receipt['runId'], receipt['token'], finish))
        self.assertEqual(1, len(self.sink.writes))

    def test_authentication_is_required_and_rejected_start_creates_no_run(self):
        service = self.make()
        with self.assertRaises(Rejected) as error:
            service.start(self.request(ticket='unverified'))
        self.assertEqual('invalid_ticket', error.exception.code)
        db = sqlite3.connect(service.db_path)
        try:
            self.assertEqual(0, db.execute('SELECT count(*) FROM runs').fetchone()[0])
        finally:
            db.close()

    def test_project_ledgers_and_signing_keys_do_not_share_receipts(self):
        one = self.make('first')
        two = self.make('second', key=b'separate-second-game-key-32-bytes!!!!')
        a, b = one.start(self.request()), two.start(self.request())
        self.assertNotEqual(a['runId'], b['runId'])
        with self.assertRaises(Rejected):
            two.status(a['runId'], a['token'])
        with self.assertRaises(Rejected):
            two.status(b['runId'], a['token'])
        self.assertEqual('active', one.status(a['runId'], a['token'])['state'])
        self.assertEqual('active', two.status(b['runId'], b['token'])['state'])

    def test_changed_start_and_progress_retry_are_still_rejected(self):
        service = self.make()
        receipt = service.start(self.request())
        self.assertEqual(receipt, service.start(self.request()))
        with self.assertRaises(Rejected):
            service.start(self.request(seed='different'))
        entered = self.event(service, receipt, 'enter')
        with self.assertRaises(Rejected):
            self.event(service, receipt, 'enter', battleMs=2000)
        self.assertEqual(1, entered['sequence'])

    def test_ambiguous_publication_is_preserved_without_blind_retry(self):
        self.sink.failure = OSError('synthetic lost acknowledgement')
        service = self.make()
        receipt, _, result = self.finished(service)
        self.assertEqual('unknown', result['state'])
        self.sink.failure = None
        self.assertEqual('unknown', service.status(receipt['runId'], receipt['token'])['state'])
        self.assertEqual([], self.sink.writes)

    def test_known_not_sent_publication_can_retry(self):
        self.sink.failure = WriteNotSent()
        service = self.make()
        receipt, _, result = self.finished(service)
        self.assertEqual('ready', result['state'])
        self.sink.failure = None
        self.assertEqual('published', service.status(receipt['runId'], receipt['token'])['state'])
        self.assertEqual(1, len(self.sink.writes))

    def test_steam_transport_uses_its_explicit_game_and_identity(self):
        path = Path(self.temp.name)/'synthetic-key'
        path.write_text('a'*32)
        transport = SteamPublisher(str(path), app_id=480, ticket_identity='another-game', descending_modes={'stages'})
        seen = []
        def request(route, params, post=False):
            seen.append(params)
            return {'response': {'params': {'result': 'OK', 'steamid': '76561198000000001'}}}
        transport._request = request
        self.assertEqual('76561198000000001', transport.authenticate('ab'))
        self.assertEqual('another-game', seen[0]['identity'])
        self.assertEqual(480, transport.app_id)

    def test_non_steam_stage_game_can_serve_dedicated_deployment_catalog_without_pob_prefixes(self):
        service = self.make('stage-prod')
        isolation = CatalogIsolationPolicy.dedicated_deployment(
            deployment_id='stage-game',
            allowed_modes={'stages'},
            channel_bindings={
                'production': ChannelDeploymentBinding('production', 'https://stages.example.com/api/lb', 'stage-prod'),
                'test': ChannelDeploymentBinding('test', 'https://stages-test.example.com/api/lb', 'stage-test'),
            },
        )
        catalog_config = {
            'enabled': True,
            'publicCatalog': {
                'ttlSeconds': 300,
                'production': {
                    'entries': [{
                        'slot': 'stages:current',
                        'mode': 'stages',
                        'season': 1,
                        'logicalBoard': 'SeasonOne',
                        'submitBoard': 'SeasonOne',
                        'readBoard': 'stage-prod.ranked',
                        'descending': True,
                        'writable': True,
                        'readonlyArchive': False,
                    }]
                },
                'test': {
                    'entries': [{
                        'slot': 'stages:current',
                        'mode': 'stages',
                        'season': 1,
                        'logicalBoard': 'SeasonOne',
                        'submitBoard': 'SeasonOne',
                        'readBoard': 'stage-prod.ranked',
                        'descending': True,
                        'writable': True,
                        'readonlyArchive': False,
                    }]
                },
            },
        }
        store = CatalogStore(catalog_config, service.policies, isolation, service_enabled=service.enabled)
        prod = store.get('production')
        test = store.get('test')
        self.assertIsNotNone(prod)
        self.assertIsNotNone(test)
        self.assertEqual(prod.payload['entries'][0]['readBoard'], 'stage-prod.ranked')
        self.assertEqual(test.payload['channel'], 'test')
        self.assertNotEqual(prod.etag, test.etag)

    def test_sliding_inactivity_extends_until_total_cap_and_remains_prunable(self):
        from ze_leaderboards.maintenance import GRACE_SECONDS, prune_history

        day = 86400
        config = {'enabled': True, 'profiles': [{
            'board': 'SeasonOne', 'targetBoard': 'sliding.ranked', 'boardId': 12,
            'mode': 'stages', 'pointsPerStage': 10,
            'maxAgeSeconds': 14 * day,
            'slidingInactivitySeconds': 14 * day,
            'maxTotalAgeSeconds': 90 * day,
            'publish': True,
            'builds': ['one'], 'rules': ['stage-v1'], 'content': ['map-v1'], 'rooms': {'arena': True},
        }]}
        service = StageGame(
            str(Path(self.temp.name) / 'sliding.sqlite3'),
            b'isolated-other-game-signing-key-32-bytes',
            config,
            self.sink,
            lambda: self.clock,
            authenticator=lambda ticket: 'mobile:fixture-player',
        )
        start_time = self.clock
        receipt = service.start(self.request())
        self.assertEqual(start_time + 14 * day, receipt['expiresAt'])

        # Advance 10 days (< 14d inactivity): valid progress slides expiry forward.
        self.clock = start_time + 10 * day
        enter_body = {'sequence': 1, 'nonce': receipt['nonce'], 'kind': 'enter', 'roomIndex': 1, 'room': 'arena', 'battleMs': 1000}
        r1 = service.event(receipt['runId'], receipt['token'], enter_body)
        self.assertEqual(start_time + 24 * day, r1['expiresAt'])

        # Replay keeps the exact same expiresAt even when clock moves again.
        self.clock = start_time + 12 * day
        r1_replay = service.event(receipt['runId'], receipt['token'], enter_body)
        self.assertEqual(r1['expiresAt'], r1_replay['expiresAt'])

        # Maintenance before expiry does not prune the live run.
        self.assertEqual(0, prune_history(service.ledger, self.clock)['deleted'])

        # Advance through periodic active play up to day 85: hard cap clamps at start + 90d.
        r_prev = dict(r1, token=receipt['token'])
        room = 1
        for day_offset in (20, 32, 44, 56, 68, 80, 85):
            self.clock = start_time + day_offset * day
            r_prev = self.event(service, r_prev, 'clear', roomIndex=room, battleMs=room * 1000)
            room += 1
            r_prev = self.event(service, r_prev, 'enter', roomIndex=room, battleMs=room * 1000)
        self.assertEqual(start_time + 90 * day, r_prev['expiresAt'])

        # Past the 90-day hard cap -> rejected with run_expired even if last play was 5 days ago.
        self.clock = start_time + 90 * day + 1
        with self.assertRaises(Rejected) as err:
            self.event(service, r_prev, 'clear', roomIndex=room, battleMs=room * 1000)
        self.assertEqual(('run_expired', 403), (err.exception.code, err.exception.status))

        # After expiry + grace period, maintenance sweeps and prunes cleanly.
        pruned = prune_history(service.ledger, start_time + 90 * day + GRACE_SECONDS + 10)
        self.assertGreater(pruned['deleted'], 0)

    def test_sliding_inactivity_expires_when_player_is_inactive(self):
        day = 86400
        config = {'enabled': True, 'profiles': [{
            'board': 'SeasonOne', 'targetBoard': 'inactive.ranked', 'boardId': 13,
            'mode': 'stages', 'pointsPerStage': 10,
            'maxAgeSeconds': 14 * day,
            'slidingInactivitySeconds': 14 * day,
            'maxTotalAgeSeconds': 90 * day,
            'publish': True,
            'builds': ['one'], 'rules': ['stage-v1'], 'content': ['map-v1'], 'rooms': {'arena': True},
        }]}
        service = StageGame(
            str(Path(self.temp.name) / 'inactive.sqlite3'),
            b'isolated-other-game-signing-key-32-bytes',
            config,
            self.sink,
            lambda: self.clock,
            authenticator=lambda ticket: 'mobile:fixture-player',
        )
        start_time = self.clock
        receipt = service.start(self.request())
        self.clock = start_time + 14 * day + 1
        with self.assertRaises(Rejected) as err:
            self.event(service, receipt, 'enter', roomIndex=1, battleMs=1000)
        self.assertEqual(('run_expired', 403), (err.exception.code, err.exception.status))

    def test_active_rolling_event_prune_bounds_rows_and_preserves_cleared_findings_and_batch_replay(self):
        class FindingStageGame(StageGame):
            def _apply_progress(self, db, row, body, policy):
                cleared, state, score, policy, assessment = super()._apply_progress(db, row, body, policy)
                if body['sequence'] == 10:
                    assessment = {'findings': [{'code': 'synthetic_anomaly', 'sequence': 10}]}
                return cleared, state, score, policy, assessment

        config = {'enabled': True, 'profiles': [{
            'board': 'SeasonOne', 'targetBoard': 'pruned.ranked', 'boardId': 14,
            'mode': 'stages', 'pointsPerStage': 10,
            'maxAgeSeconds': 3600,
            'maxActiveRetainedEvents': 32,
            'publish': True,
            'builds': ['one'], 'rules': ['stage-v1'], 'content': ['map-v1'], 'rooms': {'arena': True},
        }]}
        service = FindingStageGame(
            str(Path(self.temp.name) / 'pruned.sqlite3'),
            b'isolated-other-game-signing-key-32-bytes',
            config,
            self.sink,
            lambda: self.clock,
            authenticator=lambda ticket: 'mobile:fixture-player',
        )
        receipt = service.start(self.request())
        cur = receipt
        # Push 48 rooms (96 events -> crosses 64 & 96 prune ticks) via batches.
        last_batch_body = None
        for batch_idx in range(12):
            evs = []
            for k in range(4):
                room_idx = batch_idx * 4 + k + 1
                evs.append({'kind': 'enter', 'roomIndex': room_idx, 'room': 'arena', 'battleMs': room_idx * 10})
                evs.append({'kind': 'clear', 'roomIndex': room_idx, 'room': 'arena', 'battleMs': room_idx * 10})
            self.clock += 5
            last_batch_body = {'sequence': cur['sequence'] + 1, 'nonce': cur['nonce'], 'events': evs}
            res = service.batch(receipt['runId'], receipt['token'], last_batch_body)
            cur = dict(res, token=receipt['token'])

        # Latest batch replay still works identically.
        replayed = service.batch(receipt['runId'], receipt['token'], last_batch_body)
        self.assertEqual(res, replayed)

        with service.ledger.snapshot() as db:
            seqs = [r[0] for r in db.execute('SELECT sequence FROM events WHERE run_id=? ORDER BY sequence', (receipt['runId'],))]
            history = service._history(db, receipt['runId'])
        # Start (0), finding row (10), and retained tail (65..96) must survive; intermediate clean rows pruned!
        self.assertIn(0, seqs)
        self.assertIn(10, seqs)
        self.assertLess(len(seqs), 45)
        self.assertIn('arena', history['cleared'])
        self.assertEqual(1, history['findingCount'])
        self.assertEqual('synthetic_anomaly', history['findings'][0]['code'])

    def test_active_rolling_event_prune_advances_cursor_past_more_than_128_findings(self):
        class ManyFindingsStageGame(StageGame):
            def _apply_progress(self, db, row, body, policy):
                cleared, state, score, policy, assessment = super()._apply_progress(db, row, body, policy)
                if body['sequence'] <= 150:
                    assessment = {'findings': [{'code': 'synthetic_anomaly', 'sequence': body['sequence']}]}
                return cleared, state, score, policy, assessment

        config = {'enabled': True, 'profiles': [{
            'board': 'SeasonOne', 'targetBoard': 'pruned.findings', 'boardId': 15,
            'mode': 'stages', 'pointsPerStage': 10,
            'maxAgeSeconds': 3600,
            'maxActiveRetainedEvents': 32,
            'publish': True,
            'builds': ['one'], 'rules': ['stage-v1'], 'content': ['map-v1'], 'rooms': {'arena': True},
        }]}
        service = ManyFindingsStageGame(
            str(Path(self.temp.name) / 'pruned-many-findings.sqlite3'),
            b'isolated-other-game-signing-key-32-bytes',
            config,
            self.sink,
            lambda: self.clock,
            authenticator=lambda ticket: 'mobile:fixture-player',
        )
        receipt = service.start(self.request())
        cur = receipt
        # 144 rooms = 288 events: seq 1..150 carry findings (> 128 batch limit), seq 151..288 are clean.
        for batch_idx in range(36):
            evs = []
            for k in range(4):
                room_idx = batch_idx * 4 + k + 1
                evs.append({'kind': 'enter', 'roomIndex': room_idx, 'room': 'arena', 'battleMs': room_idx * 10})
                evs.append({'kind': 'clear', 'roomIndex': room_idx, 'room': 'arena', 'battleMs': room_idx * 10})
            self.clock += 1
            res = service.batch(receipt['runId'], receipt['token'], {
                'sequence': cur['sequence'] + 1, 'nonce': cur['nonce'], 'events': evs,
            })
            cur = dict(res, token=receipt['token'])

        with service.ledger.snapshot() as db:
            seqs = [r[0] for r in db.execute('SELECT sequence FROM events WHERE run_id=? ORDER BY sequence', (receipt['runId'],))]
            stored_policy = json.loads(db.execute('SELECT policy FROM runs WHERE id=?', (receipt['runId'],)).fetchone()[0])
            history = service._history(db, receipt['runId'])

        # All 150 findings remain preserved, clean rows 151..256 are pruned, and tail 257..288 stays retained.
        self.assertIn(0, seqs)
        self.assertEqual(list(range(1, 151)), [s for s in seqs if 1 <= s <= 150])
        self.assertEqual([], [s for s in seqs if 151 <= s <= 256])
        self.assertEqual(list(range(257, 289)), [s for s in seqs if s > 256])
        self.assertEqual(256, stored_policy.get('_prunedThroughSeq'))
        self.assertIn('arena', history['cleared'])
        self.assertEqual(150, history['findingCount'])
        self.assertEqual(128, len(history['findings']))


if __name__ == '__main__':
    unittest.main()
