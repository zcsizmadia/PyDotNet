"""Python-hosted tests for PyDotNet: Python owns the process and loads .NET (#173).

Standard library only. Run from the repository root, after building
src/PyDotNet.Embedding:

    PYDOTNET_EMBEDDING_DIR=<its output directory> python -I python/tests/test_hosting.py -v

-I keeps the environment out; the tests put python/ on sys.path themselves.
"""

import builtins
import ctypes
import os
import subprocess
import sys
import textwrap
import threading
import unittest
from unittest import mock

PACKAGE_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
if PACKAGE_ROOT not in sys.path:
    sys.path.insert(0, PACKAGE_ROOT)

import pydotnet  # noqa: E402  (the import is what starts .NET)


def run_child(code, timeout=120):
    """Runs code in a fresh interpreter that imports pydotnet, and returns the result."""
    script = f"import sys; sys.path.insert(0, {PACKAGE_ROOT!r})\n" + textwrap.dedent(code)
    return subprocess.run(
        [sys.executable, "-I", "-c", script],
        capture_output=True, text=True, timeout=timeout,
        env={**os.environ, "PYTHONFAULTHANDLER": "1"},
    )


class DiscoveryTests(unittest.TestCase):
    """Where the loader looks for .NET, with the machine faked: no .NET is started."""

    def test_windows_architecture_is_the_interpreters_not_the_cpus(self):
        # platform.machine() reports the native CPU on Windows (WMI, 3.12+), even in x64
        # Python emulated on ARM64; the interpreter's platform tag is what decides.
        cases = {"win-amd64": "x64", "win-arm64": "arm64", "win32": "x86"}
        for tag, expected in cases.items():
            with mock.patch.object(pydotnet, "_IS_WINDOWS", True), \
                    mock.patch("sysconfig.get_platform", return_value=tag), \
                    mock.patch("platform.machine", return_value="ARM64"):
                self.assertEqual(pydotnet._architecture(), expected, tag)

    @unittest.skipUnless(ctypes.sizeof(ctypes.c_void_p) == 8, "a 64-bit interpreter")
    def test_x64_under_rosetta_tries_the_x64_install_first(self):
        environ = {k: v for k, v in os.environ.items() if not k.startswith("DOTNET_ROOT")}
        with mock.patch.object(pydotnet, "_IS_WINDOWS", False), \
                mock.patch.object(sys, "platform", "darwin"), \
                mock.patch("platform.machine", return_value="x86_64"), \
                mock.patch("shutil.which", return_value=None), \
                mock.patch.dict(os.environ, environ, clear=True):
            roots = list(pydotnet._dotnet_roots())
        self.assertEqual(roots[-2:], ["/usr/local/share/dotnet/x64", "/usr/local/share/dotnet"])

    def test_a_hostfxr_that_will_not_load_is_skipped(self):
        loaded = object()

        def cdll(path):
            if path == "wrong-arch":
                raise OSError("[WinError 193] %1 is not a valid Win32 application")
            return loaded

        with mock.patch.object(pydotnet, "_hostfxr_candidates", return_value=iter(["wrong-arch", "right"])), \
                mock.patch("ctypes.CDLL", side_effect=cdll):
            self.assertIs(pydotnet._load_hostfxr(), loaded)

    def test_no_loadable_hostfxr_names_what_failed(self):
        with mock.patch.object(pydotnet, "_hostfxr_candidates", return_value=iter(["wrong-arch"])), \
                mock.patch("ctypes.CDLL", side_effect=OSError("bad image")), \
                self.assertRaises(ImportError) as caught:
            pydotnet._load_hostfxr()
        self.assertIn("wrong-arch: bad image", str(caught.exception))


