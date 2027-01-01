using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SymNet.Buffers;

namespace SymNet.Tests;

/// <summary>
/// Tests what the compiler enforces for code that uses the buffers and the unchecked access to spans.
/// </summary>
public sealed class BufferCompilationTests
{
	private static readonly CSharpParseOptions s_parseOptions = new CSharpParseOptions(LanguageVersion.Preview)
		.WithFeatures([new("updated-memory-safety-rules", "true")]);

	private static readonly MetadataReference[] s_references =
	[
		.. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
			.Split(Path.PathSeparator)
			.Where(static path => Path.GetFileName(path) is "System.Runtime.dll" or "System.Memory.dll" or "System.Private.CoreLib.dll")
			.Append(typeof(SpanMarshal).Assembly.Location)
			.Select(static path => MetadataReference.CreateFromFile(path)),
	];

	[Theory]
	[InlineData("""
		static int Get(int length)
		{
			using RentedBuffer<char> buffer = length <= 16 ? new(stackalloc char[length]) : new(length);
			return buffer.Span.Length;
		}
		""")]
	[InlineData("""
		static async Task<int> GetAsync(Stream stream, int length)
		{
			using PooledBuffer<byte> buffer = new(length);
			int read = await stream.ReadAsync(buffer.Memory);
			return buffer.Span[..read].Length + buffer.Array.Length;
		}
		""")]
	[InlineData("static ref readonly char Get(ReadOnlySpan<char> text) => ref unsafe(text.Ref(1));")]
	[InlineData("static ref char Get(Span<char> text) => ref unsafe(text.Ref());")]
	[InlineData("static ReadOnlySpan<char> Get(ReadOnlySpan<char> text) => unsafe(text.UnsafeSlice(1, 2));")]
	[InlineData("static Span<char> Get(Span<char> text) => unsafe(text.UnsafeSlice(1, 2));")]
	[InlineData("""
		static char Get(ReadOnlySpan<char> text, nuint index)
		{
			ref char start = ref unsafe(Unsafe.AsRef(in text.Ref()));
			return unsafe(Unsafe.Add(ref start, index));
		}
		""")]
	[InlineData("""
		static string Get(ReadOnlySpan<char> text, int length)
		{
			SpanStringBuilder builder = length <= 16 ? new(stackalloc char[length]) : new(length);
			try
			{
				AppendQuoted(ref builder, text);
				return builder.ToString();
			}
			finally
			{
				builder.Dispose();
			}

			static void AppendQuoted(ref SpanStringBuilder builder, ReadOnlySpan<char> text)
			{
				builder.Append('"');
				builder.Append(text);
				builder.Append('"');
			}
		}
		""")]
	[InlineData("""
		static bool EndsWithSpace(int number)
		{
			using SpanStringBuilder builder = new(64);
			Span<char> digits = stackalloc char[11];
			_ = number.TryFormat(digits, out int written);
			builder.Append(digits[..written]);
			builder.Append(builder.AsSpan());
			return builder.AsSpan() is [.., ' '];
		}
		""")]
	public void Intended_use_compiles_without_warnings(string member)
	{
		Assert.Empty(GetProblems(member));
	}

	[Theory]
	[InlineData("static void Set(ReadOnlySpan<char> text) { unsafe { text.Ref() = 'x'; } }", "CS8331")]
	[InlineData("static ref char Get(ReadOnlySpan<char> text) => ref unsafe(text.Ref());", "CS8333")]
	[InlineData("static Span<char> Get(ReadOnlySpan<char> text) => unsafe(text.UnsafeSlice(1, 2));", "CS0029")]
	public void What_comes_from_a_read_only_span_is_read_only(string member, string expected)
	{
		Assert.Equal([expected], GetProblems(member));
	}

	[Theory]
	[InlineData("static char Get(ReadOnlySpan<char> text) => text.Ref();")]
	[InlineData("static char Get(Span<char> text) => text.Ref();")]
	[InlineData("static ReadOnlySpan<char> Get(ReadOnlySpan<char> text) => text.UnsafeSlice(1, 2);")]
	[InlineData("static Span<char> Get(Span<char> text) => text.UnsafeSlice(1, 2);")]
	public void Unchecked_access_needs_an_unsafe_context(string member)
	{
		Assert.Equal(["CS9362"], GetProblems(member));
	}

	[Theory]
	[InlineData("static ref readonly char Get() { ReadOnlySpan<char> local = stackalloc char[4]; return ref unsafe(local.Ref()); }")]
	[InlineData("static ref char Get() { Span<char> local = stackalloc char[4]; return ref unsafe(local.Ref()); }")]
	[InlineData("static ReadOnlySpan<char> Get() { ReadOnlySpan<char> local = stackalloc char[4]; return unsafe(local.UnsafeSlice(1, 2)); }")]
	[InlineData("static Span<char> Get() { Span<char> local = stackalloc char[4]; return unsafe(local.UnsafeSlice(1, 2)); }")]
	[InlineData("""
		static Span<char> Get(int length)
		{
			using RentedBuffer<char> buffer = length <= 16 ? new(stackalloc char[length]) : new(length);
			return buffer.Span;
		}
		""")]
	[InlineData("static Span<char> Get(int length) { using scoped RentedBuffer<char> buffer = new(length); return buffer.Span; }")]
	[InlineData("static ReadOnlySpan<char> Get() { using SpanStringBuilder builder = new(stackalloc char[16]); return builder.AsSpan(); }")]
	[InlineData("static SpanStringBuilder Get() { SpanStringBuilder builder = new(stackalloc char[16]); return builder; }")]
	public void Memory_cannot_leave_the_method_that_it_belongs_to(string member)
	{
		Assert.Contains("CS8352", GetProblems(member));
	}

	[Fact]
	public void A_rented_buffer_cannot_be_used_across_an_await()
	{
		Assert.Equal(
			["CS4007"],
			GetProblems("""
				static async Task<int> GetAsync(int length)
				{
					using RentedBuffer<char> buffer = new(length);
					await Task.Yield();
					return buffer.Span.Length;
				}
				""").Distinct());
	}

	/// <summary>
	/// Compiles a member that can use the internal types of SymNet, and gets the IDs of its errors and warnings.
	/// </summary>
	private static IEnumerable<string> GetProblems(string member)
	{
		string source = $$"""
			using System;
			using System.IO;
			using System.Runtime.CompilerServices;
			using System.Threading.Tasks;
			using SymNet.Buffers;

			internal static class Container
			{
				{{member}}
			}
			""";

		// SymNet shows its internal types to an assembly with this name.
		using MemoryStream stream = new();
		return CSharpCompilation.Create(
				"SymNet.Tests",
				[CSharpSyntaxTree.ParseText(source, s_parseOptions)],
				s_references,
				new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true))
			.Emit(stream, cancellationToken: TestContext.Current.CancellationToken)
			.Diagnostics
			.Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning)
			.Select(static diagnostic => diagnostic.Id);
	}
}
