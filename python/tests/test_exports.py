"""Python-hosted tests for [PyExport] classes loaded with pydotnet.load() (#175).

Standard library only. Run from the repository root, after building
src/PyDotNet.Embedding and tests/PyDotNet.Hosting.TestLibrary for the same framework:

    PYDOTNET_EMBEDDING_DIR=<embedding output> \\
    PYDOTNET_TEST_LIBRARY=<test library output>/PyDotNet.Hosting.TestLibrary.dll \\
    python -I python/tests/test_exports.py -v
"""

import asyncio
import os
import subprocess
import sys
import tempfile
import textwrap
import threading
import unittest

PACKAGE_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
if PACKAGE_ROOT not in sys.path:
    sys.path.insert(0, PACKAGE_ROOT)

import pydotnet  # noqa: E402  (the import is what starts .NET)

LIBRARY = os.environ.get("PYDOTNET_TEST_LIBRARY")


def run_child(code, timeout=120):
    """Runs code in a fresh interpreter that imports pydotnet, and returns the result."""
    script = f"import sys; sys.path.insert(0, {PACKAGE_ROOT!r})\n" + textwrap.dedent(code)
    return subprocess.run(
        [sys.executable, "-I", "-c", script],
        capture_output=True, text=True, timeout=timeout,
        env={**os.environ, "PYTHONFAULTHANDLER": "1"},
    )


@unittest.skipUnless(LIBRARY, "PYDOTNET_TEST_LIBRARY is not set")
class LoadTests(unittest.TestCase):

    @classmethod
    def setUpClass(cls):
        cls.module = pydotnet.load(LIBRARY)

    def test_load_returns_the_named_module(self):
        self.assertEqual(self.module.__name__, "hosting_testlib")
        self.assertEqual(
            self.module.__all__,
            ["Bank", "Calculator", "Circle", "Distance", "Expression", "IAccount", "IAudited",
             "IIdentified", "Money", "Number", "Point", "Product", "Shape", "ShapeBagOfCircle",
             "ShapeBagOfShape", "ShapeBagOfSquare", "Shapes", "Square", "StringBuilder", "Sum",
             "Vault", "Wallet"])

    def test_module_is_importable_and_loading_again_returns_it(self):
        import hosting_testlib
        self.assertIs(hosting_testlib, self.module)
        self.assertIs(pydotnet.load(LIBRARY), self.module)

    def test_assembly_without_exports_is_refused(self):
        embedding = os.path.join(pydotnet.runtime_directory(), "PyDotNet.Embedding.dll")
        with self.assertRaises(ImportError) as caught:
            pydotnet.load(embedding)
        self.assertIn("exports nothing", str(caught.exception))

    def test_missing_assembly_is_refused(self):
        with self.assertRaises(ImportError):
            pydotnet.load(os.path.join(tempfile.gettempdir(), "no-such-assembly.dll"))


@unittest.skipUnless(LIBRARY, "PYDOTNET_TEST_LIBRARY is not set")
class CalculatorTests(unittest.TestCase):

    @classmethod
    def setUpClass(cls):
        cls.Calculator = pydotnet.load(LIBRARY).Calculator

    def test_construct_call_and_properties(self):
        calc = self.Calculator(10)
        self.assertEqual(calc.add(5), 15)
        self.assertEqual(calc.add(value=1.5), 16.5)
        self.assertEqual(calc.total, 16.5)
        calc.total = 2
        self.assertEqual(calc.total, 2)
        self.assertEqual(calc.operations, 2)
        with self.assertRaises(AttributeError):
            calc.operations = 0
        self.assertEqual(self.Calculator().total, 0)

    def test_docstrings_and_str(self):
        self.assertEqual(self.Calculator.__doc__, "A running total, exported to the hosting Python process.")
        self.assertEqual(self.Calculator.add.__doc__, "Adds value to the total.")
        self.assertEqual(str(self.Calculator(3)), "Calculator(total=3)")

    def test_static_methods(self):
        self.assertTrue(self.Calculator.version())

    def test_exported_instances_round_trip(self):
        a = self.Calculator(1)
        b = a.fork()
        self.assertIsInstance(b, self.Calculator)
        b.add(1)
        self.assertEqual(self.Calculator.sum([a, b]), 3)

    def test_dotnet_exceptions_surface(self):
        with self.assertRaises(Exception) as caught:
            self.Calculator(1).divide(0)
        self.assertIn("cannot divide the total by zero", str(caught.exception))

    def test_binding_errors_are_type_errors(self):
        with self.assertRaises(TypeError):
            self.Calculator().add()
        with self.assertRaises(TypeError):
            self.Calculator().add("not a number")

    def test_async_method_is_awaitable(self):
        calc = self.Calculator(1)

        async def main():
            return await calc.add_slowly_async(2, 10)

        self.assertEqual(asyncio.run(main()), 3)

    def test_cancelling_the_await_cancels_the_task(self):
        calc = self.Calculator(1)

        async def main():
            with self.assertRaises((asyncio.TimeoutError, TimeoutError)):
                await asyncio.wait_for(calc.add_slowly_async(5, 60_000), 0.2)

        asyncio.run(main())
        self.assertEqual(calc.total, 1)

    def test_calls_from_other_threads(self):
        calculators = [self.Calculator() for _ in range(8)]
        errors = []

        def worker(calc):
            try:
                for _ in range(100):
                    calc.add(1)
            except Exception as e:  # noqa: BLE001  (reported below)
                errors.append(e)

        threads = [threading.Thread(target=worker, args=(c,)) for c in calculators]
        for thread in threads:
            thread.start()
        for thread in threads:
            thread.join()

        self.assertEqual(errors, [])
        self.assertEqual([c.total for c in calculators], [100] * 8)


