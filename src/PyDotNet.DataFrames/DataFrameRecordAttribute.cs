namespace PyDotNet.DataFrames;

/// <summary>
/// Marks a class, record or struct for a build-time materializer, which
/// <see cref="DataFrame.ToRecords{T}"/> then uses instead of reflection.
/// </summary>
/// <remarks>
/// <para>
/// The PyDotNet source generator, which comes with the PyDotNet package, emits code that
/// calls the type's constructor and property setters directly and reads each column into a
/// typed array, so no value is boxed and nothing is invoked through reflection. The rules
/// are the same as without the attribute: the same columns match the same members, convert
/// the same way, and fail with the same errors.
/// </para>
/// <para>
/// The type must be visible to the rest of its assembly (not nested in a private type) and
/// can't be generic or abstract. Only its public constructors and its public settable or
/// <see langword="init"/> properties are used, as without the attribute.
/// </para>
/// <code>
/// [DataFrameRecord]
/// public sealed record Trade(string Symbol, double Price, long Quantity);
///
/// List&lt;Trade&gt; trades = df.ToRecords&lt;Trade&gt;();
/// </code>
/// </remarks>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
public sealed class DataFrameRecordAttribute : Attribute;
