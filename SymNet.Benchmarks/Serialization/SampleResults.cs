using SymNet.Analysis;

namespace SymNet.Benchmarks.Serialization;

/// <summary>
/// Creates the values and results to serialize, which are always the same ones.
/// </summary>
internal static class SampleResults
{
	private const int CONTAINERS_PER_FILE = 3;
	private const int FILES_PER_PROJECT = 6;
	private const int REFERENCES_PER_CONTAINER = 2;
	private const int SEED = 4242;

	private static readonly (ReferenceUsage Usage, int Weight)[] s_mix =
	[
		(ReferenceUsage.Call, 34),
		(ReferenceUsage.Read, 18),
		(ReferenceUsage.Write, 8),
		(ReferenceUsage.Create, 7),
		(ReferenceUsage.ParameterType, 7),
		(ReferenceUsage.TypeArgument, 6),
		(ReferenceUsage.MemberType, 4),
		(ReferenceUsage.ReturnType, 4),
		(ReferenceUsage.VariableType, 3),
		(ReferenceUsage.Documentation, 3),
		(ReferenceUsage.MemberAccess, 2),
		(ReferenceUsage.NameOf, 2),
		(ReferenceUsage.MethodGroup, 1),
		(ReferenceUsage.Cast, 1),
	];

	private static readonly string[] s_lines =
	[
		"return this.QueryAsync(loaded => Queries.FindTypesAsync(loaded, name, cancellationToken));",
		"_orders.Add(order);",
		"private readonly Dictionary<string, List<Order>> _ordersByCustomer;",
		"if (order.Total > limit && !order.IsApproved)",
		"throw new InvalidOperationException($\"Order '{order.Id}' has no customer.\");",
		"/// <see cref=\"Order.Total\"/> includes the tax.",
		"Assert.Equal(\"Main St.\", order.Address?.Street);",
		"order.Total += line.Price * line.Quantity;",
		"public async Task<Order?> FindAsync(OrderId id, CancellationToken cancellationToken)",
		"yield return order;",
	];

	/// <summary>
	/// Creates a sequence of values.
	/// </summary>
	/// <param name="pattern">How the values follow each other.</param>
	/// <param name="count">The number of values.</param>
	/// <returns>The values.</returns>
	internal static ReferenceUsage[] CreateUsages(UsagePattern pattern, int count)
	{
		Random random = new(SEED);
		ReferenceUsage[] usages = new ReferenceUsage[count];
		for (int i = 0; i < usages.Length; i++)
		{
			usages[i] = pattern switch
			{
				UsagePattern.Same => ReferenceUsage.Call,
				UsagePattern.Typical => Pick(random),
				_ => (ReferenceUsage)random.Next((int)ReferenceUsage.Unknown + 1),
			};
		}

		return usages;
	}

	/// <summary>
	/// Creates the result of a search.
	/// </summary>
	/// <param name="references">The number of references in it.</param>
	/// <returns>The result.</returns>
	internal static ReferencesResult Create(int references)
	{
		ReferenceUsage[] usages = CreateUsages(UsagePattern.Typical, references);
		List<ProjectReferences> projects = [];
		int next = 0;
		while (next < references)
		{
			ProjectIdentity project = new($"src/Company.Product.Area{projects.Count}/Company.Product.Area{projects.Count}.csproj", "net11.0");
			List<FileReferences> files = [];
			while (next < references && files.Count < FILES_PER_PROJECT)
			{
				List<ContainerReferences> containers = [];
				while (next < references && containers.Count < CONTAINERS_PER_FILE)
				{
					ReferenceSummary[] group = new ReferenceSummary[Math.Min(REFERENCES_PER_CONTAINER, references - next)];
					for (int i = 0; i < group.Length; i++, next++)
					{
						group[i] = new ReferenceSummary(
							Line: 17 + (next * 13 % 900),
							Column: 9 + (next * 7 % 60),
							usages[next],
							s_lines[next % s_lines.Length],
							IsImplicit: false,
							IsCandidate: false);
					}

					containers.Add(new ContainerReferences(
						$"M:Company.Product.Area{projects.Count}.OrderService{files.Count}.Process{containers.Count}(Company.Product.Order,System.Threading.CancellationToken)",
						SourceFile: null,
						group));
				}

				files.Add(new FileReferences(
					$"src/Company.Product.Area{projects.Count}/Orders/OrderService{files.Count}.cs",
					IsSourceGenerated: false,
					containers));
			}

			projects.Add(new ProjectReferences(project, files));
		}

		return new ReferencesResult(
			new SymbolIdentity(new ProjectIdentity("src/Company.Product/Company.Product.csproj", "net11.0"), "T:Company.Product.Order"),
			references,
			projects,
			RelatedMembers: null,
			TotalUnresolved: null,
			Unresolved: null,
			LoadProblemCount: 0,
			Limitations: null,
			Freshness: null);
	}

	/// <summary>
	/// Chooses a value, with the common ones more often than the others.
	/// </summary>
	/// <param name="random">The source of random numbers.</param>
	/// <returns>The value.</returns>
	private static ReferenceUsage Pick(Random random)
	{
		int ticket = random.Next(100);
		foreach ((ReferenceUsage usage, int weight) in s_mix)
		{
			ticket -= weight;
			if (ticket < 0)
			{
				return usage;
			}
		}

		throw new UnreachableException("The weights add up to 100.");
	}
}

/// <summary>
/// Represents how the values in a sequence follow each other, which decides how well a processor predicts a switch.
/// </summary>
public enum UsagePattern
{
	/// <summary>
	/// The same value every time, which a processor always predicts.
	/// </summary>
	Same,

	/// <summary>
	/// A random order in which the values that are common in code come up most.
	/// </summary>
	Typical,

	/// <summary>
	/// A random order in which every value is as likely as the others, which a processor can't predict.
	/// </summary>
	Uniform,
}