@unittest.skipUnless(LIBRARY, "PYDOTNET_TEST_LIBRARY is not set")
class AheadOfTimeConversionTests(unittest.TestCase):
    """Exported calls with reflection-built conversions switched off, as under NativeAOT.

    The runtime is copied with PyDotNet.Conversion.IsReflectionEnabled set to false in its
    runtimeconfig.json, so every list, array, tuple and Task<T> conversion the exported
    signatures need must have been registered by the generator (#105 R1).
    """

    def test_exported_signatures_convert_without_reflection(self):
        import json
        import shutil
        with tempfile.TemporaryDirectory(prefix="pydotnet-noreflection-") as runtime:
            shutil.copytree(pydotnet.runtime_directory(), runtime, dirs_exist_ok=True)
            config_path = os.path.join(runtime, "PyDotNet.Embedding.runtimeconfig.json")
            with open(config_path, encoding="utf-8") as handle:
                config = json.load(handle)
            config["runtimeOptions"].setdefault("configProperties", {})[
                "PyDotNet.Conversion.IsReflectionEnabled"] = False
            with open(config_path, "w", encoding="utf-8") as handle:
                json.dump(config, handle)

            result = subprocess.run(
                [sys.executable, "-I", "-c", textwrap.dedent(f"""
                    import sys; sys.path.insert(0, {PACKAGE_ROOT!r})
                    import asyncio, pydotnet
                    Calculator = pydotnet.load({LIBRARY!r}).Calculator
                    print(Calculator.sum([Calculator(1), Calculator(2)]))
                    async def later():
                        return await Calculator(3).add_slowly_async(4, 1)
                    print(asyncio.run(later()))
                    """)],
                capture_output=True, text=True, timeout=120,
                env={**os.environ, "PYDOTNET_EMBEDDING_DIR": runtime, "PYTHONFAULTHANDLER": "1"})
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(result.stdout.split(), ["3.0", "7.0"])


@unittest.skipUnless(LIBRARY, "PYDOTNET_TEST_LIBRARY is not set")
class HandleTests(unittest.TestCase):

    @classmethod
    def setUpClass(cls):
        cls.Calculator = pydotnet.load(LIBRARY).Calculator

    def test_unexported_values_cross_as_handles(self):
        calc = self.Calculator(5)
        saved = calc.save()
        self.assertIsInstance(saved, pydotnet.Handle)
        self.assertEqual(repr(saved), "<pydotnet.Handle PyDotNet.Hosting.TestLibrary.Snapshot>")

        calc.add(10)
        calc.restore(saved)
        self.assertEqual(calc.total, 5)

    def test_handles_compare_by_dotnet_equality(self):
        # Snapshot is a record, so two saves of the same state are equal.
        calc = self.Calculator(1)
        self.assertEqual(calc.save(), calc.save())
        self.assertEqual(hash(calc.save()), hash(calc.save()))
        self.assertNotEqual(calc.save(), self.Calculator(2).save())

    def test_wrong_argument_is_a_type_error(self):
        calc = self.Calculator()
        for wrong in (None, 1.5, calc):
            with self.assertRaises(TypeError) as caught:
                calc.restore(wrong)
            self.assertIn("PyDotNet.Hosting.TestLibrary.Snapshot", str(caught.exception))

    def test_handle_cannot_be_created_from_python(self):
        with self.assertRaises(TypeError):
            pydotnet.Handle()


