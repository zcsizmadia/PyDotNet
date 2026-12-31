namespace PyDotNet;

/// <summary>
/// Asks the PyDotNet source generator to generate the conversion from Python to
/// <see cref="Type"/> ahead of time, so that it works under NativeAOT and trimming.
/// </summary>
/// <remarks>
/// <para>
/// PyDotNet already generates a conversion for every type it can see a compilation use: the
/// type arguments of calls into PyDotNet, such as <c>As&lt;List&lt;int&gt;&gt;()</c>, and
/// the parameter and return types of delegates passed to it. Name here only the types it
/// can't see, such as one passed as a <see cref="System.Type"/> at run time.
/// </para>
/// <code>
/// [assembly: PyConversion(typeof(List&lt;Point&gt;))]
/// </code>
/// </remarks>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class PyConversionAttribute : Attribute
{
    /// <param name="type">The .NET type Python values are converted to.</param>
    public PyConversionAttribute(Type type) => Type = type;

    /// <summary>The .NET type Python values are converted to.</summary>
    public Type Type { get; }
}
