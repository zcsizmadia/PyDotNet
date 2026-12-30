using PyDotNet.DataFrames.Materialization;

namespace PyDotNet.DataFrames.Internal;

/// <summary>
/// Which constructor builds the records and which column feeds which member, worked out
/// once from the schema. Both the reflection path and generated materializers use it, so
/// they match the same columns and fail the same way.
/// </summary>
internal sealed class RecordPlan
{
    private RecordPlan(RecordShape shape, int constructor, ColumnInfo?[] columns, int[] bound)
    {
        Shape = shape;
        Constructor = constructor;
        Columns = columns;
        Bound = bound;
    }

    internal RecordShape Shape { get; }

    /// <summary>The chosen constructor's index, or -1 for a struct's default value.</summary>
    internal int Constructor { get; }

    /// <summary>The column feeding each member, by member index; null for an unbound member.</summary>
    internal ColumnInfo?[] Columns { get; }

    /// <summary>The bound members' indexes: the constructor's parameters, then properties.</summary>
    internal int[] Bound { get; }

    internal static RecordPlan Create(RecordShape shape, IReadOnlyList<ColumnInfo> schema)
    {
        var members = shape.Members;
        var parameters = new List<int>[shape.ConstructorCount];
        for (var k = 0; k < parameters.Length; k++)
        {
            parameters[k] = [];
        }

        for (var i = 0; i < members.Count; i++)
        {
            if (!members[i].IsProperty)
            {
                parameters[members[i].Constructor].Add(i);
            }
        }

        var constructor = ChooseConstructor(shape, parameters, schema);
        var columns = new ColumnInfo?[members.Count];
        var bound = new List<int>();
        var boundNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (var i in constructor < 0 ? [] : parameters[constructor])
        {
            columns[i] = Bind(shape, i, Match(schema, members[i].Name)!.Value);
            bound.Add(i);
            boundNames.Add(Normalize(members[i].Name));
        }

        for (var i = 0; i < members.Count; i++)
        {
            if (members[i].IsProperty
                && !boundNames.Contains(Normalize(members[i].Name))
                && Match(schema, members[i].Name) is { } column)
            {
                columns[i] = Bind(shape, i, column);
                bound.Add(i);
            }
        }

        if (bound.Count == 0 && schema.Count > 0)
        {
            throw new InvalidOperationException(
                $"No column matches a constructor parameter or settable property of {shape.Type.Name}. "
                + $"Columns: {string.Join(", ", schema.Select(c => c.Name))}.");
        }

        return new RecordPlan(shape, constructor, columns, [.. bound]);
    }

    /// <summary>
    /// The constructor with the most parameters that all match a column. A struct with
    /// none that match uses its default value (-1).
    /// </summary>
    private static int ChooseConstructor(RecordShape shape, List<int>[] parameters, IReadOnlyList<ColumnInfo> schema)
    {
        var members = shape.Members;
        var byLength = Enumerable.Range(0, parameters.Length)
            .OrderByDescending(k => parameters[k].Count)
            .ToArray();

        foreach (var k in byLength)
        {
            if (parameters[k].All(i => Match(schema, members[i].Name) is not null))
            {
                return k;
            }
        }

        if (shape.Type.IsValueType)
        {
            return -1;
        }

        var missing = byLength.Length == 0
            ? "it has no public constructor"
            : "no column matches "
                + string.Join(", ", parameters[byLength[0]]
                    .Where(i => Match(schema, members[i].Name) is null)
                    .Select(i => $"'{members[i].Name}'"));

        throw new InvalidOperationException(
            $"Can't construct {shape.Type.Name} from the columns {string.Join(", ", schema.Select(c => c.Name))}: "
            + $"{missing}.");
    }

    private static ColumnInfo Bind(RecordShape shape, int index, ColumnInfo column)
    {
        var member = shape.Members[index];
        var target = Nullable.GetUnderlyingType(member.Type) ?? member.Type;
        if (!RecordMapper.CanRead(column, target))
        {
            var dtype = column.DType == ColumnDType.Dictionary ? $"Dictionary of {column.ValueType}" : column.DType.ToString();
            throw new InvalidOperationException(
                $"Column '{column.Name}' ({dtype}) can't be read into {shape.Type.Name}.{member.Name}, "
                + $"which is {member.Type.Name}.");
        }

        return column;
    }

    /// <summary>
    /// The column whose name equals <paramref name="member"/>, or failing that the single one
    /// that matches it ignoring case and underscores (<c>first_name</c> for <c>FirstName</c>).
    /// </summary>
    private static ColumnInfo? Match(IReadOnlyList<ColumnInfo> schema, string member)
    {
        foreach (var column in schema)
        {
            if (string.Equals(column.Name, member, StringComparison.Ordinal))
            {
                return column;
            }
        }

        var key = Normalize(member);
        ColumnInfo? found = null;
        foreach (var column in schema.Where(c => Normalize(c.Name) == key))
        {
            if (found is not null)
            {
                throw new InvalidOperationException(
                    $"Both '{found.Value.Name}' and '{column.Name}' match '{member}'. Rename one, or "
                    + "select the columns you need first.");
            }

            found = column;
        }

        return found;
    }

    private static string Normalize(string name) =>
        name.Replace("_", string.Empty, StringComparison.Ordinal).ToUpperInvariant();

    /// <summary>The error for a null in a member that can't hold one.</summary>
    internal InvalidOperationException NullError(int member, long row)
    {
        var m = Shape.Members[member];
        return new InvalidOperationException(
            $"Row {row} of column '{Columns[member]!.Value.Name}' is null, but {Shape.Type.Name}.{m.Name} "
            + $"is {m.Type.Name}, which can't hold it. Make it {m.Type.Name}?.");
    }

    /// <summary>The error for a value that doesn't fit its member.</summary>
    internal OverflowException OverflowError(int member, long row, OverflowException inner)
    {
        var m = Shape.Members[member];
        return new OverflowException(
            $"Row {row} of column '{Columns[member]!.Value.Name}' doesn't fit {Shape.Type.Name}.{m.Name}, "
            + $"which is {m.Type.Name}.",
            inner);
    }
}