@unittest.skipUnless(LIBRARY, "PYDOTNET_TEST_LIBRARY is not set")
class ForeignTypeTests(unittest.TestCase):

    @classmethod
    def setUpClass(cls):
        cls.module = pydotnet.load(LIBRARY)

    def test_foreign_class_is_constructible_and_usable(self):
        builder = self.module.StringBuilder()
        builder.append("a").append("b")
        self.assertEqual(str(builder), "ab")
        self.assertEqual(builder.length, 2)

    def test_foreign_class_arrives_from_dotnet(self):
        report = self.module.Calculator(4).report()
        self.assertIsInstance(report, self.module.StringBuilder)
        self.assertEqual(str(report.append("!")), "total=4!")


@unittest.skipUnless(LIBRARY, "PYDOTNET_TEST_LIBRARY is not set")
class SpanTests(unittest.TestCase):

    @classmethod
    def setUpClass(cls):
        cls.Calculator = pydotnet.load(LIBRARY).Calculator

    def test_buffer_is_read_as_a_span(self):
        import array
        self.assertEqual(self.Calculator(1).add_all(array.array("d", [2.0, 3.0])), 6.0)

    def test_span_is_the_buffers_own_memory(self):
        # No copy: the span starts at the buffer's address, and writes through it land in
        # the Python object.
        import array
        values = array.array("d", [1.0, 2.0, 3.0])
        self.assertEqual(self.Calculator.address_of(values), values.buffer_info()[0])
        self.Calculator.scale_in_place(values, 2.0)
        self.assertEqual(list(values), [2.0, 4.0, 6.0])

    def test_numpy_array_is_passed_without_copying(self):
        try:
            import numpy as np
        except ImportError:
            self.skipTest("numpy is not installed")
        values = np.arange(6, dtype=np.float64)
        self.assertEqual(self.Calculator.address_of(values), values.ctypes.data)
        tail = values[2:]                      # a view, offset into the same memory
        self.assertEqual(self.Calculator.address_of(tail), tail.ctypes.data)
        self.Calculator.scale_in_place(tail, 10.0)
        self.assertEqual(values.tolist(), [0.0, 1.0, 20.0, 30.0, 40.0, 50.0])

    def test_wrong_element_type_is_a_type_error(self):
        import array
        with self.assertRaises(TypeError) as caught:
            self.Calculator().add_all(array.array("i", [1]))
        self.assertIn("argument 'values'", str(caught.exception))

    def test_memory_is_lent_without_copying(self):
        calculator = self.Calculator()
        registers = calculator.registers()
        self.assertIsInstance(registers, memoryview)
        self.assertEqual((registers.format, len(registers), registers.readonly), ("d", 4, False))
        registers[0] = 1.5
        registers[3] = 2.5
        self.assertEqual(calculator.add_registers(), 4.0)


try:
    import pyarrow
except ImportError:
    pyarrow = None

try:
    import numpy
except ImportError:
    numpy = None


@unittest.skipUnless(LIBRARY, "PYDOTNET_TEST_LIBRARY is not set")
class ArrowTests(unittest.TestCase):

    @classmethod
    def setUpClass(cls):
        cls.Calculator = pydotnet.load(LIBRARY).Calculator

    def test_result_is_a_pydotnet_arrow_stream(self):
        stream = self.Calculator(2).ledger()
        self.assertIsInstance(stream, pydotnet.ArrowStream)
        self.assertIsInstance(stream, pydotnet.ArrowStreamExportable)

    @unittest.skipUnless(pyarrow, "pyarrow is not installed")
    def test_arrow_data_crosses_both_ways(self):
        calculator = self.Calculator(1)
        batch = pyarrow.record_batch({"v": pyarrow.array([2.0, 3.0])})
        self.assertEqual(calculator.add_column(batch, "v"), 6.0)
        ledger = pyarrow.table(calculator.ledger())
        self.assertEqual(ledger.to_pylist(), [{"total": 6.0, "operations": 2}])


