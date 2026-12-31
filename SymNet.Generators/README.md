# SymNet.Generators

A source generator that writes JSON converters for enums. A generated converter writes and reads the same JSON as `JsonStringEnumConverter<T>`. The difference is how it finds the name of a value: the names are constant UTF-8 data in the assembly, with the value as the index, so writing one needs no dictionary, no initialization, and no check for characters to escape.

The generator knows nothing about the rest of SymNet, and any project can use it.

## Use it

1. Reference the project as an analyzer:

   ```xml
   <ProjectReference Include="..\SymNet.Generators\SymNet.Generators.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
   ```

2. Declare an empty partial class for the converter, and name it on the enum:

   ```csharp
   [JsonConverter(typeof(SizeConverter))]
   public enum Size { Small, Medium, Large }

   [GenerateEnumConverter]
   public sealed partial class SizeConverter : JsonConverter<Size>;
   ```

3. If the serializer's options have a converter for every enum, such as `JsonStringEnumConverter`, it replaces the one on the enum. Put the generated one in front of it with `options.Converters.Insert(0, new SizeConverter())`.

   The attribute on a property would also take precedence. The serializer still creates the converter for the property's type in that case, though, which costs more than the generated one saves at startup.

You declare the class because source generators can't see each other's output. The generator of System.Text.Json rejects a converter that isn't in the source that you wrote.

To read what was generated, build with `-p:EmitCompilerGeneratedFiles=true` and look in the project's `obj` folder.

## Limitations

- **JSON schemas don't list the names.** Where a generated converter applies, `JsonSchemaExporter`, and everything built on it, allows any value for the enum. The built-in converter gives a list of the names, but .NET has no way for another converter to do that. Don't use a generated converter for the parameter of an MCP tool, because the list in its input schema is how a model knows which values it can send. The same goes for the results of a tool that returns structured content, which have a schema too. Use `JsonStringEnumConverter<T>` for those.
- **Some enums aren't supported.** The generator reports an error for flags, for two names with the same value, for values that are too far apart to be positions in a table, and for names that an encoder can escape. Use `JsonStringEnumConverter<T>` for those.
- **Only the common case is faster.** Reading, dictionary keys, numbers without a name, indented output, and encoders other than the two that come with .NET all go to the built-in converter. The generated one creates it the first time that it is needed.

## Change it

- The project references the version of Roslyn that `Directory.Packages.props` has for `Microsoft.CodeAnalysis.CSharp`. The compiler can't load a generator that was built with a newer version than its own, so don't raise it past the compiler of the oldest SDK that has to build this repository.
- Everything that the generated source depends on has to be in `EnumConverterModel`, and has to be comparable by value. Otherwise the generator runs again after every edit, or keeps old compilations in memory.
