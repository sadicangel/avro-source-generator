using System.Text;
using AvroSourceGenerator.Cli;
using AvroSourceGenerator.Compiler;
using AvroSourceGenerator.Compiler.Configuration;
using AvroSourceGenerator.Diagnostics;
using AvroSourceGenerator.Schemas;
using AvroSourceGenerator.Text;
using AvroSourceGenerator.UnitTests.Compiler;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AvroSourceGenerator.UnitTests;

public sealed class CliTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "avro-cli-tests", Guid.NewGuid().ToString("N"));

    private string Output => Path.Combine(_directory, "output");

    [Theory]
    [InlineData("avsc")]
    [InlineData("avdl")]
    public async Task Avro_commands_map_nullable_values_dictionaries_and_logical_types(string format)
    {
        var source = Write("Model.cs", """
            using System;
            using System.Collections.Generic;
            public record Model(int? Count, Dictionary<string, Guid?> Keys, DateOnly Day,
                TimeOnly Clock, DateTime Created, DateTimeOffset Updated, decimal Price);
            """);
        var (code, _, error) = await Run(format, source, "-o", Output);
        Assert.True(code == 0, error);

        var record = ReadRecord(Path.Combine(Output, $"Model.{format}"));
        var fields = record.Fields.ToDictionary(field => field.Name.SchemaName, field => field.Type);
        Assert.Equal([SchemaType.Null, SchemaType.Int], Assert.IsType<UnionSchema>(fields["Count"]).Schemas.Select(schema => schema.SchemaType));
        var map = Assert.IsType<MapSchema>(fields["Keys"]);
        var values = Assert.IsType<UnionSchema>(map.ValueSchema);
        Assert.Equal(SchemaType.Null, values.Schemas[0].SchemaType);
        Assert.Equal("uuid", Assert.IsType<LogicalSchema>(values.Schemas[1]).SchemaName.Name);
        Assert.Equal("date", Assert.IsType<LogicalSchema>(fields["Day"]).SchemaName.Name);
        Assert.Equal("time-millis", Assert.IsType<LogicalSchema>(fields["Clock"]).SchemaName.Name);
        Assert.Equal("timestamp-millis", Assert.IsType<LogicalSchema>(fields["Created"]).SchemaName.Name);
        Assert.Equal("timestamp-millis", Assert.IsType<LogicalSchema>(fields["Updated"]).SchemaName.Name);
        var price = Assert.IsType<LogicalSchema>(fields["Price"]);
        Assert.Equal("decimal", price.SchemaName.Name);
        Assert.Equal(57, price.Properties["precision"].GetInt32());
        Assert.Equal(28, price.Properties["scale"].GetInt32());
    }

    [Theory]
    [InlineData("avsc")]
    [InlineData("avdl")]
    public async Task Avro_commands_include_XML_summaries_and_positional_parameter_docs_on_request(string format)
    {
        var source = Write("Model.cs", """
            namespace @record.Example.@enum;
            /// <summary>Model summary.</summary>
            /// <param name="Count">Count parameter.</param>
            public record Model(int Count)
            {
                /// <summary>Value for <see langword="null"/>.</summary>
                public string? @string { get; init; }
            }
            """);
        var path = Path.Combine(Output, $"record.Example.enum.Model.{format}");
        var (code, _, error) = await Run(format, source, "-o", Output, "--documentation", "xml");
        Assert.True(code == 0, error);
        var documented = ReadRecord(path);
        Assert.Equal("record.Example.enum", documented.SchemaName.Namespace);
        Assert.Equal("Model summary.", documented.Documentation);
        Assert.Equal("Count parameter.", documented.Fields[0].Documentation);
        Assert.Equal("Value for null.", documented.Fields[1].Documentation);
        Assert.Equal("string", documented.Fields[1].Name.SchemaName);

        Assert.Equal(0, (await Run(format, source, "-o", Output, "--documentation", "none", "--force")).Code);
        var undocumented = ReadRecord(path);
        Assert.Null(undocumented.Documentation);
        Assert.All(undocumented.Fields, field => Assert.Null(field.Documentation));
    }

    [Theory]
    [InlineData("avsc", "System.IDisposable")]
    [InlineData("avdl", "System.Collections.Generic.Dictionary<int, string>")]
    public async Task Avro_commands_report_unsupported_property_types_at_the_source(string format, string type)
    {
        var source = Write("Model.cs", $"public record Model({type} Value);");
        var (code, output, error) = await Run(format, source, "-o", Output);
        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Contains($"{source}(1,", error);
        Assert.Contains("Cannot map property 'Model.Value'", error);
        Assert.Contains(type, error);
        Assert.False(Directory.Exists(Output));
    }

    [Theory]
    [InlineData("avsc")]
    [InlineData("avdl")]
    public async Task Avro_commands_select_a_root_and_share_force_and_check_behavior(string format)
    {
        var source = Write("Models.cs", """
            namespace Contracts;
            public record Note(Kind Kind);
            public enum Kind { Sharp }
            public record Unsupported(System.IDisposable Value);
            """);
        string[] args = [format, source, "-o", Output, "--type", "Contracts.Note"];
        Assert.Equal(1, (await Run([.. args, "--check"])).Code);
        Assert.False(Directory.Exists(Output));
        var (code, _, error) = await Run(args);
        Assert.True(code == 0, error);
        var path = Assert.Single(Directory.GetFiles(Output));
        Assert.Equal(Path.Combine(Output, $"Contracts.Note.{format}"), path);
        Assert.Equal(0, (await Run("cs", path, "-o", Path.Combine(_directory, "roundtrip"))).Code);
        Assert.Equal(0, (await Run([.. args, "--check"])).Code);
        var expected = File.ReadAllText(path);
        File.WriteAllText(path, "stale");
        Assert.Equal(1, (await Run([.. args, "--check"])).Code);
        Assert.Equal("stale", File.ReadAllText(path));
        Assert.Equal(0, (await Run([.. args, "-f"])).Code);
        Assert.Equal(expected, File.ReadAllText(path));
        Assert.Equal(2, (await Run([.. args, "--force", "--check"])).Code);
        Assert.Equal(2, (await Run(format, source, "-o", Output, "--type", "Contracts.Missing")).Code);
    }

    private static RecordSchema ReadRecord(string path)
    {
        var compilation = AvroCompiler.Compile([new SourceText(path, File.ReadAllText(path))],
            new AvroParseOptions(GenerationTarget.Modern, LanguageFeatures.All), cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(compilation.IsValid, string.Join(Environment.NewLine, compilation.Diagnostics));
        var root = Assert.IsAssignableFrom<AvroSchema>(Assert.Single(compilation.Files).RootSchema);
        return Assert.IsType<RecordSchema>(compilation.Schemas[root.SchemaName]);
    }

    [Theory]
    [InlineData("avsc")]
    [InlineData("avdl")]
    public async Task Avro_commands_generate_round_trip_schemas_from_standalone_CSharp(string format)
    {
        var source = Write("Models.cs", "namespace Contracts; public record Order(string? Name); public enum Status { Pending }");
        var (code, output, error) = await Run(format, source, "-o", Output);
        Assert.Equal(0, code);
        Assert.Empty(error);
        var files = Directory.GetFiles(Output).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal([Path.Combine(Output, $"Contracts.Order.{format}"), Path.Combine(Output, $"Contracts.Status.{format}")], files);
        Assert.All(files, path => Assert.Contains(path, output));
        var (roundTripCode, _, roundTripError) = await Run(["cs", .. files, "-o", Path.Combine(_directory, "models")]);
        Assert.True(roundTripCode == 0, roundTripError);
    }

    [Theory]
    [InlineData("avsc", "Strict")]
    [InlineData("avdl", "Deferred")]
    public async Task Avro_commands_include_mutually_recursive_dependencies_in_each_output(string format, string resolution)
    {
        var source = Write("Models.cs", "namespace Contracts; public record Branch(Leaf? Leaf); public record Leaf(Branch? Branch);");
        var (code, _, error) = await Run(format, source, "-o", Output);
        Assert.True(code == 0, error);

        foreach (var name in new[] { "Branch", "Leaf" })
        {
            var destination = Path.Combine(_directory, name);
            var (roundTripCode, _, roundTripError) = await Run("cs", Path.Combine(Output, $"Contracts.{name}.{format}"), "-o", destination,
                "--reference-resolution", resolution);
            Assert.True(roundTripCode == 0, roundTripError);
            Assert.True(File.Exists(Path.Combine(destination, "Contracts.Branch.Avro.g.cs")));
            Assert.True(File.Exists(Path.Combine(destination, "Contracts.Leaf.Avro.g.cs")));
        }
    }

    [Fact]
    public async Task Avdl_declares_dependencies_before_the_records_that_use_them()
    {
        var source = Write("Models.cs", "namespace Contracts; public record Order(Item[] Items); public record Item(int Id);");
        var (code, _, error) = await Run("avdl", source, "-o", Output);
        Assert.True(code == 0, error);

        var destination = Path.Combine(_directory, "models");
        var (roundTripCode, _, roundTripError) = await Run("cs", Path.Combine(Output, "Contracts.Order.avdl"), "-o", destination);
        Assert.True(roundTripCode == 0, roundTripError);
        Assert.True(File.Exists(Path.Combine(destination, "Contracts.Item.Avro.g.cs")));
    }

    [Fact]
    public async Task Standalone_CSharp_compilation_preserves_symbols_and_nullability()
    {
        var source = Write("Models.cs", "namespace Contracts; public record Order(string? Name); public enum Status { Pending }");
        var token = TestContext.Current.CancellationToken;
        var input = await CSharpCompilationLoader.LoadAsync(source, null, null, token);
        var root = (CompilationUnitSyntax)await input.SyntaxTree.GetRootAsync(token);
        var declarations = Assert.IsType<FileScopedNamespaceDeclarationSyntax>(Assert.Single(root.Members)).Members;
        var model = input.Compilation.GetSemanticModel(input.SyntaxTree);
        var order = model.GetDeclaredSymbol(Assert.IsType<RecordDeclarationSyntax>(declarations[0]), token);
        var name = Assert.IsAssignableFrom<IPropertySymbol>(Assert.Single(order!.GetMembers("Name")));
        Assert.Equal(NullableAnnotation.Annotated, name.NullableAnnotation);
        Assert.Equal(TypeKind.Enum, model.GetDeclaredSymbol(Assert.IsType<EnumDeclarationSyntax>(declarations[1]), token)!.TypeKind);
    }

    [Theory]
    [InlineData("avsc")]
    [InlineData("avdl")]
    public async Task Avro_commands_report_CSharp_diagnostics_and_invalid_input(string format)
    {
        var source = Write("Broken.cs", "public record Broken(Unknown Value);");
        var (code, output, error) = await Run(format, source, "-o", Output);
        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Contains($"{source}(1,22): error CS0246:", error);
        Assert.Equal(2, (await Run(format, source)).Code);
        Assert.Equal(2, (await Run(format, source, "-o", Output, "--framework", "net10.0")).Code);
        Assert.Equal(2, (await Run(format, Path.Combine(_directory, "missing.cs"), "-o", Output)).Code);
        Assert.Equal(2, (await Run(format, Write("wrong.avsc", "{}"), "-o", Output)).Code);
        Assert.False(Directory.Exists(Output));
    }

    [Theory]
    [MemberData(nameof(SemanticValidationTests.IssueExamples), MemberType = typeof(SemanticValidationTests))]
    public Task Issue_semantic_errors_match_generator_without_writing(string text, int code, string value) =>
        VerifySemanticDiagnostic("avsc", text, (AvroDiagnosticCode)code, value);

    [Theory]
    [MemberData(nameof(SemanticValidationTests.InvalidInputs), MemberType = typeof(SemanticValidationTests))]
    public Task Json_and_idl_semantic_errors_match_generator_without_writing(string extension, string text, AvroDiagnosticCode code, string value) =>
        VerifySemanticDiagnostic(extension, text, code, value);

    private async Task VerifySemanticDiagnostic(string extension, string text, AvroDiagnosticCode code, string value)
    {
        var path = Write("invalid." + extension, text);
        var input = GeneratorInput.Create([new ProjectFile(text, extension, path)], [], new ProjectConfig(LanguageVersion.CSharp12) { AvroLibrary = "None" });
        var result = input.GeneratorDriver.RunGenerators(input.Compilation, TestContext.Current.CancellationToken).GetRunResult();
        var diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Id == $"AVROSG{(int)code:D4}");
        Assert.Equal($"AVROSG{(int)code:D4}", diagnostic.Id);
        Assert.Equal(text.LastIndexOf(value, StringComparison.Ordinal), diagnostic.Location.SourceSpan.Start);
        var expected = string.Concat(result.Diagnostics.Select(diagnostic =>
        {
            var span = diagnostic.Location.GetLineSpan();
            return $"{span.Path}({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1}): error {diagnostic.Id}: {diagnostic.GetMessage()}" + Environment.NewLine;
        }));

        var (exitCode, output, error) = await Run("cs", path, "-o", Output, "--library", "None", "--language-version", "12");
        Assert.Equal(1, exitCode);
        Assert.Empty(output);
        Assert.Equal(expected, error);
        Assert.False(Directory.Exists(Output));
    }

    [Theory]
    [MemberData(nameof(SemanticValidationTests.ValidInputs), MemberType = typeof(SemanticValidationTests))]
    public async Task Legal_semantic_cases_match_generated_sources(string extension, string text)
    {
        var path = Write("valid." + extension, text);
        var input = GeneratorInput.Create([new ProjectFile(text, extension, path)], [], new ProjectConfig(LanguageVersion.CSharp12) { AvroLibrary = "None" });
        var result = input.GeneratorDriver.RunGenerators(input.Compilation, TestContext.Current.CancellationToken).GetRunResult();
        Assert.Empty(result.Diagnostics);
        var (code, _, error) = await Run("cs", path, "-o", Output, "--library", "None", "--language-version", "12");
        Assert.Equal(0, code);
        Assert.Empty(error);
        var sources = Assert.Single(result.Results).GeneratedSources;
        Assert.Equal(sources.Length, Directory.GetFiles(Output).Length);
        foreach (var source in sources)
            Assert.Equal(source.SourceText.ToString(), File.ReadAllText(Path.Combine(Output, source.HintName)));
    }

    [Theory]
    [MemberData(nameof(SemanticValidationTests.PreservedEnumDefaults), MemberType = typeof(SemanticValidationTests))]
    public async Task Enum_schema_defaults_keep_existing_Cli_behavior(string extension, string text, string? expected)
    {
        Assert.True(expected is null or "B");
        var path = Write("preserved." + extension, text);
        var (code, _, error) = await Run("cs", path, "-o", Output, "--library", "None");
        Assert.Equal(0, code);
        Assert.Empty(error);
        Assert.True(File.Exists(Path.Combine(Output, "E.Avro.g.cs")));
    }

    [Theory]
    [InlineData("None", false)]
    [InlineData("None", true)]
    [InlineData("Apache", false)]
    [InlineData("Apache", true)]
    public async Task Keyword_enum_symbols_and_inline_defaults_match_generator(string library, bool idl)
    {
        var content = idl ? EnumSymbolAssertions.Idl("class") : EnumSymbolAssertions.Json("class");
        var path = Write(idl ? "schema.avdl" : "schema.avsc", content);
        var file = idl ? ProjectFile.Source(content, path) : ProjectFile.Schema(content, path);
        var input = GeneratorInput.Create([file], [], new ProjectConfig(LanguageVersion.CSharp12) { AvroLibrary = library });
        var generated = input.GeneratorDriver.RunGenerators(input.Compilation, TestContext.Current.CancellationToken).GetRunResult();
        Assert.Empty(generated.Diagnostics);
        var (code, _, error) = await Run("cs", path, "-o", Output, "--library", library, "--language-version", "12");
        Assert.Equal(0, code);
        Assert.Empty(error);
        var sources = generated.Results.Single().GeneratedSources;
        Assert.Equal(2, sources.Length);
        Assert.Equal(sources.Length, Directory.GetFiles(Output).Length);
        foreach (var source in sources)
            Assert.Equal(source.SourceText.ToString(), File.ReadAllText(Path.Combine(Output, source.HintName)));
        Assert.Equal(0, (await Run("cs", path, "-o", Output, "--library", library, "--language-version", "12", "--check")).Code);
    }

    [Theory]
    [MemberData(nameof(AvdlDirectiveTests.DuplicateDirectives), MemberType = typeof(AvdlDirectiveTests))]
    public async Task Repeated_idl_directives_match_generator_diagnostics_without_writing(string text, string[] repeated)
    {
        var path = Write("invalid.avdl", text);
        var input = GeneratorInput.Create(
            [ProjectFile.Source(text, path)], [],
            new ProjectConfig { AvroLibrary = "None", LanguageVersion = LanguageVersion.CSharp10 });
        var result = input.GeneratorDriver.RunGenerators(input.Compilation, TestContext.Current.CancellationToken).GetRunResult();
        Assert.Equal(repeated.Length, result.Diagnostics.Length);
        Assert.All(result.Diagnostics, diagnostic => Assert.Equal("AVROSG3005", diagnostic.Id));
        var expected = string.Concat(result.Diagnostics.Select(diagnostic =>
        {
            var span = diagnostic.Location.GetLineSpan();
            return $"{span.Path}({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1}): error {diagnostic.Id}: {diagnostic.GetMessage()}" + Environment.NewLine;
        }));

        var (code, output, error) = await Run("cs", path, "-o", Output);

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Equal(expected, error);
        Assert.False(Directory.Exists(Output));
    }

    [Fact]
    public async Task Named_reference_annotation_matches_generator_diagnostic_without_writing()
    {
        const string Text = """
            schema R;
            record Item {}
            record R { @custom(42) Item Value; }
            """;
        var path = Write("invalid.avdl", Text);
        var input = GeneratorInput.Create([ProjectFile.Source(Text, path)], [], new ProjectConfig(LanguageVersion.CSharp12) { AvroLibrary = "Apache" });
        var result = input.GeneratorDriver.RunGenerators(input.Compilation, TestContext.Current.CancellationToken).GetRunResult();
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("AVROSG2003", diagnostic.Id);
        Assert.Empty(result.GeneratedTrees);
        var span = diagnostic.Location.GetLineSpan();
        Assert.Equal(path, span.Path);
        Assert.Equal(2, span.StartLinePosition.Line);
        Assert.Equal(11, span.StartLinePosition.Character);

        var (code, output, error) = await Run("cs", path, "-o", Output, "--library", "Apache", "--language-version", "12");
        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Equal($"{path}(3,12): error AVROSG2003: {diagnostic.GetMessage()}" + Environment.NewLine, error);
        Assert.False(Directory.Exists(Output));
    }

    [Theory]
    [InlineData("key.avsc", "\"string\"")]
    [InlineData("key.avsc", """{"type":"array","items":"string"}""")]
    [InlineData("key.avsc", """{"type":"int","logicalType":"date"}""")]
    [InlineData("key.avdl", "schema string;")]
    public async Task Primitive_roots_keep_the_generator_diagnostic(string path, string text)
    {
        var inputPath = Write(path, text);
        var input = GeneratorInput.Create(
            [ProjectFile.Source(text, inputPath)],
            [],
            new ProjectConfig { AvroLibrary = "None", LanguageVersion = LanguageVersion.CSharp10 });
        var result = input.GeneratorDriver.RunGenerators(input.Compilation, TestContext.Current.CancellationToken).GetRunResult();
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("AVROSG3002", diagnostic.Id);
        var (code, output, error) = await Run("cs", inputPath, "-o", Output);
        var span = diagnostic.Location.GetLineSpan();
        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Equal(
            $"{span.Path}({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1}): error {diagnostic.Id}: {diagnostic.GetMessage()}" + Environment.NewLine,
            error);
        Assert.False(Directory.Exists(Output));
    }

    [Theory]
    [InlineData("", "(1,1): error AVROSG0002: Source file is empty")]
    [InlineData("schema string", "(1,14): error AVROSG1007: ';' expected")]
    [InlineData("schema string\n\n", "(3,1): error AVROSG1007: ';' expected")]
    [InlineData("schema string\r\n\r\n", "(3,1): error AVROSG1007: ';' expected")]
    public async Task Diagnostics_use_one_based_locations_at_end_of_file(string text, string expected)
    {
        var path = Write("invalid.avdl", text);

        var (code, output, error) = await Run("cs", path, "-o", Output);

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Equal(path + expected + Environment.NewLine, error);
        Assert.False(Directory.Exists(Output));
    }

    [Theory]
    [InlineData("--library", "Auto")]
    [InlineData("--library", "2147483647")]
    [InlineData("--library", "unknown")]
    [InlineData("--library", "Apache,None")]
    [InlineData("--access-modifier", "1")]
    [InlineData("--access-modifier", "99")]
    [InlineData("--language-features", "Records,")]
    [InlineData("--language-features", "Records,64")]
    [InlineData("--preview-features", "Unions,invalid")]
    [InlineData("--reference-resolution", "Strict,Deferred")]
    [InlineData("--duplicate-resolution", "unknown")]
    [InlineData("--record-declaration", "struct")]
    [InlineData("--language-version", "16")]
    public async Task Invalid_options_do_not_write(string option, string value)
    {
        var input = Write("schema.avsc", Schema("Example"));
        var (code, _, error) = await Run("cs", input, "-o", Output, option, value);
        Assert.Equal(2, code);
        Assert.Contains(value, error);
        Assert.False(Directory.Exists(Output));
    }

    [Theory]
    [InlineData("Chr")]
    [InlineData("chr")]
    public async Task Removed_runtime_reports_migration_advice_without_writing(string library)
    {
        var input = Write("schema.avsc", Schema("Example"));
        var (code, _, error) = await Run("cs", input, "-o", Output, "--library", library);

        Assert.Equal(2, code);
        Assert.Contains("support was removed", error);
        Assert.Contains("Apache", error);
        Assert.Contains("None", error);
        Assert.Contains("0.7.x", error);
        Assert.False(Directory.Exists(Output));
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("cs", "--help")]
    [InlineData("avsc", "--help")]
    [InlineData("avdl", "--help")]
    [InlineData("--version")]
    public async Task Help_and_version_do_not_require_inputs(params string[] args)
    {
        var (code, output, error) = await Run(args);
        Assert.Equal(0, code);
        Assert.NotEmpty(output);
        Assert.Empty(error);
        Assert.False(Directory.Exists(Output));
    }

    [Fact]
    public async Task Force_and_check_are_mutually_exclusive()
    {
        var input = Write("schema.avsc", Schema("Example"));
        var (code, _, error) = await Run("cs", input, "-o", Output, "--force", "--check");
        Assert.Equal(2, code);
        Assert.Contains("cannot be combined", error);
        Assert.False(Directory.Exists(Output));
    }

    [Theory]
    [InlineData("--library")]
    [InlineData("--language-features")]
    [InlineData("--preview-features")]
    public async Task Missing_option_values_are_usage_errors(string option)
    {
        var input = Write("schema.avsc", Schema("Example"));
        Assert.Equal(2, (await Run("cs", input, "-o", Output, option)).Code);
        Assert.False(Directory.Exists(Output));
    }

    [Theory]
    [InlineData("--force=invalid")]
    [InlineData("--check=invalid")]
    public async Task Invalid_boolean_values_are_usage_errors(string option)
    {
        var input = Write("schema.avsc", Schema("Example"));
        Assert.Equal(2, (await Run("cs", input, "-o", Output, option)).Code);
        Assert.False(Directory.Exists(Output));
    }

    [Fact]
    public async Task Default_output_matches_explicit_defaults()
    {
        var input = Write("schema.avsc", Schema("Example"));
        Assert.Equal(0, (await Run("cs", input, "-o", Output)).Code);
        var expected = File.ReadAllText(Path.Combine(Output, "Example.Avro.g.cs"));
        var (code, _, error) = await Run(
            "cs",
            input,
            "-o",
            Output,
            "--force",
            "--library",
            "none",
            "--language-version",
            "14",
            "--language-features",
            "All",
            "--preview-features",
            "none",
            "--access-modifier",
            "public",
            "--record-declaration",
            "record",
            "--reference-resolution",
            "strict",
            "--duplicate-resolution",
            "error");
        Assert.Equal(0, code);
        Assert.Empty(error);
        Assert.Equal(expected, File.ReadAllText(Path.Combine(Output, "Example.Avro.g.cs")));
    }

    [Fact]
    public async Task Existing_files_are_preserved_and_other_outputs_continue()
    {
        var first = Write("first.avsc", Schema("First"));
        var second = Write("second.avsc", Schema("Second"));
        var existing = Write("output/First.Avro.g.cs", "user content");
        var (code, _, error) = await Run("cs", first, second, "-o", Output);
        Assert.Equal(1, code);
        Assert.Contains("First.Avro.g.cs", error);
        Assert.Equal("user content", File.ReadAllText(existing));
        Assert.True(File.Exists(Path.Combine(Output, "Second.Avro.g.cs")));
        Assert.Equal(0, (await Run("cs", first, second, "-o", Output, "-f")).Code);
        Assert.NotEqual("user content", File.ReadAllText(existing));
        // Even identical existing output is a collision without explicit force.
        Assert.Equal(1, (await Run("cs", first, second, "-o", Output)).Code);
    }

    [Theory]
    [InlineData()]
    [InlineData("--force")]
    [InlineData("--check")]
    public async Task Case_insensitive_output_collisions_fail_before_any_writes_on_windows(params string[] flags)
    {
        if (!OperatingSystem.IsWindows()) return;

        var independent = Write("independent.avsc", Schema("Independent"));
        var first = Write("first.avsc", Schema("Widget"));
        var second = Write("second.avsc", Schema("widget"));
        var existing = Write(Path.Combine("output", "Widget.Avro.g.cs"), "original content");

        var (code, output, error) = await Run(["cs", independent, first, second, "-o", Output, .. flags]);

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Contains("'Widget.Avro.g.cs' and 'widget.Avro.g.cs' resolve to the same output path", error);
        Assert.Equal("original content", File.ReadAllText(existing));
        Assert.Equal(existing, Assert.Single(Directory.GetFiles(Output)));
    }

    [Fact]
    public async Task Force_skips_identical_files_and_preserves_stale_files()
    {
        var input = Write("schema.avsc", Schema("Example"));
        Assert.Equal(0, (await Run("cs", input, "-o", Output)).Code);
        var generated = Path.Combine(Output, "Example.Avro.g.cs");
        var timestamp = DateTime.UtcNow.AddDays(-1);
        File.SetLastWriteTimeUtc(generated, timestamp);
        timestamp = File.GetLastWriteTimeUtc(generated);
        var extra = Write("output/Stale.Avro.g.cs", "stale");
        Assert.Equal(0, (await Run("cs", input, "-o", Output, "--force")).Code);
        Assert.Equal(timestamp, File.GetLastWriteTimeUtc(generated));
        Assert.Equal("stale", File.ReadAllText(extra));
        Assert.Equal(new byte[] { 0xef, 0xbb, 0xbf }, File.ReadAllBytes(generated).Take(3));
    }

    [Fact]
    public async Task Check_is_read_only_and_ignores_bom_newlines_and_extra_files()
    {
        var input = Write("schema.avsc", Schema("Example"));
        Assert.Equal(1, (await Run("cs", input, "-o", Output, "--check")).Code);
        Assert.False(Directory.Exists(Output));
        Assert.Equal(0, (await Run("cs", input, "-o", Output)).Code);
        var generated = Path.Combine(Output, "Example.Avro.g.cs");
        File.WriteAllText(generated, File.ReadAllText(generated).ReplaceLineEndings("\n"), new UTF8Encoding(false));
        Write("output/extra.txt", "unrelated");
        var before = File.ReadAllBytes(generated);
        Assert.Equal(0, (await Run("cs", input, "-o", Output, "--check")).Code);
        Assert.Equal(before, File.ReadAllBytes(generated));
        File.WriteAllText(generated, "changed");
        Assert.Equal(1, (await Run("cs", input, "-o", Output, "--check")).Code);
        Assert.Equal("changed", File.ReadAllText(generated));
    }

    [Fact]
    public async Task Files_directories_and_globs_resolve_imports_and_deduplicate()
    {
        var child = Write("schemas/nested/child.avsc", Schema("Child"));
        var parent = Write("schemas/parent.avdl", "protocol Parent { import schema \"nested/child.avsc\"; record Envelope { Child Value; } }");
        var inputs = new[] { Path.Combine(_directory, "schemas"), Path.Combine(_directory, "schemas/**/*.avsc"), parent, child };
        Assert.Equal(2, InputDiscovery.Discover(inputs, TestContext.Current.CancellationToken).Length);
        var (code, _, error) = await Run(["cs", .. inputs, "-o", Output]);
        Assert.Equal(0, code);
        Assert.Empty(error);
        Assert.True(File.Exists(Path.Combine(Output, "Child.Avro.g.cs")));
        Assert.True(File.Exists(Path.Combine(Output, "Envelope.Avro.g.cs")));
    }

    [Fact]
    public async Task Imports_do_not_read_unselected_files()
    {
        Write("child.avsc", Schema("Child"));
        var parent = Write("parent.avdl", "protocol Parent { import schema \"child.avsc\"; record Envelope { Child Value; } }");
        var (code, _, error) = await Run("cs", parent, "-o", Output);
        Assert.Equal(1, code);
        Assert.Contains("AVROSG6002", error);
        Assert.False(File.Exists(Path.Combine(Output, "Child.Avro.g.cs")));
    }

    [Fact]
    public async Task Input_order_controls_ignored_duplicates()
    {
        var first = Write("a.avsc", Schema("Example", "First"));
        var second = Write("b.avsc", Schema("Example", "Second"));
        var (code, _, _) = await Run("cs", second, first, "-o", Output, "--duplicate-resolution", "Ignore");
        Assert.Equal(0, code);
        var text = File.ReadAllText(Path.Combine(Output, "Example.Avro.g.cs"));
        Assert.Contains("Second", text);
        Assert.DoesNotContain("First", text);
        Assert.Equal(new[] { first, second }, InputDiscovery.Discover([Path.Combine(_directory, "*.avsc")], TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("missing.avsc")]
    [InlineData("missing/**/*.avsc")]
    [InlineData("unsupported.cs")]
    public async Task Invalid_inputs_fail_before_writing(string input)
    {
        if (input.EndsWith(".cs", StringComparison.Ordinal)) Write(input, "class Example {}");
        var (code, _, error) = await Run("cs", Path.Combine(_directory, input), "-o", Output);
        Assert.Equal(2, code);
        Assert.NotEmpty(error);
        Assert.False(Directory.Exists(Output));
    }

    [Fact]
    public async Task Filesystem_failure_is_reported_without_a_compiler_diagnostic()
    {
        var input = Write("schema.avsc", Schema("Example"));
        var destination = Write("destination", "file, not a directory");
        var (code, _, error) = await Run("cs", input, "-o", destination);
        Assert.Equal(1, code);
        Assert.Contains(destination, error);
        Assert.DoesNotContain("AVROSG", error);
    }

    [Fact]
    public async Task Cancellation_returns_130_without_writing()
    {
        var input = Write("schema.avsc", Schema("Example"));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await using var output = new StringWriter();
        await using var error = new StringWriter();
        Assert.Equal(130, await CliApplication.RunAsync(["cs", input, "-o", Output], output, error, cancellation.Token));
        Assert.DoesNotContain("AVROSG", error.ToString());
        Assert.False(Directory.Exists(Output));
    }

    public static IEnumerable<object[]> ParityCases()
    {
        foreach (var library in new[] { "None", "Apache" })
            foreach (var version in new[] { "7.3", "8", "9", "10", "11", "12", "13", "14", "15", "preview" })
                yield return [library, version, "All", "None", "record"];
        foreach (var features in Enum.GetNames<LanguageFeatures>())
            yield return ["None", "14", features, "None", "record"];
        yield return ["Apache", "preview", "All", "Unions", "record"];
        yield return ["None", "preview", "CSharp15", "Unions", "class"];
        yield return ["Apache", "12", "NullableReferenceTypes,InitOnlyProperties", "None", "class"];
    }

    [Theory]
    [MemberData(nameof(ParityCases))]
    public async Task Generated_sources_match_generator(string library, string version, string features, string preview, string declaration)
    {
        var content = "{\"type\":\"record\",\"name\":\"Example\",\"fields\":[{\"name\":\"Value\",\"type\":[\"null\",\"string\",\"int\"],\"default\":null}]}";
        var input = Write("schema.avsc", content);
        var language = version == "preview" ? LanguageVersion.Preview : (LanguageVersion)(version == "7.3" ? 703 : int.Parse(version) * 100);
        var config = new ProjectConfig(language)
        {
            AvroLibrary = library,
            LanguageFeatures = features,
            NativeUnions = preview == "Unions" ? "true" : "false",
            RecordDeclaration = declaration,
            AccessModifier = "Internal",
            ReferenceResolution = "Deferred",
            DuplicateResolution = "Ignore",
        };
        var generatorInput = GeneratorInput.Create([ProjectFile.Schema(content, input)], [], config);
        var generator = generatorInput.GeneratorDriver.RunGenerators(generatorInput.Compilation, TestContext.Current.CancellationToken).GetRunResult().Results.Single();
        var (code, _, error) = await Run(
            "cs",
            input,
            "-o",
            Output,
            "--library",
            library,
            "--language-version",
            version,
            "--language-features",
            features,
            "--preview-features",
            preview,
            "--record-declaration",
            declaration,
            "--access-modifier",
            "internal",
            "--reference-resolution",
            "Deferred",
            "--duplicate-resolution",
            "Ignore");
        Assert.Equal(0, code);
        Assert.Empty(error);
        Assert.NotEmpty(generator.GeneratedSources);
        Assert.Equal(generator.GeneratedSources.Length, Directory.GetFiles(Output).Length);
        foreach (var source in generator.GeneratedSources)
            Assert.Equal(source.SourceText.ToString(), File.ReadAllText(Path.Combine(Output, source.HintName)));
    }

    [Theory]
    [InlineData("{\n \"type\": \"record\", \"name\": \"Broken\", \"fields\": false\n}")]
    [InlineData("""{"type":"record","name":"Broken","fields":[{"name":"f","type":"int"},{"name":"f","type":"int"}]}""")]
    [InlineData("""{"type":"record","name":"Broken","fields":[{"name":"f","type":{"type":"enum","name":"E","symbols":["A","A"]}}]}""")]
    [InlineData("""{"type":"record","name":"Broken","fields":[{"name":"f","type":["Broken","Broken"]}]}""")]
    [InlineData("""{"type":"record","name":"Broken","fields":[{"name":"f","type":["null",["int","string"]]}]}""")]
    public async Task Diagnostics_match_generator_and_independent_files_generate(string schema)
    {
        var invalid = Write("invalid.avsc", schema);
        var valid = Write("valid.avsc", Schema("Valid"));
        var dependent = Write("dependent.avdl", "protocol Dependent { import schema \"invalid.avsc\"; record Wrapper { Broken Value; } }");
        var generatorInput = GeneratorInput.Create(
            [
                ProjectFile.Schema(File.ReadAllText(invalid), invalid), ProjectFile.Schema(File.ReadAllText(valid), valid),
                ProjectFile.Source(File.ReadAllText(dependent), dependent),
            ],
            [],
            new ProjectConfig((LanguageVersion)1400) { AvroLibrary = "None" });
        var generator = generatorInput.GeneratorDriver.RunGenerators(generatorInput.Compilation, TestContext.Current.CancellationToken).GetRunResult().Results.Single();
        var (code, _, error) = await Run("cs", invalid, valid, dependent, "-o", Output);
        Assert.Equal(1, code);
        var lines = error.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(generator.Diagnostics.Length, lines.Length);
        for (var index = 0; index < lines.Length; index++)
        {
            var diagnostic = generator.Diagnostics[index];
            var span = diagnostic.Location.GetLineSpan();
            Assert.Equal($"{span.Path}({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1}): {diagnostic.Severity.ToString().ToLowerInvariant()} {diagnostic.Id}: {diagnostic.GetMessage()}", lines[index]);
        }
        Assert.True(File.Exists(Path.Combine(Output, "Valid.Avro.g.cs")));
        Assert.False(File.Exists(Path.Combine(Output, "Wrapper.Avro.g.cs")));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private string Write(string relative, string content)
    {
        var path = Path.Combine(_directory, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private static string Schema(string name, string field = "Value") =>
        $"{{\"type\":\"record\",\"name\":\"{name}\",\"fields\":[{{\"name\":\"{field}\",\"type\":\"string\"}}]}}";

    private static async Task<(int Code, string Output, string Error)> Run(params string[] args)
    {
        await using var output = new StringWriter();
        await using var error = new StringWriter();
        var code = await CliApplication.RunAsync(args, output, error, TestContext.Current.CancellationToken);
        return (code, output.ToString(), error.ToString());
    }
}