@unittest.skipUnless(LIBRARY, "PYDOTNET_TEST_LIBRARY is not set")
class DLPackTests(unittest.TestCase):

    @classmethod
    def setUpClass(cls):
        cls.Calculator = pydotnet.load(LIBRARY).Calculator

    def test_result_is_a_pydotnet_dlpack_array(self):
        table = self.Calculator(1).table(2, 3)
        self.assertIsInstance(table, pydotnet.DLPackArray)
        self.assertIsInstance(table, pydotnet.DLPackExportable)
        self.assertEqual(table.shape, (2, 3))
        self.assertEqual(table.__dlpack_device__(), (1, 0))
        self.assertIn("unread", repr(table))

    def test_dlpack_array_crosses_back_into_dotnet(self):
        calculator = self.Calculator(1)
        table = calculator.table(2, 2)          # 1, 2, 3, 4
        self.assertEqual(calculator.add_tensor(table), [2, 2])
        self.assertEqual(calculator.add(0), 11.0)

    def test_dlpack_array_is_read_once(self):
        calculator = self.Calculator()
        table = calculator.table(1, 1)
        calculator.add_tensor(table)
        with self.assertRaisesRegex(TypeError, "already been read"):
            calculator.add_tensor(table)

    def test_dlpack_array_cannot_be_constructed(self):
        with self.assertRaises(TypeError):
            pydotnet.DLPackArray()

    def test_non_dlpack_argument_is_a_type_error(self):
        with self.assertRaisesRegex(TypeError, "does not support DLPack"):
            self.Calculator().add_tensor([1.0, 2.0])

    @unittest.skipUnless(numpy, "numpy is not installed")
    def test_numpy_reads_dotnet_memory(self):
        table = numpy.from_dlpack(self.Calculator(10).table(2, 3))
        self.assertEqual(table.shape, (2, 3))
        self.assertEqual(table.dtype, numpy.float64)
        self.assertEqual(table.tolist(), [[10.0, 11.0, 12.0], [13.0, 14.0, 15.0]])

    @unittest.skipUnless(numpy, "numpy is not installed")
    def test_numpy_array_reaches_dotnet(self):
        calculator = self.Calculator()
        self.assertEqual(calculator.add_tensor(numpy.arange(6, dtype=numpy.float64).reshape(2, 3)), [2, 3])
        self.assertEqual(calculator.add(0), 15.0)


@unittest.skipUnless(LIBRARY, "PYDOTNET_TEST_LIBRARY is not set")
class HierarchyTests(unittest.TestCase):
    """Exported classes derive from their exported .NET bases (#266)."""

    @classmethod
    def setUpClass(cls):
        cls.lib = pydotnet.load(LIBRARY)

    def test_python_classes_mirror_the_net_hierarchy(self):
        lib = self.lib
        self.assertTrue(issubclass(lib.Circle, lib.Shape))
        self.assertTrue(issubclass(lib.Square, lib.Shape))
        self.assertIsInstance(lib.Circle(1.0), lib.Shape)

    def test_an_abstract_base_cannot_be_constructed(self):
        with self.assertRaises(TypeError):
            self.lib.Shape()

    def test_base_members_dispatch_to_the_runtime_type(self):
        circle = self.lib.Circle(2.0)
        self.assertEqual(circle.area(), 12.0)
        self.assertEqual(circle.double_area(), 24.0)   # declared on Shape
        self.assertEqual(circle.kind, "round")         # overridden
        self.assertEqual(self.lib.Square(3.0).kind, "shape")

    def test_members_of_a_base_that_is_not_exported_are_on_the_class(self):
        circle = self.lib.Circle(1.0)
        self.assertEqual(circle.name, "circle")
        self.assertEqual(circle.describe(), "circle (round)")
        self.assertFalse(hasattr(self.lib.Square(1.0), "describe"))

    def test_an_object_typed_as_its_base_arrives_as_its_own_class(self):
        lib = self.lib
        self.assertIs(type(lib.Shapes.make("circle")), lib.Circle)
        self.assertIs(type(lib.Shapes.make("square")), lib.Square)
        # ColouredSquare isn't exported: the nearest exported class, with its overrides.
        red = lib.Shapes.make("red")
        self.assertIs(type(red), lib.Square)
        self.assertEqual(red.kind, "red square")

    def test_derived_instances_pass_where_the_base_is_expected(self):
        lib = self.lib
        self.assertEqual(lib.Shapes.total_area([lib.Circle(1.0), lib.Square(2.0)]), 7.0)

    def test_exported_classes_still_cannot_be_subclassed_in_python(self):
        with self.assertRaises(TypeError):
            class Mine(self.lib.Shape):  # noqa: F841
                pass


