; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
PYX001 | PyDotNet.Exports | Error | Type cannot be exported
PYX002 | PyDotNet.Exports | Error | More than one public constructor
PYX003 | PyDotNet.Exports | Error | Member cannot be projected
PYX004 | PyDotNet.Exports | Error | Parameter type cannot cross to .NET
PYX005 | PyDotNet.Exports | Error | Type cannot cross to Python
PYX006 | PyDotNet.Exports | Error | By-reference parameter
PYX007 | PyDotNet.Exports | Error | Generic method
PYX008 | PyDotNet.Exports | Error | Python name collision
PYX009 | PyDotNet.Exports | Error | Invalid Python name
PYX010 | PyDotNet.Exports | Error | Too many parameters
PYX011 | PyDotNet.Exports | Info | Member of an exported type left out
PYX012 | PyDotNet.Exports | Info | Overload chosen
PYX013 | PyDotNet.Exports | Warning | Arrow data without PyDotNet.Arrow
PYX014 | PyDotNet.Exports | Info | Classes exported by a pattern
PYX015 | PyDotNet.Exports | Info | Class left out of a pattern
PYR001 | PyDotNet.DataFrames | Error | Type cannot have a generated DataFrame materializer
