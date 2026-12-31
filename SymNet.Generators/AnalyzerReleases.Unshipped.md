; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID   | Category          | Severity | Notes
----------|-------------------|----------|------------------------------------------------------------
SYMNET001 | SymNet.Generators | Error    | The class can't hold a generated converter
SYMNET002 | SymNet.Generators | Error    | The enum is a combination of flags
SYMNET003 | SymNet.Generators | Error    | Two names of the enum have the same value
SYMNET004 | SymNet.Generators | Error    | The values of the enum can't be positions in a table
SYMNET005 | SymNet.Generators | Error    | A name of the enum can't be copied to JSON as it is