class PatternTests(unittest.TestCase):
    """Classes exported by IncludeDerived and namespace patterns (#266)."""

    @classmethod
    def setUpClass(cls):
        cls.lib = pydotnet.load(LIBRARY)

    def test_include_derived_exports_the_whole_hierarchy(self):
        lib = self.lib
        for name in ("Number", "Sum", "Product"):
            self.assertTrue(issubclass(getattr(lib, name), lib.Expression), name)

    def test_a_python_visitor_walks_a_recursive_structure_without_casts(self):
        lib = self.lib
        tree = lib.Expression.parse("1+2*3+4")

        def visit(node, depth=0):
            yield type(node).__name__, depth
            for child in node.children():
                yield from visit(child, depth + 1)

        kinds = [kind for kind, _ in visit(tree)]
        self.assertEqual(kinds[0], "Sum")
        self.assertIn("Product", kinds)
        self.assertEqual(sum(1 for kind in kinds if kind == "Number"), 4)
        self.assertEqual(tree.evaluate(), 11.0)

        numbers = [node.value for node in self._walk(tree) if isinstance(node, lib.Number)]
        self.assertEqual(sorted(numbers), [1.0, 2.0, 3.0, 4.0])

    @staticmethod
    def _walk(node):
        yield node
        for child in node.children():
            yield from PatternTests._walk(child)

    def test_python_builds_a_tree_from_the_derived_classes(self):
        lib = self.lib
        tree = lib.Product(lib.Number(2.0), lib.Sum(lib.Number(3.0), lib.Number(4.0)))
        self.assertEqual(tree.evaluate(), 14.0)

    def test_a_namespace_pattern_exports_its_classes(self):
        lib = self.lib
        self.assertEqual(lib.Distance.manhattan(lib.Point(0.0, 0.0), lib.Point(3.0, 4.0)), 7.0)


class InterfaceTests(unittest.TestCase):
    """Exported interfaces, implemented explicitly by classes Python never sees (#266)."""

    @classmethod
    def setUpClass(cls):
        cls.lib = pydotnet.load(LIBRARY)

    def test_interfaces_derive_from_their_exported_bases(self):
        self.assertTrue(issubclass(self.lib.IAccount, self.lib.IIdentified))

    def test_an_internal_implementation_arrives_as_its_interfaces(self):
        lib = self.lib
        account = lib.Bank.open("a-1")
        self.assertIsInstance(account, lib.IAccount)
        self.assertIsInstance(account, lib.IIdentified)
        self.assertIsInstance(account, lib.IAudited)   # implemented, though not declared
        self.assertIs(type(lib.Bank.open("a-2")), type(account))   # one class per .NET type

    def test_explicit_implementations_are_called_without_a_cast(self):
        account = self.lib.Bank.open("a-1")
        account.deposit(5.0)
        account.deposit(2.5)
        self.assertEqual(account.id, "a-1")
        self.assertEqual(account.balance, 7.5)
        self.assertEqual(account.changes, 2)

    def test_an_exported_class_derives_from_its_interfaces(self):
        lib = self.lib
        self.assertTrue(issubclass(lib.Vault, lib.IAccount))
        vault = lib.Vault()
        vault.deposit(1.0)
        self.assertEqual(vault.balance, 2.0)
        self.assertFalse(vault.locked)

    def test_interface_typed_parameters_take_any_implementation(self):
        lib = self.lib
        account = lib.Bank.open("a-3")
        account.deposit(3.0)
        vault = lib.Vault()
        vault.deposit(1.0)
        self.assertEqual(lib.Bank.total([account, vault]), 5.0)
        self.assertEqual(lib.Bank.describe(vault), "#vault")

    def test_an_interface_cannot_be_instantiated(self):
        with self.assertRaises(TypeError):
            self.lib.IAccount()


