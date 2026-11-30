from pathlib import Path
import sys
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from install_smoke import remove_tree


class InstallSmokeTests(unittest.TestCase):
    def error(self, code):
        error = PermissionError('fixture Windows error')
        error.winerror = code
        return error

    def test_exited_process_image_lock_can_clear_before_cleanup(self):
        with patch('install_smoke.shutil.rmtree', side_effect=[self.error(32), None]) as remove, patch('install_smoke.time.sleep'):
            remove_tree('fixture')
            self.assertEqual(2, remove.call_count)

    def test_access_denied_is_not_hidden_as_a_transient_lock(self):
        with patch('install_smoke.shutil.rmtree', side_effect=self.error(5)) as remove:
            with self.assertRaises(PermissionError):
                remove_tree('fixture')
            self.assertEqual(1, remove.call_count)

    def test_persistent_sharing_violation_still_fails_acceptance(self):
        with patch('install_smoke.shutil.rmtree', side_effect=self.error(32)):
            with self.assertRaises(PermissionError):
                remove_tree('fixture', timeout=0)
