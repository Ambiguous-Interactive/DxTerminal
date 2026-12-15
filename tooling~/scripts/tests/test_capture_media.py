"""Exercise the command with local and licensed capture outputs."""

from contextlib import redirect_stdout
from io import StringIO
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import capture_media as command
import compose_store_shots as compose
from unity import media_frames as frames


class CaptureTests(unittest.TestCase):
    def test_store_restarts_the_first_filter_at_the_join(self) -> None:
        for kind in range(5):
            with self.subTest(kind=kind):
                first = bytes((kind, 6, 8, 10, 13, 19, 21))
                initial = compose.restart(first)
                left = [6, 8, 10]
                right = [13, 19, 21]
                if kind in (1, 3, 4):
                    for i, sample in enumerate(left):
                        right[i] += sample // 2 if kind == 3 else sample
                self.assertEqual(initial, bytes([0, *left, *right]))

    def test_all_bands_are_real_rgb_images_with_correct_dimensions(self) -> None:
        for index in frames.SHOTS:
            with self.subTest(index=index):
                band = compose.BANDS / f"{index}.png"
                pixels = frames.pixels(band.read_bytes(), (2400, 300))
                self.assertGreater(len(set(pixels)), 32)

    def test_incomplete_ci_source_cannot_overwrite_a_documentation_frame(self) -> None:
        with TemporaryDirectory() as directory:
            root = Path(directory)
            source = root / "media"
            source.mkdir()
            revision = "d" * 40
            (source / "revision").write_text(revision)
            existing = root / "Documentation~/images/captures/s/S1.png"
            existing.parent.mkdir(parents=True)
            existing.write_bytes(b"previous")
            with self.assertRaisesRegex(ValueError, "missing"):
                command.publish(source, root, "docs", revision)
            self.assertEqual(existing.read_bytes(), b"previous")

    def test_mcp_asks_for_the_complete_fixture_and_cleans_the_request_on_failure(self) -> None:
        with TemporaryDirectory() as directory:
            root = Path(directory)
            revision = "d" * 40
            request = root / ".artifacts/media/request"

            def run(args: list[str], **kwargs: object) -> None:
                self.assertIn("TerminalMediaCaptureTests", args)
                self.assertIn("playmode", args)
                self.assertEqual(request.read_text().splitlines(), ["store", revision])
                raise OSError("connection failed")

            with patch.object(command.subprocess, "run", side_effect=run), self.assertRaisesRegex(OSError, "connection"):
                command.record(root, "store", revision)
            self.assertFalse(request.exists())
            request.write_text("another capture")
            with self.assertRaises(FileExistsError):
                command.record(root, "store", revision)
            self.assertEqual(request.read_text(), "another capture")

    def test_licensed_artifacts_do_not_request_a_second_unity_run(self) -> None:
        revision = "e" * 40
        with (patch.object(command, "record") as record, patch.object(command, "publish", return_value=30) as publish,
              redirect_stdout(StringIO())):
            self.assertEqual(command.main(["--source", "media", "--set", "docs", "--revision", revision]), 0)
            record.assert_not_called()
            self.assertEqual(publish.call_args.args[2:], ("docs", revision))

    def test_a_recapture_cannot_substitute_bytes_after_validation(self) -> None:
        with TemporaryDirectory() as folder:
            root = Path(folder)
            source = root / "media"
            revision = "a" * 40
            name = "docs/s/S1.png"
            frame = source / name
            frame.parent.mkdir(parents=True)
            (source / "revision").write_text(revision, encoding="ascii")
            original = (compose.BANDS / "01.png").read_bytes()
            frame.write_bytes(original)
            check = frames.pixels

            def replace_source(data: bytes, size: tuple[int, int]) -> bytes:
                checked = check(data, size)
                frame.write_bytes(b"new capture in progress")
                return checked

            with (patch.object(frames, "expected", return_value={name: (2400, 300)}),
                  patch.object(frames, "pixels", side_effect=replace_source)):
                self.assertEqual(command.publish(source, root, "docs", revision), 1)
            self.assertEqual(frame.read_bytes(), b"new capture in progress")
            self.assertEqual((root / command.DESTINATIONS["docs"] / "s/S1.png").read_bytes(), original)

    @unittest.skipIf(sys.platform == "win32", "requires POSIX symlinks")
    def test_a_directory_link_cannot_redirect_writes_into_pinned_captures(self) -> None:
        with TemporaryDirectory() as folder:
            root = Path(folder)
            revision = "b" * 40
            name = "baseline/397x489/s/S1.png"
            frame = root / "media" / name
            frame.parent.mkdir(parents=True)
            (root / "media/revision").write_text(revision, encoding="ascii")
            frame.write_bytes((compose.BANDS / "01.png").read_bytes())
            target = root / command.DESTINATIONS["baseline"]
            pinned = target.with_name("Baselines~")
            pinned.mkdir(parents=True)
            target.symlink_to(pinned, target_is_directory=True)
            with (patch.object(frames, "expected", return_value={name: (2400, 300)}),
                  self.assertRaisesRegex(ValueError, "destination")):
                command.publish(root / "media", root, "baseline", revision)
            self.assertEqual(list(pinned.iterdir()), [])

    @unittest.skipIf(sys.platform == "win32", "requires POSIX symlinks")
    def test_the_reservation_cannot_be_redirected_into_an_output_folder(self) -> None:
        with TemporaryDirectory() as directory:
            root = Path(directory)
            pinned = root / "Tests/Runtime/Capture/Baselines~"
            pinned.mkdir(parents=True)
            (root / ".artifacts").symlink_to(pinned, target_is_directory=True)
            with (patch.object(frames, "verified_frames") as read, self.assertRaisesRegex(ValueError, "state directory")):
                command.publish(root / "media", root, "docs", "e" * 40)
            read.assert_not_called()
            self.assertEqual(list(pinned.iterdir()), [])

    def test_a_second_writer_cannot_overlap_staging_or_rollback(self) -> None:
        with TemporaryDirectory() as directory:
            root = Path(directory)
            source = root / "media"
            name = Path("s/S1.png")
            target = root / command.DESTINATIONS["docs"] / name
            target.parent.mkdir(parents=True)
            target.write_bytes(b"original")
            replace = Path.replace
            blocked = []

            def compete(phase: str) -> None:
                with (patch.object(frames, "verified_frames", return_value=iter(())) as read,
                      self.assertRaisesRegex(FileExistsError, "publication")):
                    command.publish(source, root, "store", "b" * 40)
                read.assert_not_called()
                blocked.append(phase)

            def install(path: Path, destination: Path) -> Path:
                if destination == target:
                    compete("rollback" if ".prior" in path.parts else "write")
                else:
                    raise PermissionError("second write failed")
                return replace(path, destination)

            def verify(*_: object) -> list[tuple[Path, bytes]]:
                compete("stage")
                return [(source / "docs" / name, b"replacement"), (source / "docs/s/S2.png", b"next")]

            with (patch.object(frames, "verified_frames", side_effect=verify),
                  patch.object(Path, "replace", install), self.assertRaisesRegex(PermissionError, "second write")):
                command.publish(source, root, "docs", "a" * 40)
            self.assertEqual(blocked, ["stage", "write", "rollback"])
            self.assertEqual(target.read_bytes(), b"original")
            with patch.object(frames, "verified_frames", return_value=iter(())):
                self.assertEqual(command.publish(source, root, "docs", "b" * 40), 0)

    def test_an_incomplete_restore_keeps_the_backup_and_reports_both_errors(self) -> None:
        with TemporaryDirectory() as directory:
            root = Path(directory)
            source = root / "media"
            folder = command.DESTINATIONS["docs"] / "s"
            published = root / folder
            published.mkdir(parents=True)
            for name in ("S1.png", "S2.png"):
                (published / name).write_bytes(name.encode())
            checked = [(source / f"docs/s/S{i}.png", b"replacement") for i in range(1, 5)]
            replace = Path.replace

            def fail_twice(path: Path, target: Path) -> Path:
                if target.name == "S4.png":
                    raise PermissionError("last write failed")
                if ".prior" in path.parts and target.name == "S2.png":
                    raise PermissionError("locked backup")
                return replace(path, target)

            with (patch.object(frames, "verified_frames", return_value=iter(checked)),
                  patch.object(Path, "replace", fail_twice), self.assertRaises(OSError) as result):
                command.publish(source, root, "docs", "d" * 40)
            self.assertEqual((published / "S1.png").read_bytes(), b"S1.png")
            self.assertEqual((published / "S2.png").read_bytes(), b"replacement")
            self.assertFalse((published / "S3.png").exists())
            prior = root / ".artifacts/capture-publish/.prior"
            self.assertTrue((prior / folder / "S2.png").is_file())
            self.assertEqual((prior / folder / "S2.png").read_bytes(), b"S2.png")
            self.assertIn(str(prior), str(result.exception))
            self.assertIn("locked backup", str(result.exception))
            self.assertIn("last write failed", str(result.exception))
            self.assertIsInstance(result.exception.__cause__, PermissionError)
            with self.assertRaisesRegex(FileExistsError, "publication"):
                command.publish(source, root, "docs", "e" * 40)
            self.assertEqual((prior / folder / "S2.png").read_bytes(), b"S2.png")

    def test_a_write_error_restores_previous_frames_and_removes_new_ones(self) -> None:
        with TemporaryDirectory() as directory:
            root = Path(directory)
            source = root / "media"
            incoming = source / "docs/s"
            incoming.mkdir(parents=True)
            published = root / command.DESTINATIONS["docs"] / "s"
            published.mkdir(parents=True)
            old = published / "S1.png"
            old.write_bytes(b"original")
            files = [incoming / f"S{i}.png" for i in range(1, 4)]
            checked = [(path, b"replacement") for path in files]
            replace = Path.replace

            def fail_last(path: Path, target: Path) -> Path:
                if target == published / "S3.png":
                    raise PermissionError("locked")
                return replace(path, target)

            with (patch.object(frames, "verified_frames", return_value=iter(checked)),
                  patch.object(Path, "replace", fail_last), self.assertRaisesRegex(PermissionError, "locked")):
                command.publish(source, root, "docs", "d" * 40)
            self.assertEqual(old.read_bytes(), b"original")
            self.assertEqual(list(published.iterdir()), [old])
            self.assertFalse((root / ".artifacts/capture-publish").exists())
            self.assertEqual([file for file in root.rglob("*") if file.is_file()], [old])