class StructTests(unittest.TestCase):
    """Exported structs cross as read-only copies (#266)."""

    @classmethod
    def setUpClass(cls):
        cls.lib = pydotnet.load(LIBRARY)

    def test_a_struct_is_constructed_and_read(self):
        money = self.lib.Money(5.0, "EUR")
        self.assertEqual(money.amount, 5.0)
        self.assertEqual(money.currency, "EUR")
        self.assertEqual(str(money), "5 EUR")

    def test_its_properties_are_read_only(self):
        money = self.lib.Money(5.0, "EUR")
        with self.assertRaises(AttributeError):
            money.amount = 6.0

    def test_equality_is_by_value(self):
        lib = self.lib
        self.assertEqual(lib.Money(5.0, "EUR"), lib.Money(5.0, "EUR"))
        self.assertNotEqual(lib.Money(5.0, "EUR"), lib.Money(6.0, "EUR"))
        self.assertEqual(len({lib.Money(1.0, "EUR"), lib.Money(1.0, "EUR")}), 1)

    def test_methods_return_new_values(self):
        lib = self.lib
        total = lib.Money(5.0, "EUR").add(lib.Money(2.5, "EUR"))
        self.assertEqual(total, lib.Money(7.5, "EUR"))

    def test_structs_pass_to_and_from_net(self):
        lib = self.lib
        largest = lib.Wallet.largest([lib.Money(1.0, "EUR"), lib.Money(3.0, "EUR"), lib.Money(2.0, "EUR")])
        self.assertEqual(largest.amount, 3.0)
        self.assertEqual(lib.Wallet.find("EUR"), lib.Money(5.0, "EUR"))
        self.assertIsNone(lib.Wallet.find("USD"))


class GenericTests(unittest.TestCase):
    """A constrained generic, closed over the exported types it admits (#266)."""

    @classmethod
    def setUpClass(cls):
        cls.lib = pydotnet.load(LIBRARY)

    def test_each_admitted_construction_is_a_class(self):
        lib = self.lib
        bag = lib.ShapeBagOfShape()
        bag.add(lib.Circle(1.0))
        bag.add(lib.Square(2.0))
        self.assertEqual(bag.count, 2)
        self.assertEqual(bag.total_area(), 7.0)
        self.assertIsInstance(bag.first(), lib.Circle)

    def test_a_construction_takes_only_its_type_argument(self):
        lib = self.lib
        circles = lib.ShapeBagOfCircle()
        circles.add(lib.Circle(2.0))
        self.assertEqual(circles.first().radius, 2.0)
        with self.assertRaises(TypeError):
            circles.add(lib.Square(1.0))


class StubTests(unittest.TestCase):

    def test_stub_is_the_generated_one(self):
        module, text = pydotnet.stub(LIBRARY)
        self.assertEqual(module, "hosting_testlib")
        self.assertIn("class Calculator:", text)
        self.assertIn("def add(self, value: float) -> float:", text)
        self.assertIn("def add_slowly_async(self, value: float, delay_milliseconds: int) -> Awaitable[float]: ...", text)
        self.assertIn("from pydotnet import Handle", text)
        self.assertIn("class StringBuilder:", text)
        self.assertIn("def report(self) -> StringBuilder:", text)
        self.assertIn("def add_all(self, values: Buffer) -> float:", text)
        self.assertIn("def registers(self) -> memoryview:", text)
        self.assertIn("def ledger(self) -> ArrowStream:", text)
        self.assertIn("from pydotnet import ArrowStream", text)
        self.assertIn("def table(self, rows: int, columns: int) -> DLPackArray:", text)
        self.assertIn("def add_tensor(self, tensor: DLPackExportable) -> list[int]:", text)
        self.assertIn("def save(self) -> Handle[Literal['PyDotNet.Hosting.TestLibrary.Snapshot']]:", text)

    def test_stubgen_writes_the_pyi_and_it_parses(self):
        with tempfile.TemporaryDirectory() as directory:
            result = subprocess.run(
                [sys.executable, "-m", "pydotnet", "stubgen", LIBRARY, "-o", directory],
                capture_output=True, text=True, timeout=120,
                env={**os.environ, "PYTHONPATH": PACKAGE_ROOT},
            )
            self.assertEqual(result.returncode, 0, result.stderr)

            path = os.path.join(directory, "hosting_testlib.pyi")
            with open(path, encoding="utf-8") as file:
                source = file.read()
            compile(source, path, "exec")
            self.assertIn("class Calculator:", source)


@unittest.skipUnless(LIBRARY, "PYDOTNET_TEST_LIBRARY is not set")
class ExitTests(unittest.TestCase):

    def test_exit_while_python_holds_dotnet_objects(self):
        result = run_child(f"""
            import pydotnet
            lib = pydotnet.load({LIBRARY!r})
            kept = [lib.Calculator(i) for i in range(1000)]
            print(sum(c.add(1) for c in kept))
        """)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(result.stdout.strip(), str(float(sum(range(1, 1001)))))
        self.assertNotIn("Traceback", result.stderr)


if __name__ == "__main__":
    unittest.main()
