using PyDotNet.Exceptions;
using PyDotNet.Exports;
using PyDotNet.Runtime;
using PyDotNet.Tests.Infrastructure;

namespace PyDotNet.Tests.Exports;

/// <summary>
/// Drives the classes in <see cref="ExportedCounter"/>'s file from Python, in the embedded
/// direction. The same projection serves a Python host; python/tests covers that path.
/// <para>
/// Each test's Python runs inside a function named <c>xp_</c> plus the test name: the
/// assembly shares one <c>__main__</c> and runs in parallel.
/// </para>
/// </summary>
public sealed class ExportTests
{
    private static void Run(string name, string body)
    {
        var indented = string.Join("\n", body.Split('\n').Select(line => "    " + line.TrimEnd('\r')));

        using var interp = PyRuntime.CreateInterpreter();
        _ = PyExportRuntime.Install(typeof(ExportedCounter).Assembly);
        interp.Execute($"def xp_{name}():\n{indented}\nxp_{name}()\n");
    }

    [Test]
    public async Task Install_NamesTheModuleAfterTheAssembly()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        await Assert.That(PyExportRuntime.Install(typeof(ExportedCounter).Assembly)).IsEqualTo("pydotnet_tests");
    }

    [Test]
    public async Task Install_IsIdempotent()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(Install_IsIdempotent), """
            import pydotnet_tests
            first = pydotnet_tests.ExportedCounter
            """);

        Run(nameof(Install_IsIdempotent) + "_again", """
            import pydotnet_tests
            assert sorted(pydotnet_tests.__all__) == ['Buffers', 'DotNetMath', 'ExportedCounter', 'ExportedMath', 'ExportedPoint', 'ExportedToken', 'ForeignFactory', 'Frames', 'Locker', 'QueueOfString', 'Samples', 'Stream', 'StringBuilder', 'Vault'], pydotnet_tests.__all__
            """);
    }

    [Test]
    public async Task Constructor_DefaultsAndKeywords()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(Constructor_DefaultsAndKeywords), """
            from pydotnet_tests import ExportedCounter
            assert ExportedCounter().value == 0
            assert ExportedCounter(5).value == 5
            assert ExportedCounter(start=7).value == 7
            assert isinstance(ExportedCounter(), ExportedCounter)
            """);
    }

    [Test]
    public async Task Methods_BindPositionalKeywordAndDefaultArguments()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(Methods_BindPositionalKeywordAndDefaultArguments), """
            from pydotnet_tests import ExportedCounter
            c = ExportedCounter(1)
            assert c.add(2) == 3
            assert c.add(2, 3) == 9
            assert c.add(amount=1, times=10) == 19
            assert c.add(10_000) == ExportedCounter.MAX_VALUE
            """);
    }

    [Test]
    public async Task Methods_ReportBindingErrorsAsTypeError()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(Methods_ReportBindingErrorsAsTypeError), """
            from pydotnet_tests import ExportedCounter
            c = ExportedCounter()
            for call in (lambda: c.add(), lambda: c.add('x'), lambda: c.add(1, 2, 3)):
                try:
                    call()
                except TypeError as e:
                    assert 'ExportedCounter.add' in str(e), str(e)
                else:
                    raise AssertionError('expected TypeError')
            """);
    }

    [Test]
    public async Task Properties_GetAndSet_ReadOnlyRefusesAssignment()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(Properties_GetAndSet_ReadOnlyRefusesAssignment), """
            from pydotnet_tests import ExportedCounter
            c = ExportedCounter(4)
            c.value = 10
            assert c.value == 10 and c.doubled == 20
            assert c.label is None
            c.label = 'x'
            assert c.label == 'x'
            assert c.start == 4
            for name in ('doubled', 'start'):
                try:
                    setattr(c, name, 1)
                except AttributeError:
                    pass
                else:
                    raise AssertionError(name + ' should be read-only')
            try:
                c.not_a_member = 1
            except AttributeError:
                pass
            else:
                raise AssertionError('instances should have no __dict__')
            """);
    }

    [Test]
    public async Task StaticMethodsAndConstants_AreOnTheClass()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(StaticMethodsAndConstants_AreOnTheClass), """
            from pydotnet_tests import ExportedCounter, ExportedMath
            assert ExportedCounter.describe('a') == 'counter a'
            assert ExportedCounter(1).describe('b') == 'counter b'
            assert ExportedCounter.MAX_VALUE == 1000
            assert ExportedMath.square(7) == 49
            try:
                ExportedMath()
            except TypeError:
                pass
            else:
                raise AssertionError('a static class has no constructor')
            """);
    }

    [Test]
    public async Task ExportedInstances_RoundTripToTheSameObject()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(ExportedInstances_RoundTripToTheSameObject), """
            from pydotnet_tests import ExportedCounter
            a = ExportedCounter(2)
            b = a.copy()
            assert type(b) is ExportedCounter and b.value == 2
            assert a.is_same_as(a) and not a.is_same_as(b)
            assert ExportedCounter.total(a, ExportedCounter(3)) == 5
            assert a.echo(a).is_same_as(a)
            assert ExportedCounter.nothing() is None
            """);
    }

    [Test]
    public async Task WrongInstanceType_IsATypeError()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(WrongInstanceType_IsATypeError), """
            from pydotnet_tests import ExportedCounter, ExportedPoint
            try:
                ExportedCounter.total(ExportedCounter(), ExportedPoint(1, 2))
            except TypeError as e:
                assert 'ExportedCounter' in str(e), str(e)
            else:
                raise AssertionError('expected TypeError')
            """);
    }

    [Test]
    public async Task Collections_NullablesAndPyObject_Convert()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(Collections_NullablesAndPyObject_Convert), """
            from pydotnet_tests import ExportedCounter, ExportedMath
            c = ExportedCounter(3)
            assert c.range(3) == [3, 4, 5]
            assert c.sum_all([1, 2, 3]) == 6
            assert c.sum_all((4, 5)) == 9
            assert c.snapshot() == {'value': 3, 'start': 3}
            assert c.halve(9) == 4 and c.halve(None) is None
            marker = object()
            assert ExportedMath.pass_through(marker) is marker
            """);
    }

    [Test]
    public async Task Exceptions_SurfaceInPython()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(Exceptions_SurfaceInPython), """
            from pydotnet_tests import ExportedCounter
            try:
                ExportedCounter().fail()
            except Exception as e:
                assert 'counter failure' in str(e), str(e)
            else:
                raise AssertionError('expected an exception')
            """);
    }

    [Test]
    public async Task AsyncMethod_IsAwaitable()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(AsyncMethod_IsAwaitable), """
            import asyncio
            from pydotnet_tests import ExportedCounter
            c = ExportedCounter(1)
            async def main():
                return await c.add_later_async(4)
            assert asyncio.run(main()) == 5
            assert c.value == 5
            """);
    }

    [Test]
    public async Task StrEqualityAndHash_FollowTheDotNetObject()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(StrEqualityAndHash_FollowTheDotNetObject), """
            from pydotnet_tests import ExportedCounter, ExportedPoint
            c = ExportedCounter(3)
            assert str(c) == 'Counter(3)'
            assert repr(c).startswith('<pydotnet_tests.ExportedCounter object')
            assert c.copy() != c and c.echo(c) == c
            p = ExportedPoint(3, 4)
            assert p == ExportedPoint(3.0, 4.0) and hash(p) == hash(ExportedPoint(3, 4))
            assert p.x == 3 and p.length() == 5
            assert len({p, ExportedPoint(3, 4), ExportedPoint(1, 1)}) == 2
            """);
    }

    [Test]
    public async Task NamingAttributes_AreHonoured()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(NamingAttributes_AreHonoured), """
            from pydotnet_tests import ExportedCounter
            c = ExportedCounter(5)
            c.reset_to_zero()
            assert c.value == 0
            assert not hasattr(c, 'hidden') and not hasattr(c, 'reset')
            """);
    }

    [Test]
    public async Task Docstrings_ComeFromXmlComments()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(Docstrings_ComeFromXmlComments), """
            from pydotnet_tests import ExportedCounter
            assert ExportedCounter.__doc__ == 'A counter exported to Python.', repr(ExportedCounter.__doc__)
            assert ExportedCounter.add.__doc__ == 'Adds amount, times times over.', ExportedCounter.add.__doc__
            assert ExportedCounter.value.__doc__ == 'The current value.', repr(ExportedCounter.value.__doc__)
            """);
    }

    [Test]
    public async Task NoPublicConstructor_CannotBeCreatedFromPython()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(NoPublicConstructor_CannotBeCreatedFromPython), """
            from pydotnet_tests import ExportedToken
            assert ExportedToken.create().answer == 42
            try:
                ExportedToken()
            except TypeError as e:
                assert 'no public constructor' in str(e), str(e)
            else:
                raise AssertionError('expected TypeError')
            """);
    }

    [Test]
    public async Task ExportedClasses_CannotBeSubclassed()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(ExportedClasses_CannotBeSubclassed), """
            from pydotnet_tests import ExportedCounter
            try:
                class Sub(ExportedCounter):
                    pass
            except TypeError as e:
                assert 'cannot be subclassed' in str(e), str(e)
            else:
                raise AssertionError('expected TypeError')
            """);
    }

    [Test]
    public async Task ExportedInstance_ConvertsWithoutAnExplicitInstall()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        _ = PyExportRuntime.Install(typeof(ExportedCounter).Assembly);

        using var interp = PyRuntime.CreateInterpreter();
        using var module = interp.ImportModule("pydotnet_tests");
        using var counter = module.Call("ExportedCounter", 9);

        using var value = counter.GetAttr("value");

        await Assert.That(value.As<int>()).IsEqualTo(9);
        await Assert.That(counter.As<ExportedCounter>().Value).IsEqualTo(9);
    }

    [Test]
    public async Task Handles_RoundTripToTheSameObject()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(Handles_RoundTripToTheSameObject), """
            from _pydotnet_exports import Handle
            from pydotnet_tests import Vault
            secret = Vault.seal('s3')
            assert type(secret) is Handle, type(secret)
            assert Vault.open(secret) == 's3'
            assert Vault.same(secret, secret) and not Vault.same(secret, Vault.seal('s3'))
            assert repr(secret) == '<pydotnet.Handle PyDotNet.Tests.Exports.Secret>', repr(secret)
            assert secret == secret and secret != Vault.seal('s3') and hash(secret) == hash(secret)
            assert Vault.address('https://example.org/').__class__ is Handle
            """);
    }

    [Test]
    public async Task Handles_WrongTypeIsATypeError_AndNoneIsNull()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(Handles_WrongTypeIsATypeError_AndNoneIsNull), """
            from pydotnet_tests import Vault, ExportedCounter
            for wrong in (None, 42, 'text', Vault.address('https://example.org/'), ExportedCounter()):
                try:
                    Vault.open(wrong)
                except TypeError as e:
                    assert "Vault.open() argument 'secret'" in str(e), str(e)
                    assert 'PyDotNet.Tests.Exports.Secret' in str(e), str(e)
                else:
                    raise AssertionError(f'expected TypeError for {wrong!r}')
            assert Vault.open_or_default() == 'nothing'
            assert Vault.open_or_default(None) == 'nothing'
            assert Vault.open_or_default(Vault.seal('x')) == 'x'
            """);
    }

    [Test]
    public async Task Handles_FromAsyncMethodsAndProperties()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(Handles_FromAsyncMethodsAndProperties), """
            import asyncio
            from _pydotnet_exports import Handle
            from pydotnet_tests import Locker, Vault
            async def seal():
                return await Vault.seal_later_async('later')
            secret = asyncio.run(seal())
            assert type(secret) is Handle and Vault.open(secret) == 'later'
            locker = Locker()
            assert locker.contents is None
            locker.contents = secret
            assert Vault.same(locker.contents, secret)
            locker.contents = None
            assert locker.contents is None
            try:
                locker.contents = 'not a secret'
            except TypeError as e:
                assert 'Locker.contents value' in str(e), str(e)
            else:
                raise AssertionError('expected TypeError')
            """);
    }

    [Test]
    public async Task Handles_CannotBeCreatedOrSubclassed_AndAreSubscriptable()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(Handles_CannotBeCreatedOrSubclassed_AndAreSubscriptable), """
            from typing import Literal
            from _pydotnet_exports import Handle
            for attempt in (lambda: Handle(), lambda: type('Sub', (Handle,), {})):
                try:
                    attempt()
                except TypeError:
                    pass
                else:
                    raise AssertionError('expected TypeError')
            alias = Handle[Literal['System.Uri']]
            assert alias.__origin__ is Handle
            """);
    }

    [Test]
    public async Task ForeignTypes_AreUsableFromPython()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(ForeignTypes_AreUsableFromPython), """
            from pydotnet_tests import StringBuilder, QueueOfString, DotNetMath
            sb = StringBuilder()
            assert sb.append('a').append('b') is not None
            assert str(sb) == 'ab', str(sb)
            assert sb.length == 2
            sb.length = 1
            assert str(sb) == 'a'

            q = QueueOfString()
            q.enqueue('x')
            q.enqueue('y')
            assert q.count == 2
            assert q.dequeue() == 'x'
            assert q.peek() == 'y'

            # Overloads: the double one, which takes Python ints and floats alike.
            assert DotNetMath.max(2, 3.5) == 3.5
            assert DotNetMath.abs(-4) == 4.0
            """);
    }

    [Test]
    public async Task ForeignTypes_ArriveAsTheirClass_AndPassBack()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(ForeignTypes_ArriveAsTheirClass_AndPassBack), """
            from pydotnet_tests import ForeignFactory, QueueOfString, Stream, StringBuilder
            sb = ForeignFactory.builder('hello')
            assert type(sb) is StringBuilder, type(sb)
            assert str(sb.append('!')) == 'hello!'

            # A MemoryStream arrives as the exported Stream, its nearest exported base.
            stream = ForeignFactory.memory(b'abc')
            assert type(stream) is Stream, type(stream)
            assert stream.length == 3
            assert stream.read_byte() == ord('a')

            q = QueueOfString()
            q.enqueue('a')
            q.enqueue('b')
            assert ForeignFactory.join(q) == 'a,b'

            # Abstract: not constructible from Python.
            try:
                Stream()
            except TypeError:
                pass
            else:
                raise AssertionError('expected TypeError')
            """);
    }

    [Test]
    public async Task SpanParameters_BorrowTheBuffer_WithoutCopying()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(SpanParameters_BorrowTheBuffer_WithoutCopying), """
            import array
            from pydotnet_tests import Buffers
            assert Buffers.sum(array.array('d', [1.5, 2.5])) == 4.0
            assert Buffers.sum_int64(array.array('q', [1, 2, 3])) == 6
            assert Buffers.length(b'abc') == 3
            assert Buffers.length(bytearray(5)) == 5
            assert Buffers.length(memoryview(b'xy')) == 2
            assert Buffers.sum(array.array('d')) == 0.0

            # Writes land in Python's own memory: nothing was copied.
            floats = array.array('f', [1, 2, 3])
            Buffers.scale(floats, 2.0)
            assert list(floats) == [2.0, 4.0, 6.0], list(floats)

            ints = array.array('i', [0, 0, 0])
            Buffers.fill(ints, 7)
            assert list(ints) == [7, 7, 7]
            Buffers.fill(memoryview(ints)[1:], 9)
            assert list(ints) == [7, 9, 9], list(ints)
            """);
    }

    [Test]
    public async Task SpanParameters_RefuseWhatTheyCannotBorrow()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(SpanParameters_RefuseWhatTheyCannotBorrow), """
            import array
            from pydotnet_tests import Buffers

            def refused(call, *fragments):
                try:
                    call()
                except TypeError as e:
                    message = str(e)
                    for fragment in fragments:
                        assert fragment in message, message
                else:
                    raise AssertionError('expected TypeError')

            # Element type: a float32 buffer is not float64, nor int64 float64.
            refused(lambda: Buffers.sum(array.array('f', [1.0])), "Buffers.sum() argument 'values'", "format 'f'")
            refused(lambda: Buffers.sum(array.array('q', [1])), "format 'q'")
            refused(lambda: Buffers.fill(array.array('I', [1]), 0), "format 'I'")

            # Span<T> writes, so a read-only buffer is refused.
            refused(lambda: Buffers.fill(memoryview(array.array('i', [1])).toreadonly(), 0), 'read-only')
            refused(lambda: Buffers.scale(bytes(4), 1.0), 'read-only')

            # A strided view has gaps a span cannot skip.
            refused(lambda: Buffers.sum(memoryview(array.array('d', [1, 2, 3, 4]))[::2]), 'not contiguous')

            refused(lambda: Buffers.sum(None), 'got None')
            refused(lambda: Buffers.sum(42), "Python 'int'", 'buffer protocol')
            """);
    }

    [Test]
    public async Task SpanParameters_AcceptNumPyArrays()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(SpanParameters_AcceptNumPyArrays), """
            try:
                import numpy as np
            except ImportError:
                np = None
            if np is not None:
                from pydotnet_tests import Buffers
                assert Buffers.sum(np.arange(5, dtype=np.float64)) == 10.0
                a = np.ones(4, dtype=np.float32)
                Buffers.scale(a, 3.0)
                assert a.tolist() == [3.0, 3.0, 3.0, 3.0]
                try:
                    Buffers.sum(np.arange(6, dtype=np.float64).reshape(2, 3).T)
                except TypeError:
                    pass
                else:
                    raise AssertionError('expected TypeError for a transposed array')
            """);
    }

    [Test]
    public async Task MemoryResults_AreLentWithoutCopying()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(MemoryResults_AreLentWithoutCopying), """
            import gc
            from pydotnet_tests import Samples
            s = Samples()

            values = s.values
            assert isinstance(values, memoryview)
            assert values.readonly and values.format == 'd' and values.itemsize == 8
            assert values.tolist() == [1.5, 2.5, 3.5]
            try:
                values[0] = 0.0
            except TypeError:
                pass
            else:
                raise AssertionError('a ReadOnlyMemory view must be read-only')

            # Writes land in .NET's own array: nothing was copied.
            scratch = s.scratch()
            assert not scratch.readonly and scratch.format == 'f'
            scratch[1] = 2.5
            scratch[3] = 4.0
            assert s.scratch_sum() == 6.5

            b = Samples.bytes()
            assert b.format == 'B' and bytes(b) == b'abc' and b.readonly

            empty = Samples.empty()
            assert len(empty) == 0 and empty.format == 'q'

            assert Samples.largest().tolist() == [2**64 - 1]

            import asyncio
            async def load():
                return await Samples.load_async()

            loaded = asyncio.run(load())
            assert isinstance(loaded, memoryview) and loaded.tolist() == [1, 2, 3]
            """);
    }

    [Test]
    public async Task MemoryResults_StayPinnedUntilPythonReleasesThem()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(MemoryResults_StayPinnedUntilPythonReleasesThem), """
            import gc
            from pydotnet_tests import Samples
            assert Samples.outstanding_pins('lifetime') == 0

            view = Samples.tracked('lifetime', 1000)
            assert Samples.outstanding_pins('lifetime') == 1

            # .NET holds nothing else: the pin alone keeps the memory valid through a GC.
            Samples.collect_garbage()
            assert view[999] == 999 and sum(view) == sum(range(1000))

            # A slice holds it too, after the original view is gone.
            tail = view[990:]
            del view
            gc.collect()
            Samples.collect_garbage()
            assert Samples.outstanding_pins('lifetime') == 1
            assert tail.tolist() == list(range(990, 1000))

            del tail
            gc.collect()
            assert Samples.outstanding_pins('lifetime') == 0, Samples.outstanding_pins('lifetime')

            # A released view refuses access rather than reading unpinned memory.
            view = Samples.tracked('lifetime', 3)
            view.release()
            gc.collect()
            assert Samples.outstanding_pins('lifetime') == 0
            """);
    }

    [Test]
    public async Task MemoryResults_WrapAsNumPyArraysWithoutCopying()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(MemoryResults_WrapAsNumPyArraysWithoutCopying), """
            try:
                import numpy as np
            except ImportError:
                np = None
            if np is not None:
                import gc
                from pydotnet_tests import Samples
                s = Samples()

                a = np.asarray(s.scratch())
                assert a.dtype == np.float32 and a.shape == (4,)
                a[:] = 1.0
                assert s.scratch_sum() == 4.0

                v = np.asarray(s.values)
                assert v.dtype == np.float64 and not v.flags.writeable

                # The array alone keeps the memory pinned.
                t = np.frombuffer(Samples.tracked('numpy', 10), dtype=np.int32)
                gc.collect()
                assert Samples.outstanding_pins('numpy') == 1 and t.sum() == 45
                del t
                gc.collect()
                assert Samples.outstanding_pins('numpy') == 0
            """);
    }

    [Test]
    public async Task ArrowData_CrossesWithoutCopying()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(ArrowData_CrossesWithoutCopying), """
            try:
                import pyarrow as pa
            except ImportError:
                pa = None
            if pa is not None:
                import pydotnet_tests
                from pydotnet_tests import Frames

                # In: a RecordBatch, a Table and a reader, read where pyarrow put them.
                batch = pa.record_batch({'x': pa.array([1, 2, 3], pa.int64())})
                assert Frames.sum(batch, 'x') == 6
                assert Frames.address(batch, 'x') == batch.column(0).buffers()[1].address
                assert Frames.sum(pa.table(batch), 'x') == 6
                table = pa.concat_tables([pa.table(batch)] * 3)
                assert Frames.count_rows(table) == 9
                assert Frames.count_rows(pa.RecordBatchReader.from_batches(batch.schema, [batch, batch])) == 6

                # Out: a batch, a stream of several, and a task's batch.
                t = pa.table(Frames.squares(4))
                assert t.column('square').to_pylist() == [0, 1, 4, 9]
                assert t.column('label').to_pylist() == ['row 0', 'row 1', 'row 2', 'row 3']
                streamed = pa.table(Frames.stream(3, 2))
                assert streamed.num_rows == 6 and streamed.column('square').to_pylist()[-1] == 25

                import asyncio
                async def load():
                    return await Frames.squares_async(2)
                assert pa.table(asyncio.run(load())).num_rows == 2

                # A result outlives the .NET objects behind it.
                kept = pa.table(Frames.squares(1000))
                import gc; gc.collect()
                assert kept.column('square')[999].as_py() == 999 * 999
            """);
    }

    [Test]
    public async Task ArrowData_ReturnedArguments_AreHandedOver()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(ArrowData_ReturnedArguments_AreHandedOver), """
            try:
                import pyarrow as pa
            except ImportError:
                pa = None
            if pa is not None:
                from pydotnet_tests import Frames
                batch = pa.record_batch({'x': pa.array(range(100), pa.int64())})

                # The wrapper must not release what the method returned.
                echoed = pa.table(Frames.echo(batch))
                assert echoed.column('x').to_pylist() == list(range(100))
                assert Frames.echo() is None

                passed = pa.table(Frames.pass_(pa.table(batch)))
                assert passed.num_rows == 100
            """);
    }

    [Test]
    public async Task ArrowData_IsRefusedWhenItIsNotArrow()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(ArrowData_IsRefusedWhenItIsNotArrow), """
            from pydotnet_tests import Frames

            def refused(call, *fragments):
                try:
                    call()
                except TypeError as e:
                    for fragment in fragments:
                        assert fragment in str(e), str(e)
                else:
                    raise AssertionError('expected TypeError')

            refused(lambda: Frames.sum([1, 2], 'x'), "Frames.sum() argument 'batch'", "Python 'list'")
            refused(lambda: Frames.count_rows(None), 'got None')

            try:
                import pyarrow as pa
            except ImportError:
                pa = None
            if pa is not None:
                b = pa.record_batch({'x': pa.array([1], pa.int64())})
                many = pa.RecordBatchReader.from_batches(b.schema, [b, b])
                refused(lambda: Frames.sum(many, 'x'), 'more than one', 'IArrowArrayStream')

                # A result is read once.
                s = Frames.squares(1)
                assert 'unread' in repr(s) and (type(s).__module__, type(s).__name__) == ('pydotnet', 'ArrowStream')
                pa.table(s)
                try:
                    pa.table(s)
                except RuntimeError as e:
                    assert 'already been read' in str(e)
                else:
                    raise AssertionError('expected RuntimeError on a second read')
            """);
    }

    [Test]
    public async Task ArrowData_AcceptsPolarsFrames()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        Run(nameof(ArrowData_AcceptsPolarsFrames), """
            try:
                import polars as pl
            except ImportError:
                pl = None
            if pl is not None and hasattr(pl.DataFrame, '__arrow_c_stream__'):
                from pydotnet_tests import Frames
                df = pl.DataFrame({'x': [1, 2, 3, 4]}, schema={'x': pl.Int64})
                assert Frames.count_rows(df) == 4
                assert Frames.sum(df, 'x') == 10
                back = pl.from_arrow(__import__('pyarrow').table(Frames.squares(3))) if __import__('importlib').util.find_spec('pyarrow') else None
                if back is not None:
                    assert back['square'].to_list() == [0, 1, 4]
            """);
    }

    [Test]
    public async Task AssemblyWithoutExports_IsRefused()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        await Assert.That(() => PyExportRuntime.Install(typeof(PyRuntime).Assembly))
            .Throws<PyInteropException>();
    }
}
