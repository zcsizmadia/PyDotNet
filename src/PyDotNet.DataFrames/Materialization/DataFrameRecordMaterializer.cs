using System.ComponentModel;
using System.Runtime.CompilerServices;

using PyDotNet.DataFrames.Internal;

namespace PyDotNet.DataFrames.Materialization;

/// <summary>
/// Builds instances of <typeparamref name="T"/> from Arrow batches without reflection. The
/// source generator emits one for each <see cref="DataFrameRecordAttribute"/> type; there
/// is no need to write one by hand.
/// </summary>
/// <typeparam name="T">The record type.</typeparam>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class DataFrameRecordMaterializer<T>
{
    /// <summary>Creates a materializer for the type <paramref name="shape"/> describes.</summary>
    /// <param name="shape">The type's constructors and settable properties.</param>
    protected DataFrameRecordMaterializer(RecordShape shape)
    {
        ArgumentNullException.ThrowIfNull(shape);
        if (shape.Type != typeof(T))
        {
            throw new ArgumentException($"The shape describes {shape.Type.Name}, not {typeof(T).Name}.", nameof(shape));
        }

        Shape = shape;
    }

    /// <summary>The type's constructors and settable properties.</summary>
    public RecordShape Shape { get; }

    /// <summary>Appends one record per row of <paramref name="batch"/> to <paramref name="records"/>.</summary>
    /// <param name="batch">The batch's columns, read into the members' types.</param>
    /// <param name="records">The list to append to.</param>
    protected internal abstract void ReadBatch(RecordBatchView batch, List<T> records);

    internal List<T> Read(ArrowBatchReader reader)
    {
        var plan = RecordPlan.Create(Shape, reader.Schema);
        var records = new List<T>();
        var rowsBefore = 0L;

        foreach (var batch in reader)
        {
            var view = new RecordBatchView(plan, batch, rowsBefore);
            ReadBatch(view, records);
            rowsBefore += view.RowCount;
        }

        return records;
    }
}

/// <summary>
/// The registry of generated <see cref="DataFrameRecordMaterializer{T}"/>s, which
/// <see cref="DataFrame.ToRecords{T}"/> consults before falling back to reflection.
/// Generated code registers into it from a module initializer.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class DataFrameRecords
{
    /// <summary>Makes <see cref="DataFrame.ToRecords{T}"/> use <paramref name="materializer"/> for <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The record type.</typeparam>
    /// <param name="materializer">The materializer.</param>
    public static void Register<T>(DataFrameRecordMaterializer<T> materializer)
    {
        ArgumentNullException.ThrowIfNull(materializer);
        Registered<T>.Instance = materializer;
    }

    /// <summary>Whether <typeparamref name="T"/> has a generated materializer.</summary>
    /// <typeparam name="T">The record type.</typeparam>
    /// <returns><see langword="true"/> if <see cref="DataFrame.ToRecords{T}"/> skips reflection for it.</returns>
    public static bool IsRegistered<T>() => Find<T>() is not null;

    internal static DataFrameRecordMaterializer<T>? Find<T>()
    {
        if (!Registered<T>.Initialized)
        {
            // The materializer registers from its assembly's module initializer, which runs on
            // the first use of anything in that assembly. A type named only as a generic
            // argument doesn't count, so run it here.
            RuntimeHelpers.RunModuleConstructor(typeof(T).Module.ModuleHandle);
            Registered<T>.Initialized = true;
        }

        return Registered<T>.Instance;
    }

    private static class Registered<T>
    {
        internal static volatile DataFrameRecordMaterializer<T>? Instance;
        internal static volatile bool Initialized;
    }
}
