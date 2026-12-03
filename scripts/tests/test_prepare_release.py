import copy
import hashlib
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from prepare_release import NAMES, inspect, preflight, prepare
import test_release


class FakeGitHub:
    def __init__(self):
        self.items = []
        self.created = 0
        self.uploaded = []
        self.interrupt = False

    def releases(self):
        return copy.deepcopy(self.items)

    def get(self, release_id):
        return copy.deepcopy(next(r for r in self.items if r['id'] == release_id))

    def create(self, payload):
        self.created += 1
        release = dict(payload, id=self.created, assets=[])
        self.items.append(release)
        return copy.deepcopy(release)

    def upload(self, release_id, path):
        release = next(r for r in self.items if r['id'] == release_id)
        self.uploaded.append(path.name)
        data = path.read_bytes()
        release['assets'].append({'name': path.name, 'size': len(data), 'digest': 'sha256:' + hashlib.sha256(data).hexdigest()})
        if self.interrupt:
            self.interrupt = False
            raise OSError('fixture upload accepted but acknowledgement lost')


class DraftPreparationTests(unittest.TestCase):
    version = '0.1.0-beta.1'
    commit = 'a' * 40
    notes = 'Reviewed notes\n'

    def packages(self, root):
        test_release.ReleaseTests().packages(root, single_file=True)

    def test_repeated_preparation_reuses_complete_draft_without_new_build_or_upload(self):
        api = FakeGitHub()
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            self.packages(root)
            first = prepare(api, root, self.version, self.commit, self.notes, '100')
            self.assertEqual(first, prepare(api, root, self.version, self.commit, self.notes, '200'))
            self.assertEqual({'mode': 'complete', 'release_run': '100'}, preflight(api, self.version, self.commit, self.notes, '200'))
        self.assertEqual(1, api.created)
        self.assertEqual(7, len(api.uploaded))
        self.assertTrue(api.items[0]['draft'])

    def test_interrupted_upload_reconciles_original_artifacts_without_replaying_accepted_asset(self):
        api = FakeGitHub()
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            self.packages(root)
            api.interrupt = True
            with self.assertRaises(OSError):
                prepare(api, root, self.version, self.commit, self.notes, '100')
            self.assertEqual({'mode': 'resume', 'release_run': '100'}, preflight(api, self.version, self.commit, self.notes, '200'))
            prepare(api, root, self.version, self.commit, self.notes, '100')
        self.assertEqual(1, api.created)
        self.assertEqual(len(NAMES), len(set(api.uploaded)))
        self.assertEqual(len(NAMES), len(api.uploaded))

    def test_published_version_wins_even_when_duplicate_draft_exists(self):
        api = FakeGitHub()
        api.items = [{'id': 42, 'tag_name': 'v' + self.version, 'draft': False}, {'id': 43, 'tag_name': 'v' + self.version, 'draft': True}]
        before = copy.deepcopy(api.items)
        with self.assertRaisesRegex(ValueError, 'already published'):
            prepare(api, Path('/does-not-exist'), self.version, self.commit, self.notes, '200')
        self.assertEqual(before, api.items)
        self.assertEqual(0, api.created)
        self.assertEqual([], api.uploaded)

    def test_ambiguous_drafts_are_never_chosen_arbitrarily(self):
        api = FakeGitHub()
        api.items = [{'id': i, 'tag_name': 'v' + self.version, 'draft': True} for i in (1, 2)]
        with self.assertRaisesRegex(ValueError, 'Multiple drafts'):
            inspect(api, self.version, self.commit, self.notes)

    def test_changed_notes_or_commit_and_changed_existing_assets_are_preserved(self):
        api = FakeGitHub()
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            self.packages(root)
            prepare(api, root, self.version, self.commit, self.notes, '100')
            for commit, notes in [(self.commit, 'different notes'), ('b' * 40, self.notes)]:
                with self.assertRaises(ValueError):
                    prepare(api, root, self.version, commit, notes, '200')
            api.items[0]['assets'][0]['digest'] = 'sha256:' + '0' * 64
            with self.assertRaisesRegex(ValueError, 'assets differ'):
                prepare(api, root, self.version, self.commit, self.notes, '200')
        self.assertEqual(7, len(api.uploaded))

    def test_rebuilt_artifacts_cannot_fill_an_older_partial_draft(self):
        api = FakeGitHub()
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            self.packages(root)
            api.interrupt = True
            with self.assertRaises(OSError):
                prepare(api, root, self.version, self.commit, self.notes, '100')
            with patch('prepare_release.verify'):
                (root / 'spn-win-x64.zip').write_bytes(b'different rebuild')
                with self.assertRaisesRegex(ValueError, 'original verified build'):
                    prepare(api, root, self.version, self.commit, self.notes, '200')
        self.assertEqual(1, len(api.uploaded))

    def test_publishing_during_preparation_stops_before_any_next_upload(self):
        api = FakeGitHub()
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            self.packages(root)
            original_create = api.create
            def publish(payload):
                result = original_create(payload)
                api.items[0]['draft'] = False
                return result
            api.create = publish
            with self.assertRaisesRegex(ValueError, 'already published'):
                prepare(api, root, self.version, self.commit, self.notes, '100')
        self.assertEqual([], api.uploaded)

    def test_manual_dispatch_uses_one_non_cancelling_serialization_group(self):
        workflow = (Path(__file__).resolve().parents[2] / '.github/workflows/release.yml').read_text()
        self.assertEqual('  workflow_dispatch:\n', workflow.split('\non:\n')[1].split('permissions:')[0])
        self.assertIn('group: release-preparation\n  cancel-in-progress: false', workflow)
        self.assertNotIn('group: release-${{ github.ref }}', workflow)
        self.assertIn("needs.validate.outputs.mode == 'new'", workflow)
        self.assertIn('RELEASE_RUN: ${{ needs.validate.outputs.release_run }}', workflow)
