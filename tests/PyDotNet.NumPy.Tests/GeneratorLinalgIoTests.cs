using PyDotNet.NumPy.Tests.Infrastructure;
using PyDotNet.Runtime;

namespace PyDotNet.NumPy.Tests;

/// <summary>random.Generator, linalg, .npy/.npz I/O, FromPyObject and ToString (#208).</summary>
public sealed class GeneratorLinalgIoTests
{
    [Before(Class)]
    public static async Task RequireNumpy() => await PythonEnvironment.SkipIfNumpyUnavailableAsync();

    private static string Values(NdArray a) => string.Join(",", a.ToArray<double>().Select(v => Math.Round(v, 6)));

    // ── Generator ─────────────────────────────────────────────────────────

    [Test]
    public async Task Generator_SameSeed_SameDraws_IndependentOfTheGlobalState()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);

        using var first = np.Random.CreateGenerator(42);
        using var a = first.Normal([5]);
        np.Random.Seed(1);
        using var noise = np.Random.Normal([100]); // draws from the global state in between
        using var second = np.Random.CreateGenerator(42);
        using var b = second.Normal([5]);

        await Assert.That(Values(a)).IsEqualTo(Values(b));
    }

    [Test]
    public async Task Generator_Integers_Choice_Shuffle_Permutation()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        using var rng = np.Random.CreateGenerator(7);

        using var dice = rng.Integers(1, 6, [1000], NumpyDType.Int32, endpoint: true);
        var rolls = dice.ToArray<int>();
        using var picks = rng.Choice(10, [10], replace: false);
        using var perm = rng.Permutation(5);
        using var uniform = rng.Uniform([100], 2, 3);
        using var unit = rng.Random([100]);

        double[] data = [1, 2, 3, 4, 5, 6];
        using var memory = np.FromMemory<double>(data.AsMemory());
        rng.Shuffle(memory);

        await Assert.That(dice.DType).IsEqualTo(NumpyDType.Int32);
        await Assert.That(rolls.Min()).IsEqualTo(1);
        await Assert.That(rolls.Max()).IsEqualTo(6);
        await Assert.That(picks.ToArray<long>().Order()).IsEquivalentTo(Enumerable.Range(0, 10).Select(i => (long)i));
        await Assert.That(perm.ToArray<long>().Order()).IsEquivalentTo(new long[] { 0, 1, 2, 3, 4 });
        await Assert.That(uniform.ToArray<double>().All(v => v is >= 2 and < 3)).IsTrue();
        await Assert.That(unit.ToArray<double>().All(v => v is >= 0 and < 1)).IsTrue();
        await Assert.That(data.Order()).IsEquivalentTo(new double[] { 1, 2, 3, 4, 5, 6 });
    }

    // ── linalg ────────────────────────────────────────────────────────────

    [Test]
    public async Task Linalg_InvSolveDetNorm()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        using var a = np.FromSpan<double>([4, 7, 2, 6], [2, 2]);
        using var b = np.FromSpan<double>([1, 2]);

        using var inv = np.Linalg.Inv(a);
        using var x = np.Linalg.Solve(a, b);
        using var v = np.FromSpan<double>([3, 4]);

        await Assert.That(Values(inv)).IsEqualTo("0.6,-0.7,-0.2,0.4");
        await Assert.That(Values(x)).IsEqualTo("-0.8,0.6");
        await Assert.That(Math.Round(np.Linalg.Det(a), 9)).IsEqualTo(10d);
        await Assert.That(np.Linalg.Norm(v)).IsEqualTo(5d);
    }

    [Test]
    public async Task Linalg_Decompositions()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        using var sym = np.FromSpan<double>([2, 1, 1, 2], [2, 2]);

        var (values, vectors) = np.Linalg.Eigh(sym);
        var (u, s, vh) = np.Linalg.Svd(sym);
        var (q, r) = np.Linalg.Qr(sym);
        var (eigValues, eigVectors) = np.Linalg.Eig(sym);
        using (values) using (vectors) using (u) using (s) using (vh) using (q) using (r) using (eigValues) using (eigVectors)
        {
            await Assert.That(Values(values)).IsEqualTo("1,3");
            await Assert.That(vectors.Shape).IsEquivalentTo(new long[] { 2, 2 });
            await Assert.That(Values(s)).IsEqualTo("3,1");
            await Assert.That(u.Shape).IsEquivalentTo(new long[] { 2, 2 });
            using var qr = np.MatMul(q, r);
            await Assert.That(Values(qr)).IsEqualTo("2,1,1,2");
            await Assert.That(eigValues.ElementCount).IsEqualTo(2L);
        }
    }

    [Test]
    public async Task Linalg_Lstsq_FitsALine()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        // y = 2x + 1 at x = 0..3, as [x, 1] rows.
        using var a = np.FromSpan<double>([0, 1, 1, 1, 2, 1, 3, 1], [4, 2]);
        using var y = np.FromSpan<double>([1, 3, 5, 7]);

        var (solution, rank) = np.Linalg.Lstsq(a, y);
        using (solution)
        {
            await Assert.That(Values(solution)).IsEqualTo("2,1");
            await Assert.That(rank).IsEqualTo(2L);
        }
    }

    [Test]
    public async Task Linalg_SingularMatrix_ThrowsTheTypedException()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        using var singular = np.FromSpan<double>([1, 2, 2, 4], [2, 2]);

        var ex = Assert.Throws<NumpyLinAlgException>(() => np.Linalg.Inv(singular));

        await Assert.That(ex!.Message).Contains("Singular matrix");
        await Assert.That(ex.InnerException).IsTypeOf<PyDotNet.Exceptions.PythonException>();
    }

    // ── I/O ───────────────────────────────────────────────────────────────

    [Test]
    public async Task SaveLoad_AndSavezLoadNpz_RoundTrip()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        var dir = Directory.CreateTempSubdirectory("pdn-npy-").FullName;
        try
        {
            using var a = np.FromSpan<double>([1, 2, 3, 4], [2, 2]);
            using var b = np.FromSpan<long>([7, 8, 9]);

            var npy = Path.Combine(dir, "a.npy");
            np.Save(npy, a);
            using var loaded = np.Load(npy);

            var npz = Path.Combine(dir, "both.npz");
            np.Savez(npz, new Dictionary<string, NdArray> { ["weights"] = a, ["ids"] = b }, compressed: true);
            var all = np.LoadNpz(npz);
            try
            {
                await Assert.That(loaded.Shape).IsEquivalentTo(new long[] { 2, 2 });
                await Assert.That(Values(loaded)).IsEqualTo("1,2,3,4");
                await Assert.That(string.Join(",", all.Keys.Order())).IsEqualTo("ids,weights");
                await Assert.That(string.Join(",", all["ids"].ToArray<long>())).IsEqualTo("7,8,9");
                await Assert.That(Values(all["weights"])).IsEqualTo("1,2,3,4");
            }
            finally
            {
                foreach (var array in all.Values)
                {
                    array.Dispose();
                }
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task Load_RefusesPickledObjectArrays()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        var dir = Directory.CreateTempSubdirectory("pdn-npy-").FullName;
        try
        {
            var path = Path.Combine(dir, "objects.npy").Replace("\\", "/", StringComparison.Ordinal);
            interp.Execute($"import numpy as _np; _np.save('{path}', _np.array([{{'a': 1}}], dtype=object), allow_pickle=True); del _np");

            await Assert.That(() => np.Load(path)).Throws<PyDotNet.Exceptions.PythonException>();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // ── Small items ───────────────────────────────────────────────────────

    [Test]
    public async Task FromPyObject_WrapsARawArray_AndToStringIsTheRepr()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        using var raw = interp.Evaluate("__import__('numpy').arange(3.0)");

        using var wrapped = NdArray.FromPyObject(raw);
        using var notArray = interp.Evaluate("[1, 2]");

        await Assert.That(wrapped.ToString()).IsEqualTo("array([0., 1., 2.])");
        await Assert.That(() => NdArray.FromPyObject(notArray)).Throws<ArgumentException>();
    }
}
