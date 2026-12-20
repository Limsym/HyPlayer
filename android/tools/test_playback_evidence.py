import unittest

from playback_evidence import audit


def sample(elapsed, slot, position):
    return dict(status="PLAYING", slot=slot, positionMs=position, updated=90000 + elapsed * 1000,
                size=5, wakefulness="Asleep", error=False, uptime=90 + elapsed, elapsed=elapsed)


class PlaybackAuditTest(unittest.TestCase):
    def setUp(self):
        self.rows = [sample(0, 4, 114000), sample(5, 4, 119000), sample(10, 0, 4000),
                     sample(15, 0, 9000), sample(20, 0, 14000)]
        self.meta = dict(samples=5, finished=True, states={"PLAYING": 5}, elapsed=20,
                         unavailable=0, errors=0, awake=0, notPlaying=0, badQueue=0,
                         transitions=1, wraps=1, unexpectedOrder=0)

    def report(self):
        return audit(self.rows, self.meta, 20, 1)

    def test_ok_and_clock_reconstruction(self):
        result = self.report()
        self.assertEqual("passed", result["result"])
        self.assertEqual(20000, result["mediaAdvanceMs"])
        self.assertEqual(0, result["maximumStepErrorMs"])

    def test_lost_sample_is_incomplete(self):
        self.rows[3] = dict(elapsed=15, status="ADB_SAMPLE_FAILED")
        self.meta.update(states={"PLAYING": 4, "ADB_SAMPLE_FAILED": 1}, unavailable=1)
        self.assertEqual("incomplete", self.report()["result"])

    def test_no_session_fails_even_with_correct_counts(self):
        self.rows[3] = dict(elapsed=15, status="NO_SESSION")
        self.meta.update(states={"PLAYING": 4, "NO_SESSION": 1}, unavailable=1)
        self.assertEqual("failed", self.report()["result"])

    def test_reports_disagreeing_counters(self):
        self.meta["wraps"] = 2
        self.assertEqual("failed", self.report()["result"])

    def test_clock_and_sleep_failures(self):
        for changes in (dict(status="PAUSED"), dict(positionMs=500), dict(size=4),
                        dict(error=True), dict(wakefulness="Awake"), dict(slot=1), dict(updated=100)):
            with self.subTest(changes=changes):
                self.rows[3] = dict(sample(15, 0, 9000), **changes)
                self.assertEqual("failed", self.report()["result"])

    def test_elapsed_cannot_restart(self):
        self.rows[3]["elapsed"] = 0
        with self.assertRaises(ValueError):
            self.report()

    def test_stale_playing_state_fails(self):
        self.rows = [dict(sample(i, 4, 0), updated=90000) for i in range(0, 21, 5)]
        self.meta.update(transitions=0, wraps=0)
        result = audit(self.rows, self.meta, 20, 0)
        self.assertIn("stationary", [issue["reason"] for issue in result["issues"]])

    def test_early_stop_fails(self):
        self.assertEqual("failed", audit(self.rows, self.meta, 30, 1)["result"])


if __name__ == "__main__":
    unittest.main()
