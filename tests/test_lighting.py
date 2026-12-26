"""Exercise the capture protocol without a running game."""
import unittest

from live import lighting_comparison


class LightingComparisonTest(unittest.TestCase):
    def test_restore_after_each_capture(self):
        for fail in range(5):
            for hold in ('True', 'False'):
                with self.subTest(fail=fail, hold=hold):
                    self.exercise(fail, hold)

    def exercise(self, fail, hold):
        original = dict(held=hold, paused=hold, skyprobe='True', view='0',
                        scale='0.002', skyfill='0', shine='1', shineActive='True')
        state = original.copy()
        shots = []

        def send(command):
            if command == 'capture':
                shots.append(state['skyfill'] + state['shine'])
                self.assertEqual(state['paused'], 'True')
                self.assertEqual(state['held'], 'True')
                if len(shots) == fail:
                    raise TimeoutError('missing frame')
            elif command != 'status':
                key, value = command.split()
                flags = {'hold': 'held', 'pause': 'paused'}
                if key in flags:
                    state[flags[key]] = str(value == '1')
                else:
                    state[key] = value
            return state.copy()

        if fail:
            with self.assertRaises(TimeoutError):
                lighting_comparison(send, original)
        else:
            lighting_comparison(send, original)
        self.assertEqual(state, original)
        self.assertEqual(shots, ['00', '10', '11', '01'][:fail or 4])

    def test_no_probe(self):
        with self.assertRaises(RuntimeError):
            lighting_comparison(self.fail, {'skyprobe': 'False'})