class AttachTests(unittest.TestCase):

    def test_csharp_evaluates_through_pydotnet(self):
        self.assertEqual(pydotnet.evaluate("sum(range(10))"), "45")

    def test_csharp_reaches_this_interpreter_not_a_copy(self):
        # Set from Python, read back by C# through PyDotNet. A second, path-loaded
        # libpython would have its own builtins and could not see it.
        builtins.pydotnet_hosting_marker = "set-by-python"
        try:
            self.assertEqual(pydotnet.evaluate("pydotnet_hosting_marker"), "set-by-python")
        finally:
            del builtins.pydotnet_hosting_marker

    def test_starting_again_is_a_no_op(self):
        runtime = pydotnet._runtime
        self.assertIs(pydotnet._start(), runtime)

        # And PyDotNet's own attach is idempotent for the same handle.
        status, message = runtime.call("Attach", ctypes.pythonapi._handle)
        self.assertEqual((status, message), (0, ""))

    def test_python_errors_come_back_as_exceptions(self):
        with self.assertRaises(RuntimeError) as caught:
            pydotnet.evaluate("1 / 0")
        self.assertIn("ZeroDivisionError", str(caught.exception))

    def test_long_results_grow_the_buffer(self):
        # Larger than the first 4 KiB buffer, so the retry path is exercised.
        self.assertEqual(pydotnet.evaluate("'x' * 10000"), "x" * 10000)

    def test_calls_from_other_threads(self):
        errors = []

        def worker(n):
            try:
                for i in range(25):
                    expected = str(n * 100 + i)
                    actual = pydotnet.evaluate(f"{n} * 100 + {i}")
                    if actual != expected:
                        errors.append(f"thread {n}: {actual} != {expected}")
            except Exception as error:  # reported below, not swallowed
                errors.append(f"thread {n}: {error!r}")

        threads = [threading.Thread(target=worker, args=(n,)) for n in range(8)]
        for thread in threads:
            thread.start()
        for thread in threads:
            thread.join(timeout=120)

        self.assertFalse(any(thread.is_alive() for thread in threads), "a worker hung")
        self.assertEqual(errors, [])


class ExitTests(unittest.TestCase):
    """Each runs in a child interpreter, because exiting is the thing under test."""

    def assert_clean_exit(self, result):
        self.assertEqual(
            result.returncode, 0,
            f"exit code {result.returncode}\nstdout:\n{result.stdout}\nstderr:\n{result.stderr}")
        self.assertNotIn("detach failed", result.stderr)
        self.assertNotIn("Fatal Python error", result.stderr)

    def test_exit_with_no_references_held(self):
        result = run_child("""
            import pydotnet
            print(pydotnet.evaluate("40 + 2"))
        """)
        self.assert_clean_exit(result)
        self.assertEqual(result.stdout.strip(), "42")

    def test_exit_while_dotnet_holds_python_objects(self):
        # One reference kept reachable in .NET, and thousands abandoned to the finalizer:
        # exiting must release the first through Detach and let the rest go without a
        # Py_DecRef into a finalized interpreter.
        result = run_child("""
            import pydotnet
            pydotnet._retain("[object() for _ in range(100)]", abandoned=5000)
            print("retained")
        """)
        self.assert_clean_exit(result)
        self.assertEqual(result.stdout.strip(), "retained")

    def test_detach_releases_what_dotnet_holds(self):
        # The clean-exit tests above pass on some platforms even without Detach, so this
        # observes Detach directly: a Python object held only by .NET is freed by it, and
        # PyDotNet refuses work afterwards instead of touching the interpreter.
        result = run_child("""
            import builtins, gc, weakref, pydotnet

            class Probe:
                pass

            builtins.probe = Probe()
            ref = weakref.ref(builtins.probe)
            pydotnet._retain("probe")
            del builtins.probe
            gc.collect()
            print("held by .NET:", ref() is not None)

            pydotnet._detach(pydotnet._runtime)
            gc.collect()
            print("released by Detach:", ref() is None)

            try:
                pydotnet.evaluate("1")
                print("after Detach: still working")
            except RuntimeError as error:
                print("after Detach: refused")
        """)
        self.assert_clean_exit(result)
        self.assertEqual(result.stdout.splitlines(), [
            "held by .NET: True",
            "released by Detach: True",
            "after Detach: refused",
        ])

    def test_exit_after_calls_from_other_threads(self):
        result = run_child("""
            import threading, pydotnet
            threads = [threading.Thread(target=pydotnet.evaluate, args=("1 + 1",)) for _ in range(4)]
            for t in threads: t.start()
            for t in threads: t.join()
            pydotnet._retain("{'k': 'v'}", abandoned=100)
            print("done")
        """)
        self.assert_clean_exit(result)


if __name__ == "__main__":
    unittest.main()
