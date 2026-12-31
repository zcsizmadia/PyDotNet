using System.Globalization;
using System.Text;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace PyDotNet.Generators;

/// <summary>
/// Analyzes one <c>[PyExport]</c> class and produces its registration, the static wrapper
/// methods Python calls, and its part of the stub.
/// </summary>
/// <remarks>
/// <para>
/// Every member goes through a generated static method rather than a lambda. The wrapper's
/// parameters carry the Python names and the original default values, and
/// <c>DelegateBridge</c> binds keyword arguments and fills in defaults from exactly those,
/// so the Python signature is decided here, at build time.
/// </para>
/// <para>
/// A class exported with <c>[assembly: PyExport(typeof(T))]</c> (<paramref name="foreign"/>)
/// is not the author's to change. What its projection cannot express is left out and
/// reported as information rather than failing the build, and of overloads sharing a name
/// the one Python reaches most naturally is exported (<see cref="ForeignExport.ByPreference"/>).
/// </para>
/// </remarks>
internal sealed class TypeEmitter(
    INamedTypeSymbol type,
    int index,
    TypeMapping mapping,
    List<Diagnostic> diagnostics,
    ForeignExport? foreign = null,
    INamedTypeSymbol? exportedBase = null,
    IReadOnlyList<INamedTypeSymbol>? exportedInterfaces = null)
{
    private readonly IReadOnlyList<INamedTypeSymbol> _interfaces = exportedInterfaces ?? [];

    // Func and Action carry at most 16 parameters.
    private const int MaxDelegateParameters = 16;

    private static readonly SymbolDisplayFormat _qualified = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private readonly Dictionary<string, ISymbol> _names = new(StringComparer.Ordinal);
    private readonly List<ISymbol> _exported = [];
    private readonly StringBuilder _members = new();
    private readonly StringBuilder _wrappers = new();
    private readonly StringBuilder _stubBody = new();
    private string _constructor = "null";
    private int _wrapperCount;
    private bool _failed;

    internal string PythonName { get; private set; } = type.Name;

    internal string Registration { get; private set; } = string.Empty;

    internal string Wrappers => _wrappers.ToString();

    internal string Stub { get; private set; } = string.Empty;

    /// <summary>
    /// The constructors, methods, properties and fields considered for export, whose
    /// signatures need conversions registered ahead of time under NativeAOT.
    /// </summary>
    internal IReadOnlyList<ISymbol> Exported => _exported;

    private string TypeName => type.ToDisplayString(_qualified);

    /// <summary>Returns <see langword="false"/> if the class cannot be exported at all.</summary>
    internal bool Analyze()
    {
        if (!CheckType())
        {
            return false;
        }

        PythonName = foreign is null
            ? type.TypeArguments.IsEmpty ? Naming.ExplicitName(type) ?? type.Name : Naming.ForeignName(type)
            : foreign.Name ?? Naming.ForeignName(type);
        if (!Naming.IsValidIdentifier(PythonName))
        {
            Report(Diagnostics.InvalidName, type, PythonName);
            return false;
        }

        var constructors = new List<IMethodSymbol>();

        // A foreign class's overloads, by Python name, in declaration order.
        var overloads = new Dictionary<string, List<IMethodSymbol>>(StringComparer.Ordinal);
        var overloadOrder = new List<string>();

        foreach (var member in Members())
        {
            if (!IsCandidate(member))
            {
                continue;
            }

            // A static abstract or virtual interface member is reached through a type
            // parameter constrained to the interface, which Python has no way to name.
            if (type.TypeKind == TypeKind.Interface && member.IsStatic && (member.IsAbstract || member.IsVirtual))
            {
                Report(Diagnostics.UnsupportedMember, member, Label(member), "static abstract and virtual interface members are not supported");
                continue;
            }

            _exported.Add(member);
            switch (member)
            {
                case IMethodSymbol { MethodKind: MethodKind.Constructor, IsStatic: false } constructor:
                    constructors.Add(constructor);
                    break;

                case IMethodSymbol method when foreign is not null && IsOverloadable(method):
                    var derived = Naming.AvoidKeyword(Naming.ToSnakeCase(method.Name));
                    if (!overloads.TryGetValue(derived, out var group))
                    {
                        overloads.Add(derived, group = []);
                        overloadOrder.Add(derived);
                    }

                    group.Add(method);
                    break;

                case IMethodSymbol method:
                    AddMethod(method);
                    break;

                case IPropertySymbol property:
                    AddProperty(property);
                    break;

                case IFieldSymbol field:
                    AddField(field);
                    break;

                case IEventSymbol:
                    Report(Diagnostics.UnsupportedMember, member, Label(member), "events are not supported");
                    break;
            }
        }

        foreach (var name in overloadOrder)
        {
            AddOverloads(overloads[name]);
        }

        AddConstructor(constructors);

        var doc = DocComments.Summary(type);

        Registration = new StringBuilder()
            .Append("                    new global::PyDotNet.Exports.PyExportedType(\n")
            .Append("                        typeof(").Append(TypeName).Append("),\n")
            .Append("                        ").Append(exportedBase is null ? "null" : "typeof(" + exportedBase.ToDisplayString(_qualified) + ")").Append(",\n")
            .Append("                        ").Append(_interfaces.Count == 0
                ? "null"
                : "new global::System.Type[] { " + string.Join(", ", _interfaces.Select(i => "typeof(" + i.ToDisplayString(_qualified) + ")")) + " }").Append(",\n")
            .Append("                        ").Append(PyExportGenerator.Literal(PythonName)).Append(",\n")
            .Append("                        ").Append(PyExportGenerator.Literal(doc)).Append(",\n")
            .Append("                        ").Append(_constructor).Append(",\n")
            .Append("                        new global::PyDotNet.Exports.PyExportedMember[]\n")
            .Append("                        {\n")
            .Append(_members)
            .Append("                        }),\n")
            .ToString();

        var stub = new StringBuilder();
        stub.Append("class ").Append(PythonName);
        var bases = (exportedBase is null ? [] : new[] { exportedBase }).Concat(_interfaces).ToList();
        if (bases.Count > 0)
        {
            stub.Append('(').Append(string.Join(", ", bases.Select(mapping.ExportedName))).Append(')');
        }

        stub.Append(":\n");
        if (doc is not null)
        {
            stub.Append(Docstring(doc, "    "));
        }

        if (_stubBody.Length == 0)
        {
            stub.Append("    ...\n");
        }
        else
        {
            stub.Append(_stubBody);
        }

        Stub = stub.ToString();

        return !_failed;
    }

    /// <summary>
    /// The class's own members, then those it inherits from base classes that are not
    /// exported themselves: up to the nearest exported base, whose Python class this one
    /// derives from and so already has them. Only bases declared in the same assembly
    /// contribute, since their author can mark or fix the members; a base from another
    /// assembly reaches Python by being exported itself. A foreign class gets its own
    /// members only. Members a more derived class overrides or hides are left out.
    /// </summary>
    private List<ISymbol> Members()
    {
        var members = type.GetMembers().ToList();
        if (foreign is not null)
        {
            return members;
        }

        if (type.TypeKind == TypeKind.Interface)
        {
            // Python inherits the exported base interfaces' members; the rest are added here.
            var exportedAncestors = new HashSet<INamedTypeSymbol>(
                _interfaces.SelectMany(i => i.AllInterfaces.Prepend(i)), SymbolEqualityComparer.Default);
            var contributing = type.AllInterfaces.Where(inherited =>
                !exportedAncestors.Contains(inherited) &&
                SymbolEqualityComparer.Default.Equals(inherited.ContainingAssembly, type.ContainingAssembly));
            foreach (var inherited in contributing)
            {
                members.AddRange(inherited.GetMembers().Where(m => !IsOverriddenOrHidden(m, members)));
            }

            return members;
        }

        for (var current = type.BaseType;
             current is not null &&
             current.SpecialType != SpecialType.System_Object &&
             !SymbolEqualityComparer.Default.Equals(current, exportedBase) &&
             SymbolEqualityComparer.Default.Equals(current.ContainingAssembly, type.ContainingAssembly);
             current = current.BaseType)
        {
            var inherited = current.GetMembers()
                .Where(m => m is not IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor })
                .Where(m => !IsOverriddenOrHidden(m, members))
                .ToList();
            members.AddRange(inherited);
        }

        return members;
    }

    private static bool IsOverriddenOrHidden(ISymbol member, List<ISymbol> derived)
    {
        foreach (var other in derived)
        {
            if (other.Name != member.Name || other.Kind != member.Kind)
            {
                continue;
            }

            if (member is not IMethodSymbol method)
            {
                return true; // a property or field of the same name overrides or hides it
            }

            var candidate = (IMethodSymbol)other;
            for (var overridden = candidate.OverriddenMethod; overridden is not null; overridden = overridden.OverriddenMethod)
            {
                if (SymbolEqualityComparer.Default.Equals(overridden.OriginalDefinition, method.OriginalDefinition))
                {
                    return true;
                }
            }

            if (candidate.Parameters.Length == method.Parameters.Length &&
                candidate.Parameters.Zip(method.Parameters, (a, b) => SymbolEqualityComparer.Default.Equals(a.Type, b.Type)).All(same => same))
            {
                return true; // hidden with new
            }
        }

        return false;
    }

    /// <summary>Whether a member is considered for projection at all.</summary>
    private bool IsCandidate(ISymbol member)
    {
        if (member.DeclaredAccessibility != Accessibility.Public)
        {
            return false;
        }

        if (foreign is null)
        {
            return !Naming.HasAttribute(member, PyExportGenerator.IgnoreAttribute);
        }

        if (foreign.Ignores(member))
        {
            return false;
        }

        // Compiler-generated members of a referenced record, such as <Clone>$, have no
        // name C# can write. Accessors are reached through their property.
        if (member is not IMethodSymbol { MethodKind: MethodKind.Constructor } && !member.CanBeReferencedByName)
        {
            return false;
        }

        // What the library itself hides or withdraws is not part of the surface to export.
        return !member.GetAttributes().Any(a =>
            a.AttributeClass?.ToDisplayString() switch
            {
                "System.ObsoleteAttribute" => true,
                "System.Diagnostics.CodeAnalysis.ExperimentalAttribute" => true,
                "System.ComponentModel.EditorBrowsableAttribute" =>
                    a.ConstructorArguments.Length == 1 && a.ConstructorArguments[0].Value is 1,
                _ => false,
            });
    }

    /// <summary>
    /// Whether a foreign class's method competes with others of its Python name. Members
    /// with a fixed Python form (<c>__str__</c>, equality) and those that are not ordinary
    /// methods go straight to <see cref="AddMethod"/>.
    /// </summary>
    private static bool IsOverloadable(IMethodSymbol method) =>
        method.MethodKind == MethodKind.Ordinary &&
        !method.IsImplicitlyDeclared &&
        !(method.IsOverride && method.Name == "ToString" && method.Parameters.Length == 0) &&
        !IsEqualityOverride(method);

    /// <summary>
    /// Exports the first of a foreign class's overloads, in order of preference, that the
    /// projection can express, and reports the choice.
    /// </summary>
    private void AddOverloads(List<IMethodSymbol> group)
    {
        if (group.Count == 1)
        {
            AddMethod(group[0]);
            return;
        }

        Choose(group, AddMethod, $"'{type.Name}.{group[0].Name}'");
    }

    /// <summary>
    /// Tries each candidate in order of preference, undoing a failed attempt, and keeps
    /// the first that projects. Reports the choice, or, if none projects, why each failed.
    /// </summary>
    private void Choose(List<IMethodSymbol> candidates, Action<IMethodSymbol> add, string what)
    {
        var failures = new List<Diagnostic>();

        foreach (var candidate in ForeignExport.ByPreference(candidates))
        {
            var state = Save();
            add(candidate);
            if (Added(state))
            {
                diagnostics.Add(Diagnostic.Create(
                    Diagnostics.OverloadChosen,
                    foreign!.Location,
                    what,
                    ForeignExport.Signature(candidate),
                    candidates.Count - 1));
                return;
            }

            failures.AddRange(Restore(state));
        }

        diagnostics.AddRange(failures);
    }

    private (int Members, string StubBody, int Wrappers, int WrapperCount, string Constructor,
        string[] Names, string[] Imports, int Diagnostics) Save() =>
        (_members.Length, _stubBody.ToString(), _wrappers.Length, _wrapperCount, _constructor,
         _names.Keys.ToArray(), mapping.Imports.ToArray(), diagnostics.Count);

    private bool Added((int Members, string StubBody, int Wrappers, int WrapperCount, string Constructor,
        string[] Names, string[] Imports, int Diagnostics) state) =>
        _members.Length > state.Members || _constructor != state.Constructor;

    /// <summary>Undoes an attempt, and returns what it reported.</summary>
    private List<Diagnostic> Restore((int Members, string StubBody, int Wrappers, int WrapperCount, string Constructor,
        string[] Names, string[] Imports, int Diagnostics) state)
    {
        _members.Length = state.Members;
        _stubBody.Clear().Append(state.StubBody);
        _wrappers.Length = state.Wrappers;
        _wrapperCount = state.WrapperCount;
        _constructor = state.Constructor;

        foreach (var name in _names.Keys.Except(state.Names, StringComparer.Ordinal).ToList())
        {
            _names.Remove(name);
        }

        mapping.Imports.Clear();
        mapping.Imports.UnionWith(state.Imports);

        var reported = diagnostics.GetRange(state.Diagnostics, diagnostics.Count - state.Diagnostics);
        diagnostics.RemoveRange(state.Diagnostics, reported.Count);
        return reported;
    }

    private bool CheckType()
    {
        if (foreign is not null)
        {
            return CheckForeignType();
        }

        var reason = UnsupportedReason(type);
        if (reason is null)
        {
            return true;
        }

        Report(Diagnostics.UnsupportedType, type, type.ToDisplayString(), reason);
        return false;
    }

    /// <summary>Why a type this assembly declares cannot be exported, or <see langword="null"/>.</summary>
    private static string? UnsupportedReason(INamedTypeSymbol declared)
    {
        if (declared.TypeKind is not (TypeKind.Class or TypeKind.Interface or TypeKind.Struct))
        {
            return "only classes, interfaces and structs can be exported";
        }

        if (declared.IsRefLikeType)
        {
            return "a ref struct cannot leave the stack";
        }

        if (declared.ContainingType is not null)
        {
            return "nested classes cannot be exported";
        }

        if (declared.IsUnboundGenericType || ContainsTypeParameter(declared))
        {
            return "an open generic type needs its type parameters constrained to exported types";
        }

        return declared.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal
            ? null
            : "the class must be public or internal";
    }

    /// <summary>
    /// A foreign class may be abstract, exported without a constructor so that instances
    /// .NET returns become Python objects; static; nested; or a closed generic.
    /// </summary>
    private bool CheckForeignType()
    {
        string? reason = null;

        if (type.TypeKind is not (TypeKind.Class or TypeKind.Interface or TypeKind.Struct))
        {
            reason = "only classes, interfaces and structs can be exported";
        }
        else if (type.IsRefLikeType)
        {
            reason = "a ref struct cannot leave the stack";
        }
        else if (type.IsUnboundGenericType || ContainsTypeParameter(type))
        {
            reason = "an open generic class cannot be exported; name a construction, such as typeof(Queue<string>)";
        }
        else
        {
            for (var current = type; current is not null; current = current.ContainingType)
            {
                if (current.DeclaredAccessibility != Accessibility.Public)
                {
                    reason = "the class must be public";
                    break;
                }
            }
        }

        if (reason is null)
        {
            return true;
        }

        Report(Diagnostics.UnsupportedType, type, type.ToDisplayString(), reason);
        return false;
    }

    /// <summary>
    /// Whether a type argument of <paramref name="named"/>, or of a type containing it, is
    /// a type parameter. Recursive rather than a loop down to null, which CodeQL read as
    /// <paramref name="named"/> itself possibly being null afterwards.
    /// </summary>
    private static bool ContainsTypeParameter(INamedTypeSymbol named) =>
        named.TypeArguments.Any(argument =>
            argument is ITypeParameterSymbol ||
            (argument is INamedTypeSymbol nested && ContainsTypeParameter(nested))) ||
        (named.ContainingType is { } outer && ContainsTypeParameter(outer));

    // ── Members ────────────────────────────────────────────────────────────

    private void AddMethod(IMethodSymbol method)
    {
        switch (method.MethodKind)
        {
            case MethodKind.Ordinary:
                break;

            case MethodKind.UserDefinedOperator or MethodKind.Conversion when !method.IsImplicitlyDeclared:
                Report(Diagnostics.UnsupportedMember, method, Label(method), "operators are not supported");
                return;

            default:
                // Accessors arrive through their property or event, and the rest have no
                // Python counterpart.
                return;
        }

        // A record's synthesized members: equality and ToString are covered below, and
        // Deconstruct and the clone method mean nothing in Python.
        if (method.IsImplicitlyDeclared)
        {
            return;
        }

        if (method.IsOverride && method.Name == "ToString" && method.Parameters.Length == 0)
        {
            AddStr(method);
            return;
        }

        // Equality and hashing reach Equals and GetHashCode through __eq__ and __hash__ on
        // every exported class, so an override of either is already in effect.
        if (IsEqualityOverride(method))
        {
            return;
        }

        if (method.IsGenericMethod)
        {
            Report(Diagnostics.GenericMethod, method, Label(method));
            return;
        }

        if (method.ReturnsByRef || method.ReturnsByRefReadonly)
        {
            Report(Diagnostics.UnsupportedMember, method, Label(method), "it returns by reference");
            return;
        }

        var name = MemberName(method, Naming.AvoidKeyword(Naming.ToSnakeCase(method.Name)));
        var parameters = Parameters(method, method.IsStatic ? 0 : 1, $"{PythonName}.{name ?? method.Name}()");
        // Memory is lent rather than converted; a result PyDotNet cannot convert crosses as
        // an opaque handle, if one can hold it.
        var returns = mapping.MemoryReturn(method.ReturnType, out var handle)
            ?? mapping.ArrowReturn(method.ReturnType, out handle)
            ?? mapping.MethodReturn(method.ReturnType);
        WarnIfArrowWithoutPackage(method, TypeMapping.ArrowResultType(method.ReturnType));
        returns ??= mapping.MethodReturnHandle(method.ReturnType, out handle);

        if (returns is null)
        {
            Report(Diagnostics.UnsupportedReturnType, method, Label(method), method.ReturnType.ToDisplayString());
        }

        if (name is null || parameters is null || returns is null)
        {
            return;
        }

        var wrapper = NextWrapper();
        var returnsVoid = method.ReturnsVoid;
        var receiver = method.IsStatic ? TypeName : "self";

        var returnType = handle switch
        {
            HandleKind.Direct => "global::PyDotNet.Exports.PyHandle?",
            HandleKind.Task or HandleKind.ValueTask => "global::System.Threading.Tasks.Task<global::PyDotNet.Exports.PyHandle?>",
            HandleKind.Memory => "global::PyDotNet.Exports.PyMemoryResult",
            HandleKind.MemoryAsync => "global::System.Threading.Tasks.Task<global::PyDotNet.Exports.PyMemoryResult>",
            HandleKind.Arrow => "global::PyDotNet.Exports.PyDeferredResult?",
            HandleKind.ArrowAsync => "global::System.Threading.Tasks.Task<global::PyDotNet.Exports.PyDeferredResult?>",
            _ => returnsVoid ? "void" : method.ReturnType.ToDisplayString(_qualified),
        };

        var call = new StringBuilder()
            .Append(receiver).Append('.').Append(Naming.CSharpIdentifier(method.Name))
            .Append('(').Append(string.Join(", ", parameters.Select(p => p.Argument))).Append(')')
            .ToString();

        var body = handle switch
        {
            HandleKind.Direct => $"global::PyDotNet.Exports.PyHandle.Wrap({call})",
            HandleKind.Task or HandleKind.ValueTask => $"global::PyDotNet.Exports.PyHandle.WrapAsync({call})",
            HandleKind.Memory => $"global::PyDotNet.Exports.PyMemoryResult.Wrap({call})",
            HandleKind.MemoryAsync => $"global::PyDotNet.Exports.PyMemoryResult.WrapAsync({call})",
            HandleKind.Arrow => $"global::PyDotNet.Arrow.PyArrowInterop.Export({call})",
            HandleKind.ArrowAsync => $"global::PyDotNet.Arrow.PyArrowInterop.ExportAsync({call})",
            _ => call,
        };

        var signature = new List<string>();
        var delegateTypes = new List<string>();
        if (!method.IsStatic)
        {
            signature.Add(TypeName + " self");
            delegateTypes.Add(TypeName);
        }

        signature.AddRange(parameters.Select(p => p.Declaration));
        delegateTypes.AddRange(parameters.Select(p => p.TypeName));

        _wrappers
            .Append("\n        private static ").Append(returnType).Append(' ').Append(wrapper)
            .Append('(').Append(string.Join(", ", signature)).Append(')');
        AppendWrapperBody(parameters, body, returnType == "void");

        var factory = method.IsStatic ? "StaticMethod" : "Method";
        var doc = DocComments.Summary(method);

        _members
            .Append("                            global::PyDotNet.Exports.PyExportedMember.").Append(factory).Append('(')
            .Append(PyExportGenerator.Literal(name)).Append(", ")
            .Append("new ").Append(DelegateType(delegateTypes, returnsVoid ? null : returnType)).Append('(').Append(wrapper).Append("), ")
            .Append(PyExportGenerator.Literal(doc)).Append("),\n");

        var stubParameters = new List<string>();
        if (!method.IsStatic)
        {
            stubParameters.Add("self");
        }

        stubParameters.AddRange(parameters.Where(p => p.Stub is not null).Select(p => p.Stub!));

        _stubBody.Append('\n');
        if (method.IsStatic)
        {
            _stubBody.Append("    @staticmethod\n");
        }

        _stubBody.Append("    def ").Append(name).Append('(').Append(string.Join(", ", stubParameters)).Append(") -> ").Append(returns).Append(':');
        AppendStubBody(doc);
    }

    private static bool IsEqualityOverride(IMethodSymbol method)
    {
        if (!method.IsOverride)
        {
            return false;
        }

        return method.Name switch
        {
            "Equals" => method.Parameters.Length == 1,
            "GetHashCode" => method.Parameters.Length == 0,
            _ => false,
        };
    }

    private void AddStr(IMethodSymbol method)
    {
        if (!Claim("__str__", method))
        {
            return;
        }

        var wrapper = NextWrapper();
        _wrappers
            .Append("\n        private static string ").Append(wrapper).Append('(').Append(TypeName).Append(" self) =>\n")
            .Append("            self.ToString() ?? string.Empty;\n");

        _members
            .Append("                            global::PyDotNet.Exports.PyExportedMember.Str(")
            .Append("new global::System.Func<").Append(TypeName).Append(", string>(").Append(wrapper).Append(")),\n");

        _stubBody.Append("\n    def __str__(self) -> str: ...\n");
    }

    private void AddProperty(IPropertySymbol property)
    {
        if (property.IsIndexer)
        {
            Report(Diagnostics.UnsupportedMember, property, Label(property), "indexers are not supported");
            return;
        }

        if (property.IsStatic)
        {
            Report(Diagnostics.UnsupportedMember, property, Label(property), "static properties are not supported");
            return;
        }

        if (property.GetMethod is not { DeclaredAccessibility: Accessibility.Public })
        {
            Report(Diagnostics.UnsupportedMember, property, Label(property), "write-only properties are not supported");
            return;
        }

        if (property.ReturnsByRef || property.ReturnsByRefReadonly)
        {
            Report(Diagnostics.UnsupportedMember, property, Label(property), "it returns by reference");
            return;
        }

        var settable = property.SetMethod is { DeclaredAccessibility: Accessibility.Public, IsInitOnly: false };
        AddInstanceValue(property, property.Type, settable);
    }

    private void AddField(IFieldSymbol field)
    {
        if (field.IsImplicitlyDeclared)
        {
            return;
        }

        if (field.IsConst)
        {
            AddConstant(field);
            return;
        }

        if (field.IsStatic)
        {
            Report(Diagnostics.UnsupportedMember, field, Label(field), "static fields are not supported; a const is");
            return;
        }

        AddInstanceValue(field, field.Type, settable: !field.IsReadOnly);
    }

    /// <summary>A property, or an instance field projected as one.</summary>
    private void AddInstanceValue(ISymbol member, ITypeSymbol valueType, bool settable)
    {
        if (TypeMapping.ArrowType(valueType) is { } arrowValue)
        {
            if (mapping.ArrowAvailable)
            {
                // A result is handed over and disposed once Python is done with it, which
                // is not what reading a property should do to the object's own data.
                Report(Diagnostics.UnsupportedMember, member, Label(member), "Arrow data crosses through methods, not properties");
                return;
            }

            WarnIfArrowWithoutPackage(member, arrowValue);
        }

        var name = MemberName(member, Naming.AvoidKeyword(Naming.ToSnakeCase(member.Name)));
        // A value PyDotNet cannot convert crosses as an opaque handle, in both directions.
        var lent = mapping.MemoryReturn(valueType, out var memoryKind) is not null && memoryKind == HandleKind.Memory;
        var getType = lent ? "memoryview" : mapping.Return(valueType);
        // A struct reaches Python as a copy, so a setter would change the copy and nothing
        // else: its properties and fields are read-only there.
        settable &= !type.IsValueType;
        var setType = settable ? mapping.Parameter(valueType) : null;
        var getHandle = getType is null;
        var setHandle = settable && setType is null;
        getType ??= mapping.Handle(valueType);
        if (setHandle)
        {
            setType = mapping.Handle(valueType);
        }

        if (getType is null)
        {
            Report(Diagnostics.UnsupportedReturnType, member, Label(member), valueType.ToDisplayString());
        }
        else if (settable && setType is null)
        {
            Report(Diagnostics.UnsupportedParameterType, member, Label(member), "value", valueType.ToDisplayString());
        }

        if (name is null || getType is null || (settable && setType is null))
        {
            return;
        }

        var valueTypeName = valueType.ToDisplayString(_qualified);
        var memberName = Naming.CSharpIdentifier(member.Name);

        var getterType = getHandle ? "global::PyDotNet.Exports.PyHandle?" : lent ? "global::PyDotNet.Exports.PyMemoryResult" : valueTypeName;
        var getterBody = getHandle ? $"global::PyDotNet.Exports.PyHandle.Wrap(self.{memberName})"
            : lent ? $"global::PyDotNet.Exports.PyMemoryResult.Wrap(self.{memberName})"
            : $"self.{memberName}";

        var getter = NextWrapper();
        _wrappers
            .Append("\n        private static ").Append(getterType).Append(' ').Append(getter)
            .Append('(').Append(TypeName).Append(" self) =>\n")
            .Append("            ").Append(getterBody).Append(";\n");

        var setterExpression = "null";
        if (settable)
        {
            var setterType = setHandle ? "object?" : valueTypeName;
            var assigned = setHandle
                ? $"global::PyDotNet.Exports.PyHandle.Unwrap<{valueTypeName}>(value, \"{PythonName}.{name} value\", {(AcceptsNull(valueType) ? "true" : "false")})"
                : "value";

            var setter = NextWrapper();
            _wrappers
                .Append("\n        private static void ").Append(setter)
                .Append('(').Append(TypeName).Append(" self, ").Append(setterType).Append(" value) =>\n")
                .Append("            self.").Append(memberName).Append(" = ").Append(assigned).Append(";\n");

            setterExpression = $"new global::System.Action<{TypeName}, {setterType}>({setter})";
        }

        var doc = DocComments.Summary(member);

        _members
            .Append("                            global::PyDotNet.Exports.PyExportedMember.Property(")
            .Append(PyExportGenerator.Literal(name)).Append(", ")
            .Append("new global::System.Func<").Append(TypeName).Append(", ").Append(getterType).Append(">(").Append(getter).Append("), ")
            .Append(setterExpression).Append(", ")
            .Append(PyExportGenerator.Literal(doc)).Append("),\n");

        _stubBody.Append("\n    @property\n    def ").Append(name).Append("(self) -> ").Append(getType).Append(':');
        AppendStubBody(doc);

        if (settable)
        {
            _stubBody.Append("    @").Append(name).Append(".setter\n    def ").Append(name)
                .Append("(self, value: ").Append(setType).Append(") -> None: ...\n");
        }
    }

    private void AddConstant(IFieldSymbol field)
    {
        var name = MemberName(field, Naming.AvoidKeyword(Naming.ToSnakeCase(field.Name).ToUpperInvariant()));
        var pythonType = mapping.Return(field.Type);

        if (pythonType is null)
        {
            Report(Diagnostics.UnsupportedReturnType, field, Label(field), field.Type.ToDisplayString());
        }

        if (name is null || pythonType is null)
        {
            return;
        }

        var doc = DocComments.Summary(field);

        _members
            .Append("                            global::PyDotNet.Exports.PyExportedMember.Constant(")
            .Append(PyExportGenerator.Literal(name)).Append(", ")
            .Append(TypeName).Append('.').Append(Naming.CSharpIdentifier(field.Name)).Append(", ")
            .Append(PyExportGenerator.Literal(doc)).Append("),\n");

        mapping.Imports.Add("from typing import Final");
        _stubBody.Append("\n    ").Append(name).Append(": Final[").Append(pythonType).Append("]\n");
        if (doc is not null)
        {
            _stubBody.Append(Docstring(doc, "    "));
        }
    }

    private void AddConstructor(List<IMethodSymbol> constructors)
    {
        // Only a foreign class can be abstract here: exported for the instances .NET
        // returns, never constructed from Python.
        if (type.IsStatic || type.IsAbstract || constructors.Count == 0)
        {
            return;
        }

        // Every struct has a parameterless constructor; one that declares others is meant
        // to be built with those.
        if (type.IsValueType && constructors.Count > 1)
        {
            constructors.RemoveAll(c => c.IsImplicitlyDeclared && c.Parameters.Length == 0);
        }

        if (constructors.Count > 1)
        {
            if (foreign is null)
            {
                Report(Diagnostics.MultipleConstructors, type, type.ToDisplayString());
            }
            else
            {
                Choose(constructors, AddConstructor, $"The constructor of '{type.Name}'");
            }

            return;
        }

        AddConstructor(constructors[0]);
    }

    private void AddConstructor(IMethodSymbol constructor)
    {
        if (HasRequiredMembers() && !Naming.HasAttribute(constructor, "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute"))
        {
            Report(
                Diagnostics.UnsupportedMember,
                constructor,
                Label(constructor),
                "the class has required members, which a constructor call from Python cannot set");
            return;
        }

        var parameters = Parameters(constructor, 0, $"{PythonName}()");
        if (parameters is null)
        {
            return;
        }

        var wrapper = NextWrapper();
        _wrappers
            .Append("\n        private static ").Append(TypeName).Append(' ').Append(wrapper)
            .Append('(').Append(string.Join(", ", parameters.Select(p => p.Declaration))).Append(')');
        AppendWrapperBody(
            parameters,
            $"new {TypeName}({string.Join(", ", parameters.Select(p => p.Argument))})",
            returnsVoid: false);

        _constructor = $"new {DelegateType(parameters.Select(p => p.TypeName).ToList(), TypeName)}({wrapper})";

        var stubParameters = new List<string> { "self" };
        stubParameters.AddRange(parameters.Where(p => p.Stub is not null).Select(p => p.Stub!));

        var doc = DocComments.Summary(constructor);

        // First, ahead of the members, where a reader looks for it.
        var stub = new StringBuilder();
        stub.Append("\n    def __init__(").Append(string.Join(", ", stubParameters)).Append(") -> None:");
        if (doc is null)
        {
            stub.Append(" ...\n");
        }
        else
        {
            stub.Append('\n').Append(Docstring(doc, "        ")).Append("        ...\n");
        }

        _stubBody.Insert(0, stub.ToString());
    }

    private bool HasRequiredMembers()
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (member is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true })
                {
                    return true;
                }
            }
        }

        return false;
    }

    // ── Parameters ─────────────────────────────────────────────────────────

    private sealed class Parameter(string declaration, string typeName, string argument, string? stub, string? setup = null)
    {
        /// <summary>A statement the wrapper runs before the call, such as acquiring a buffer.</summary>
        internal string? Setup { get; } = setup;

        /// <summary>The wrapper's parameter declaration.</summary>
        internal string Declaration { get; } = declaration;

        /// <summary>The type, for the delegate.</summary>
        internal string TypeName { get; } = typeName;

        /// <summary>How the wrapper passes it on.</summary>
        internal string Argument { get; } = argument;

        /// <summary>The stub's parameter, or null for one Python does not supply.</summary>
        internal string? Stub { get; } = stub;
    }

    /// <summary>
    /// The wrapper parameters for <paramref name="method"/>, or <see langword="null"/>
    /// after reporting why it cannot be projected.
    /// </summary>
    /// <param name="method">The method or constructor.</param>
    /// <param name="leading">Parameters the wrapper adds first: one for the instance.</param>
    /// <param name="owner">Names the callable in errors, such as <c>Calculator.add()</c>.</param>
    private List<Parameter>? Parameters(IMethodSymbol method, int leading, string owner)
    {
        if (method.Parameters.Length + leading > MaxDelegateParameters)
        {
            Report(Diagnostics.TooManyParameters, method, Label(method));
            return null;
        }

        var result = new List<Parameter>();
        var used = new HashSet<string>(StringComparer.Ordinal) { "self" };
        var ok = true;

        for (var i = 0; i < method.Parameters.Length; i++)
        {
            var parameter = method.Parameters[i];

            if (parameter.RefKind != RefKind.None)
            {
                Report(Diagnostics.ByRefParameter, method, Label(method), parameter.Name);
                ok = false;
                continue;
            }

            var typeName = parameter.Type.ToDisplayString(_qualified);

            // A trailing token is the bridge's to supply: cancelled with the awaiting
            // Python future for an async method, None otherwise. Anywhere else it would
            // leave a gap in the arguments Python passes.
            var isToken = TypeMapping.IsCancellationToken(parameter.Type);
            if (isToken && i != method.Parameters.Length - 1)
            {
                Report(Diagnostics.UnsupportedParameterType, method, Label(method), parameter.Name, parameter.Type.ToDisplayString());
                ok = false;
                continue;
            }

            // A span is lent the Python buffer itself, for the length of the call.
            var span = isToken ? null : TypeMapping.SpanParameter(parameter.Type);

            // So is Arrow data, through PyDotNet.Arrow.
            var arrow = isToken ? null : TypeMapping.ArrowType(parameter.Type);
            if (arrow is not null && !mapping.ArrowAvailable)
            {
                WarnIfArrowWithoutPackage(method, arrow);
                arrow = null;
            }

            // So is a DLPack tensor, from NumPy, PyTorch, JAX or any other producer.
            var dlpack = !isToken && TypeMapping.IsDLPackParameter(parameter.Type);
            if (dlpack && IsAwaitable(method.ReturnType))
            {
                Report(
                    Diagnostics.UnsupportedMember,
                    method,
                    Label(method),
                    "DLPack parameters on async methods are not supported: they are released when the method returns, before its task completes");
                ok = false;
                continue;
            }

            if (arrow is not null && IsAwaitable(method.ReturnType))
            {
                Report(
                    Diagnostics.UnsupportedMember,
                    method,
                    Label(method),
                    "Arrow parameters on async methods are not supported: they are released when the method returns, before its task completes");
                ok = false;
                continue;
            }

            var pythonType = isToken ? null
                : span is not null ? mapping.SpanStub()
                : dlpack ? mapping.DLPackStub() + (AcceptsNull(parameter.Type) || parameter.HasExplicitDefaultValue ? " | None" : string.Empty)
                : arrow is { } arrowKind ? mapping.ArrowParameterStub(arrowKind) + (AcceptsNull(parameter.Type) || parameter.HasExplicitDefaultValue ? " | None" : string.Empty)
                : mapping.Parameter(parameter.Type);

            // An argument PyDotNet cannot convert arrives as an opaque handle, if one can
            // hold its type: the wrapper takes it as object and checks the type itself.
            var isHandle = !isToken && pythonType is null && (pythonType = mapping.Handle(parameter.Type)) is not null;

            if (!isToken && pythonType is null)
            {
                Report(Diagnostics.UnsupportedParameterType, method, Label(method), parameter.Name, parameter.Type.ToDisplayString());
                ok = false;
                continue;
            }

            var derived = Naming.AvoidKeyword(Naming.ToSnakeCase(parameter.Name));
            var name = derived;
            for (var suffix = 1; !used.Add(name); suffix++)
            {
                name = derived + new string('_', suffix);
            }

            var identifier = Naming.CSharpIdentifier(name);
            var wrapperType = isHandle ? "object?" : span is not null || arrow is not null || dlpack ? "global::PyDotNet.Types.PyObject?" : typeName;
            var declaration = wrapperType + " " + identifier;
            if (parameter.HasExplicitDefaultValue)
            {
                // A handle's type has no constant default other than null.
                declaration += " = " + (isHandle ? "null" : DefaultValue(parameter));
            }

            var argument = isHandle
                ? $"global::PyDotNet.Exports.PyHandle.Unwrap<{typeName}>({identifier}, " +
                  $"{PyExportGenerator.Literal($"{owner} argument '{name}'")}, " +
                  $"{(AcceptsNull(parameter.Type) || parameter.HasExplicitDefaultValue ? "true" : "false")})"
                : identifier;

            string? setup = null;
            if (span is { } lent)
            {
                var buffer = "__buffer_" + name;
                setup = $"using var {buffer} = global::PyDotNet.Exports.PySpanArgument" +
                        $".Acquire<{lent.Element.ToDisplayString(_qualified)}>({identifier}, {(lent.Writable ? "true" : "false")}, " +
                        $"{PyExportGenerator.Literal($"{owner} argument '{name}'")});";
                argument = buffer + (lent.Writable ? ".Span" : ".ReadOnlySpan");
            }

            if (arrow is { } imported)
            {
                var data = "__arrow_" + name;
                var nullable = AcceptsNull(parameter.Type) || parameter.HasExplicitDefaultValue;
                setup = $"using var {data} = global::PyDotNet.Arrow.PyArrowInterop." +
                        $"{(imported == ArrowKind.Stream ? "ImportStream" : "ImportRecordBatch")}({identifier}, " +
                        $"{PyExportGenerator.Literal($"{owner} argument '{name}'")}, {(nullable ? "true" : "false")});";
                argument = data + ".Value" + (nullable ? string.Empty : "!");
            }

            if (dlpack)
            {
                var tensor = "__dlpack_" + name;
                var nullable = AcceptsNull(parameter.Type) || parameter.HasExplicitDefaultValue;
                setup = $"using var {tensor} = global::PyDotNet.Exports.PyDLPackArgument.Import({identifier}, " +
                        $"{PyExportGenerator.Literal($"{owner} argument '{name}'")}, {(nullable ? "true" : "false")});";
                argument = tensor + (nullable ? string.Empty : "!");
            }

            string? stub = null;
            if (!isToken)
            {
                stub = $"{name}: {pythonType}" + (parameter.HasExplicitDefaultValue ? " = ..." : string.Empty);
            }

            result.Add(new Parameter(declaration, wrapperType, argument, stub, setup));
        }

        return ok ? result : null;
    }

    /// <summary>
    /// Whether <c>None</c> may stand for a <paramref name="type"/>: a reference type
    /// annotated nullable, or one compiled without nullable annotations at all.
    /// </summary>
    private static bool AcceptsNull(ITypeSymbol type) =>
        type.IsReferenceType && type.NullableAnnotation != NullableAnnotation.NotAnnotated;

    /// <summary>Whether <paramref name="type"/> is a <c>Task</c> or <c>ValueTask</c>, of a result or not.</summary>
    private static bool IsAwaitable(ITypeSymbol type) =>
        type is INamedTypeSymbol named &&
        named.ConstructedFrom.ToDisplayString() is
            "System.Threading.Tasks.Task" or "System.Threading.Tasks.Task<TResult>" or
            "System.Threading.Tasks.ValueTask" or "System.Threading.Tasks.ValueTask<TResult>";

    /// <summary>
    /// Warns that Arrow data will cross as a handle because PyDotNet.Arrow is not
    /// referenced. Not an error: a handle still works, it just is not Arrow data in Python.
    /// </summary>
    private void WarnIfArrowWithoutPackage(ISymbol member, ArrowKind? kind)
    {
        if (kind is null || mapping.ArrowAvailable)
        {
            return;
        }

        diagnostics.Add(Diagnostic.Create(
            Diagnostics.ArrowWithoutPackage,
            foreign?.Location ?? member.Locations.FirstOrDefault(),
            Label(member),
            kind == ArrowKind.Stream ? "IArrowArrayStream" : "RecordBatch"));
    }

    /// <summary>
    /// A wrapper's body: an expression, or, where a parameter needs setting up (a buffer
    /// to acquire and release around the call), a block.
    /// </summary>
    private void AppendWrapperBody(List<Parameter> parameters, string expression, bool returnsVoid)
    {
        var setups = parameters.Where(p => p.Setup is not null).Select(p => p.Setup!).ToList();
        if (setups.Count == 0)
        {
            _wrappers.Append(" =>\n            ").Append(expression).Append(";\n");
            return;
        }

        _wrappers.Append("\n        {\n");
        foreach (var setup in setups)
        {
            _wrappers.Append("            ").Append(setup).Append('\n');
        }

        _wrappers.Append("            ").Append(returnsVoid ? string.Empty : "return ").Append(expression).Append(";\n        }\n");
    }

    private static string DefaultValue(IParameterSymbol parameter)
    {
        var value = parameter.ExplicitDefaultValue;

        var type = parameter.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : parameter.Type;

        var keyword = type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);

        return value switch
        {
            null => "default",
            string s => SymbolDisplay.FormatLiteral(s, quote: true),
            char c => SymbolDisplay.FormatLiteral(c, quote: true),
            bool b => b ? "true" : "false",
            decimal d => d.ToString(CultureInfo.InvariantCulture) + "m",
            double d => FloatingPoint(d, "double", d.ToString("R", CultureInfo.InvariantCulture) + "d"),
            float f => FloatingPoint(f, "float", f.ToString("R", CultureInfo.InvariantCulture) + "f"),
            _ => $"({keyword})({Convert.ToString(value, CultureInfo.InvariantCulture)})",
        };
    }

    private static string FloatingPoint(double value, string keyword, string literal)
    {
        if (double.IsNaN(value))
        {
            return keyword + ".NaN";
        }

        if (double.IsPositiveInfinity(value))
        {
            return keyword + ".PositiveInfinity";
        }

        if (double.IsNegativeInfinity(value))
        {
            return keyword + ".NegativeInfinity";
        }

        return literal;
    }

    // ── Helpers ────────────────────────────────────────────────────────────

    private string NextWrapper() => $"T{index}_{_wrapperCount++}";

    private static string DelegateType(List<string> parameters, string? returnType)
    {
        if (returnType is null)
        {
            return parameters.Count == 0
                ? "global::System.Action"
                : $"global::System.Action<{string.Join(", ", parameters)}>";
        }

        var arguments = new List<string>(parameters) { returnType };
        return $"global::System.Func<{string.Join(", ", arguments)}>";
    }

    /// <summary>The member's Python name, or null after reporting it invalid or taken.</summary>
    private string? MemberName(ISymbol member, string derived)
    {
        var name = Naming.ExplicitName(member) ?? derived;

        if (!Naming.IsValidIdentifier(name))
        {
            Report(Diagnostics.InvalidName, member, name);
            return null;
        }

        return Claim(name, member) ? name : null;
    }

    private bool Claim(string name, ISymbol member)
    {
        if (_names.TryGetValue(name, out var existing))
        {
            Report(Diagnostics.NameCollision, member, Label(existing), Label(member), name);
            return false;
        }

        _names.Add(name, member);
        return true;
    }

    private void AppendStubBody(string? doc)
    {
        if (doc is null)
        {
            _stubBody.Append(" ...\n");
        }
        else
        {
            _stubBody.Append('\n').Append(Docstring(doc, "        ")).Append("        ...\n");
        }
    }

    private static string Docstring(string doc, string indent)
    {
        var escaped = doc.Replace("\\", "\\\\").Replace("\"\"\"", "\\\"\\\"\\\"");
        var lines = escaped.Split('\n');

        var builder = new StringBuilder();
        builder.Append(indent).Append("\"\"\"").Append(lines[0]);
        for (var i = 1; i < lines.Length; i++)
        {
            builder.Append('\n');
            if (lines[i].Length > 0)
            {
                builder.Append(indent).Append(lines[i]);
            }
        }

        if (lines.Length > 1)
        {
            builder.Append('\n').Append(indent);
        }

        builder.Append("\"\"\"\n");
        return builder.ToString();
    }

    private static string Label(ISymbol symbol) =>
        symbol.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat);

    private void Report(DiagnosticDescriptor descriptor, ISymbol symbol, params object?[] arguments)
    {
        if (foreign is null)
        {
            _failed = true;
            diagnostics.Add(Diagnostic.Create(descriptor, symbol.Locations.FirstOrDefault(), arguments));
            return;
        }

        // About the class itself: still an error, at the attribute that exports it.
        if (SymbolEqualityComparer.Default.Equals(symbol, type))
        {
            _failed = true;
            diagnostics.Add(Diagnostic.Create(descriptor, foreign.Location, arguments));
            return;
        }

        // About a member the author cannot change: left out, and said so.
        var reason = string.Format(
            CultureInfo.InvariantCulture,
            descriptor.MessageFormat.ToString(CultureInfo.InvariantCulture),
            arguments);
        if (reason.EndsWith(Diagnostics.Resolve, StringComparison.Ordinal))
        {
            reason = reason.Substring(0, reason.Length - Diagnostics.Resolve.Length);
        }

        diagnostics.Add(Diagnostic.Create(Diagnostics.MemberSkipped, foreign.Location, Label(symbol), reason.TrimEnd('.')));
    }
}
