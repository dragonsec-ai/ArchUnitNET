namespace ArchUnitSharp.Extraction.Tests;

using ArchUnitSharp.Common.Extraction;

/// <summary>
/// The resolver binds files that belong to no project (the loose-file mode): every file is compiled
/// together against the running .NET's framework, and an edge runs from the file that uses a type or
/// member to the file that declares it, or to the namespace of a framework type.
/// </summary>
public class ImportResolverTests
{
    private static IReadOnlyList<Edge> Resolve(params (string Identifier, string Source)[] files)
    {
        SourceFile[] sourceFiles = files
            .Select(file => new SourceFile(file.Identifier, $"/repo/{file.Identifier}"))
            .ToArray();
        return ImportResolver.Resolve(sourceFiles, files.Select(file => file.Source).ToArray());
    }

    private static IReadOnlyList<string> InternalTargets(IReadOnlyList<Edge> edges, string source) =>
        edges.Where(edge => edge.Source == source && !edge.External).Select(edge => edge.Target).ToArray();

    [Fact]
    public void Resolve_edges_to_the_file_declaring_a_used_type()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/Models/Car.cs", "namespace MyApp.Models { public class Car { } }"),
            ("src/App/Program.cs", "using MyApp.Models; namespace MyApp.App { public class Program { private Car _car; } }"));

        Edge edge = Assert.Single(edges);
        Assert.Equal("src/App/Program.cs", edge.Source);
        Assert.Equal("src/Models/Car.cs", edge.Target);
        Assert.False(edge.External);
        Assert.Equal(ImportKind.Reference, edge.ImportKinds);
    }

    [Fact]
    public void Resolve_creates_no_edge_for_an_unused_using_directive()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/Models/Car.cs", "namespace MyApp.Models { public class Car { } }"),
            ("src/App/Program.cs", "using MyApp.Models; using System.Text; namespace MyApp.App { public class Program { } }"));

        Assert.Empty(edges);
    }

    [Fact]
    public void Resolve_edges_only_to_the_file_of_the_used_type_not_to_its_whole_namespace()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/Models/Car.cs", "namespace MyApp.Models { public class Car { } }"),
            ("src/Models/Bike.cs", "namespace MyApp.Models { public class Bike { } }"),
            ("src/Models/Internal/Secret.cs", "namespace MyApp.Models.Internal { public class Secret { } }"),
            ("src/App/Program.cs", "using MyApp.Models; namespace MyApp.App { public class Program { private Car _car; } }"));

        Assert.Equal(new[] { "src/Models/Car.cs" }, InternalTargets(edges, "src/App/Program.cs"));
    }

    [Fact]
    public void Resolve_does_not_edge_a_parent_namespace_import_to_the_files_of_nested_namespaces()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/AppInfo.cs", "namespace App { public static class AppInfo { public const string Name = \"app\"; } }"),
            ("src/Infrastructure/Db.cs", "namespace App.Infrastructure { public class Db { } }"),
            ("src/Startup.cs", "using App; namespace Host { public class Startup { private string _name = AppInfo.Name; } }"));

        Assert.Equal(new[] { "src/AppInfo.cs" }, InternalTargets(edges, "src/Startup.cs"));
    }

    [Fact]
    public void Resolve_binds_a_fully_qualified_name_without_a_using()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/Persistence/Store.cs", "namespace MyApp.Persistence { public class Store { public int Count => 0; } }"),
            ("src/App/Program.cs", "namespace MyApp.App { public class Program { public int Run() => new MyApp.Persistence.Store().Count; } }"));

        Assert.Equal(new[] { "src/Persistence/Store.cs" }, InternalTargets(edges, "src/App/Program.cs"));
    }

    [Fact]
    public void Resolve_binds_a_global_qualified_name()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/Persistence/Store.cs", "namespace MyApp.Persistence { public class Store { } }"),
            ("src/App/Program.cs", "namespace MyApp.App { public class Program { private global::MyApp.Persistence.Store _store; } }"));

        Assert.Equal(new[] { "src/Persistence/Store.cs" }, InternalTargets(edges, "src/App/Program.cs"));
    }

    [Fact]
    public void Resolve_binds_a_type_of_the_same_namespace_declared_in_another_file()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/Orders/OrderLine.cs", "namespace MyApp.Orders { public class OrderLine { public Order Owner; } }"),
            ("src/Orders/Order.cs", "namespace MyApp.Orders { public class Order { public OrderLine Line; } }"));

        Assert.Equal(new[] { "src/Orders/OrderLine.cs" }, InternalTargets(edges, "src/Orders/Order.cs"));
        Assert.Equal(new[] { "src/Orders/Order.cs" }, InternalTargets(edges, "src/Orders/OrderLine.cs"));
    }

    [Fact]
    public void Resolve_binds_a_type_of_an_enclosing_namespace()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/Settings.cs", "namespace MyApp { public class Settings { } }"),
            ("src/App/Program.cs", "namespace MyApp.App { public class Program { private Settings _settings; } }"));

        Assert.Equal(new[] { "src/Settings.cs" }, InternalTargets(edges, "src/App/Program.cs"));
    }

    [Fact]
    public void Resolve_charges_a_type_used_through_a_global_using_to_the_file_that_uses_it()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/GlobalUsings.cs", "global using MyApp.Caching;"),
            ("src/Caching/CacheStore.cs", "namespace MyApp.Caching { public class CacheStore { } }"),
            ("src/App/Program.cs", "namespace MyApp.App { public class Program { private CacheStore _cache; } }"));

        Assert.Equal(new[] { "src/Caching/CacheStore.cs" }, InternalTargets(edges, "src/App/Program.cs"));
        Assert.Empty(InternalTargets(edges, "src/GlobalUsings.cs"));
    }

    [Fact]
    public void Resolve_charges_an_extension_method_call_to_the_file_declaring_the_extension()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/Models/Car.cs", "namespace MyApp.Models { public class Car { } }"),
            ("src/Mapping/CarExtensions.cs",
             "namespace MyApp.Mapping { public static class CarExtensions { public static string Describe(this MyApp.Models.Car car) => \"car\"; } }"),
            ("src/App/Program.cs",
             "using MyApp.Mapping; namespace MyApp.App { public class Program { public string Run(MyApp.Models.Car car) => car.Describe(); } }"));

        Assert.Equal(
            new[] { "src/Mapping/CarExtensions.cs", "src/Models/Car.cs" },
            InternalTargets(edges, "src/App/Program.cs"));
    }

    [Fact]
    public void Resolve_binds_attributes_typeof_nameof_patterns_and_generic_constraints()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/Auditing/AuditedAttribute.cs", "namespace MyApp.Auditing { public class AuditedAttribute : System.Attribute { } }"),
            ("src/Diagnostics/TypeofTarget.cs", "namespace MyApp.Diagnostics { public class TypeofTarget { } }"),
            ("src/Diagnostics/NameofTarget.cs", "namespace MyApp.Diagnostics { public class NameofTarget { } }"),
            ("src/Diagnostics/PatternTarget.cs", "namespace MyApp.Diagnostics { public class PatternTarget { } }"),
            ("src/Diagnostics/IConstraint.cs", "namespace MyApp.Diagnostics { public interface IConstraint { } }"),
            ("src/App/Program.cs",
             "namespace MyApp.App {\n"
             + "  [MyApp.Auditing.Audited]\n"
             + "  public class Program {\n"
             + "    public System.Type Type() => typeof(MyApp.Diagnostics.TypeofTarget);\n"
             + "    public string Name() => nameof(MyApp.Diagnostics.NameofTarget);\n"
             + "    public bool Is(object value) => value is MyApp.Diagnostics.PatternTarget;\n"
             + "    public void Use<T>() where T : MyApp.Diagnostics.IConstraint { }\n"
             + "  }\n"
             + "}"));

        Assert.Equal(
            new[]
            {
                "src/Auditing/AuditedAttribute.cs",
                "src/Diagnostics/IConstraint.cs",
                "src/Diagnostics/NameofTarget.cs",
                "src/Diagnostics/PatternTarget.cs",
                "src/Diagnostics/TypeofTarget.cs",
            },
            InternalTargets(edges, "src/App/Program.cs"));
    }

    [Fact]
    public void Resolve_charges_a_member_to_the_partial_file_that_declares_it()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/Models/Car.Engine.cs", "namespace MyApp.Models { public partial class Car { public void Start() { } } }"),
            ("src/Models/Car.Paint.cs", "namespace MyApp.Models { public partial class Car { public void Paint() { } } }"),
            ("src/App/Program.cs", "namespace MyApp.App { public class Program { public void Run(MyApp.Models.Car car) => car.Start(); } }"));

        Assert.Equal(
            new[] { "src/Models/Car.Engine.cs", "src/Models/Car.Paint.cs" },
            InternalTargets(edges, "src/App/Program.cs"));

        IReadOnlyList<Edge> memberOnly = Resolve(
            ("src/Models/Car.Engine.cs", "namespace MyApp.Models { public partial class Car { public static void Start() { } } }"),
            ("src/Models/Car.Paint.cs", "namespace MyApp.Models { public partial class Car { public void Paint() { } } }"),
            ("src/App/Program.cs", "using static MyApp.Models.Car; namespace MyApp.App { public class Program { public void Run() => Start(); } }"));

        Assert.Equal(new[] { "src/Models/Car.Engine.cs" }, InternalTargets(memberOnly, "src/App/Program.cs"));
    }

    [Fact]
    public void Resolve_binds_an_alias_to_the_type_it_names_and_its_type_arguments()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/Models/Car.cs", "namespace MyApp.Models { public class Car { } }"),
            ("src/App/Program.cs",
             "using Cars = System.Collections.Generic.List<MyApp.Models.Car>;\n"
             + "namespace MyApp.App { public class Program { private Cars _cars; } }"));

        Assert.Equal(new[] { "src/Models/Car.cs" }, InternalTargets(edges, "src/App/Program.cs"));
        Assert.Contains(edges, edge => edge.Source == "src/App/Program.cs" && edge.Target == "System.Collections.Generic" && edge.External);
    }

    [Fact]
    public void Resolve_charges_the_type_arguments_the_compiler_infers_for_a_generic_method()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/Models/Car.cs", "namespace MyApp.Models { public class Car { } }"),
            ("src/Models/Mileage.cs", "namespace MyApp.Models { public class Mileage { } }"),
            ("src/Models/Garage.cs",
             "namespace MyApp.Models { public class Garage { public System.Collections.Generic.IEnumerable<(Car Car, Mileage Mileage)> Cars => null; } }"),
            ("src/App/Program.cs",
             "using System.Linq;\n"
             + "namespace MyApp.App { public class Program { public int Run(MyApp.Models.Garage garage) => garage.Cars.Count(); } }"));

        Assert.Equal(
            new[] { "src/Models/Car.cs", "src/Models/Garage.cs", "src/Models/Mileage.cs" },
            InternalTargets(edges, "src/App/Program.cs"));
    }

    [Fact]
    public void Resolve_charges_the_type_arguments_of_the_constructed_type_a_member_is_used_on()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/Models/Key.cs", "namespace MyApp.Models { public class Key { } }"),
            ("src/Models/Holder.cs",
             "namespace MyApp.Models { public class Holder { public System.Collections.Generic.Dictionary<Key, string> Map { get; } = new(); } }"),
            ("src/App/Program.cs",
             "namespace MyApp.App { public class Program { public int Run(MyApp.Models.Holder holder) => holder.Map.Values.Count; } }"));

        Assert.Equal(new[] { "src/Models/Holder.cs", "src/Models/Key.cs" }, InternalTargets(edges, "src/App/Program.cs"));
    }

    [Fact]
    public void Resolve_charges_the_element_types_of_a_tuple_whose_elements_a_lambda_reads()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/Models/Car.cs", "namespace MyApp.Models { public class Car { } }"),
            ("src/Models/Mileage.cs", "namespace MyApp.Models { public class Mileage { } }"),
            ("src/Models/Garage.cs",
             "namespace MyApp.Models { public class Garage { public (Car Car, Mileage Mileage) Best => default; } }"),
            ("src/App/Program.cs",
             "namespace MyApp.App { public class Program { public object Run(MyApp.Models.Garage garage) => garage.Best.Car; } }"));

        Assert.Equal(
            new[] { "src/Models/Car.cs", "src/Models/Garage.cs", "src/Models/Mileage.cs" },
            InternalTargets(edges, "src/App/Program.cs"));
        Assert.DoesNotContain(edges, edge => edge.Source == "src/App/Program.cs" && edge.External);
    }

    [Fact]
    public void Resolve_binds_alias_any_type_directives_without_failing()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/Models/Car.cs", "namespace MyApp.Models { public class Car { } }"),
            ("src/App/Program.cs",
             "using Point = (int X, int Y);\n"
             + "using Buffer = byte[];\n"
             + "using Number = int;\n"
             + "using Pair = (MyApp.Models.Car Left, int Right);\n"
             + "namespace MyApp.App { public class Program { private Point _point; private Buffer _buffer; private Number _number; private Pair _pair; } }"));

        Assert.Equal(new[] { "src/Models/Car.cs" }, InternalTargets(edges, "src/App/Program.cs"));
    }

    [Fact]
    public void Resolve_keeps_a_used_framework_type_as_an_external_edge_to_its_namespace()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/App/Program.cs", "using System.Text; namespace MyApp.App { public class Program { private StringBuilder _builder; } }"));

        Edge edge = Assert.Single(edges);
        Assert.Equal("src/App/Program.cs", edge.Source);
        Assert.Equal("System.Text", edge.Target);
        Assert.True(edge.External);
        Assert.Equal(ImportKind.Reference, edge.ImportKinds);
    }

    [Fact]
    public void Resolve_does_not_turn_a_project_file_declaring_a_framework_namespace_into_a_target_of_every_using()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/Infrastructure/Polyfills/IsExternalInit.cs",
             "namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }"),
            ("src/Domain/Order.cs",
             "using System; namespace App.Domain { public class Order { public DateTime Created { get; init; } } }"));

        Assert.Empty(InternalTargets(edges, "src/Domain/Order.cs"));
        Assert.Contains(edges, edge => edge.Source == "src/Domain/Order.cs" && edge.Target == "System" && edge.External);
    }

    [Fact]
    public void Resolve_binds_a_file_with_a_syntax_error_as_a_source_and_as_a_target()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/Models/Car.cs", "namespace MyApp.Models { public class Car { "),
            ("src/Persistence/Store.cs", "namespace MyApp.Persistence { public class Store { } }"),
            ("src/App/Program.cs",
             "using MyApp.Models; namespace MyApp.App { public class Program { private Car _car; private MyApp.Persistence.Store _store "));

        Assert.Equal(
            new[] { "src/Models/Car.cs", "src/Persistence/Store.cs" },
            InternalTargets(edges, "src/App/Program.cs"));
    }

    [Fact]
    public void Resolve_binds_a_file_whose_error_directive_sits_in_an_inactive_region()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/Persistence/Store.cs", "namespace MyApp.Persistence { public class Store { } }"),
            ("src/App/Guarded.cs",
             "#if !NET8_0_OR_GREATER\n#error This file needs .NET 8 or later.\n#endif\n"
             + "using MyApp.Persistence;\nnamespace MyApp.App { public class Guarded { private Store _store; } }"));

        Assert.Equal(new[] { "src/Persistence/Store.cs" }, InternalTargets(edges, "src/App/Guarded.cs"));
    }

    [Fact]
    public void Resolve_parses_with_the_debug_and_framework_symbols_of_a_real_build()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/Diagnostics/Tracer.cs", "namespace MyApp.Diagnostics { public class Tracer { } }"),
            ("src/Modern/Clock.cs", "namespace MyApp.Modern { public class Clock { } }"),
            ("src/Legacy/Clock.cs", "namespace MyApp.Legacy { public class Clock { } }"),
            ("src/App/Program.cs",
             "#if DEBUG\nusing MyApp.Diagnostics;\n#endif\n"
             + "#if NET8_0_OR_GREATER\nusing MyApp.Modern;\n#else\nusing MyApp.Legacy;\n#endif\n"
             + "namespace MyApp.App { public class Program {\n"
             + "#if DEBUG\n  private Tracer _tracer;\n#endif\n"
             + "  private Clock _clock;\n} }"));

        Assert.Equal(
            new[] { "src/Diagnostics/Tracer.cs", "src/Modern/Clock.cs" },
            InternalTargets(edges, "src/App/Program.cs"));
    }

    [Fact]
    public void Resolve_drops_the_references_of_a_line_marked_with_an_ignore_comment()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/Models/Car.cs", "namespace MyApp.Models { public class Car { } }"),
            ("src/Models/Bike.cs", "namespace MyApp.Models { public class Bike { } }"),
            ("src/App/Program.cs",
             "using MyApp.Models;\nnamespace MyApp.App { public class Program {\n"
             + "  private Car _car; // archunit: ignore\n"
             + "  // archunit: ignore\n"
             + "  private Bike _bike;\n"
             + "  private Bike _other;\n"
             + "} }"));

        Assert.Equal(new[] { "src/Models/Bike.cs" }, InternalTargets(edges, "src/App/Program.cs"));

        IReadOnlyList<Edge> allIgnored = Resolve(
            ("src/Models/Car.cs", "namespace MyApp.Models { public class Car { } }"),
            ("src/App/Program.cs",
             "using MyApp.Models;\nnamespace MyApp.App { public class Program {\n"
             + "  private Car _car; // archunit: ignore\n"
             + "} }"));

        Assert.Empty(allIgnored);
    }

    [Fact]
    public void Resolve_drops_every_reference_a_marked_using_directive_brings_in()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/Models/Car.cs", "namespace MyApp.Models { public class Car { } }"),
            ("src/Persistence/Store.cs", "namespace MyApp.Persistence { public class Store { } }"),
            ("src/App/Program.cs",
             "using MyApp.Models; // archunit: ignore\n"
             + "namespace MyApp.App { public class Program { private Car _car; private MyApp.Models.Car _other; private MyApp.Persistence.Store _store; } }"));

        Assert.Equal(new[] { "src/Persistence/Store.cs" }, InternalTargets(edges, "src/App/Program.cs"));
    }

    [Fact]
    public void Resolve_drops_a_scoped_ignore_only_for_the_named_module()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/Models/Car.cs", "namespace MyApp.Models { public class Car { } }"),
            ("src/Persistence/Store.cs", "namespace MyApp.Persistence { public class Store { } }"),
            ("src/App/Program.cs",
             "namespace MyApp.App { public class Program {\n"
             + "  private (MyApp.Models.Car, MyApp.Persistence.Store) _pair; // archunit: ignore MyApp.Models\n"
             + "} }"));

        Assert.Equal(new[] { "src/Persistence/Store.cs" }, InternalTargets(edges, "src/App/Program.cs"));
    }

    [Fact]
    public void Resolve_keeps_a_reference_whose_scoped_ignore_names_another_module()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/Models/Car.cs", "namespace MyApp.Models { public class Car { } }"),
            ("src/App/Program.cs",
             "using MyApp.Models; // archunit: ignore Other.App\n"
             + "namespace MyApp.App { public class Program { private Car _car; } }"));

        Assert.Equal(new[] { "src/Models/Car.cs" }, InternalTargets(edges, "src/App/Program.cs"));
    }

    [Fact]
    public void Resolve_never_returns_a_self_edge()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/App/Program.cs", "namespace MyApp.App { public class Program { public static Program Create() => new Program(); } }"));

        Assert.Empty(edges);
    }

    [Fact]
    public void Resolve_produces_no_edges_from_a_file_with_no_references()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("src/Models/Car.cs", "namespace MyApp.Models { public class Car { } }"));

        Assert.Empty(edges);
    }

    [Fact]
    public void Resolve_sorts_edges_by_source_then_target()
    {
        IReadOnlyList<Edge> edges = Resolve(
            ("z/Zeta.cs", "namespace Zeta { public class Z { } }"),
            ("y/Alpha.cs", "namespace Alpha { public class A { } }"),
            ("x/Beta.cs", "namespace Beta { public class B { } }"),
            ("b/File.cs", "namespace B { class C { Zeta.Z z; Alpha.A a; } }"),
            ("a/File.cs", "namespace A { class C { Beta.B b; } }"));

        Assert.Equal(
            new[] { ("a/File.cs", "x/Beta.cs"), ("b/File.cs", "y/Alpha.cs"), ("b/File.cs", "z/Zeta.cs") },
            edges.Select(edge => (edge.Source, edge.Target)));
    }

    [Fact]
    public void Resolve_returns_a_fresh_list_on_every_call()
    {
        IReadOnlyList<Edge> first = Resolve(("a/File.cs", "namespace A { class C { System.Uri u; } }"));
        IReadOnlyList<Edge> second = Resolve(("a/File.cs", "namespace A { class C { System.Uri u; } }"));

        Assert.NotSame(first, second);
        Assert.Equal(first, second);
    }

    [Fact]
    public void Resolve_rejects_a_null_file_list()
    {
        Assert.Throws<ArgumentNullException>(() =>
            ImportResolver.Resolve(null!, Array.Empty<string>()));
    }

    [Fact]
    public void Resolve_rejects_a_null_code_list()
    {
        Assert.Throws<ArgumentNullException>(() =>
            ImportResolver.Resolve(Array.Empty<SourceFile>(), null!));
    }

    [Fact]
    public void Resolve_rejects_mismatched_list_lengths()
    {
        var file = new SourceFile("a/File.cs", "/repo/a/File.cs");

        Assert.Throws<ArgumentException>(() =>
            ImportResolver.Resolve(new[] { file }, Array.Empty<string>()));
    }

    [Fact]
    public void Resolve_rejects_a_null_code_entry()
    {
        var file = new SourceFile("a/File.cs", "/repo/a/File.cs");

        Assert.Throws<ArgumentException>(() =>
            ImportResolver.Resolve(new[] { file }, new string[] { null! }));
    }
}
