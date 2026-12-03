using AvroSourceGenerator.Compiler.Configuration;
using AvroSourceGenerator.Configuration;
using AvroSourceGenerator.Templating;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace AvroSourceGenerator.UnitTests;

public sealed class ProjectPropertiesTests
{
    private static readonly ProjectFile s_sample = ProjectFile.Schema(
        """{"type":"record","name":"Sample","fields":[{"name":"Value","type":"int"}]}""", "sample.avsc");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Missing_and_blank_options_receive_concrete_defaults(string? value)
    {
        var config = new ProjectConfig();
        if (value is not null)
        {
            config.AvroLibrary = value;
            config.LanguageFeatures = value;
            config.AccessModifier = value;
            config.RecordDeclaration = value;
            config.ReferenceResolution = value;
            config.DuplicateResolution = value;
            config.NativeUnions = value;
        }

        Assert.Equal(new ProjectProperties(
            AvroLibrary.Auto, LanguageFeatures.All, AccessModifier.Public, "record",
            ReferenceResolution.Strict, DuplicateResolution.Error, false, []), Read(config));
    }

    [Fact]
    public void Valid_explicit_options_are_parsed()
    {
        var config = new ProjectConfig
        {
            AvroLibrary = "aPaChE",
            LanguageFeatures = "nullableReferenceTypes, Records",
            NativeUnions = "TRUE",
            AccessModifier = " internal ",
            RecordDeclaration = "class",
            ReferenceResolution = "deferred",
            DuplicateResolution = "ignore",
        };

        Assert.Equal(new ProjectProperties(
            AvroLibrary.Apache, LanguageFeatures.NullableReferenceTypes | LanguageFeatures.Records, AccessModifier.Internal, "class",
            ReferenceResolution.Deferred, DuplicateResolution.Ignore, true, []), Read(config));
    }

    [Theory]
    [InlineData("AvroLibrary", "Apahce")]
    [InlineData("AvroLibrary", "2")]
    [InlineData("AvroLibrary", "2147483647")]
    [InlineData("AvroLibrary", "Apache,None")]
    [InlineData("LanguageFeatures", "invalid")]
    [InlineData("LanguageFeatures", "Records,64")]
    [InlineData("LanguageFeatures", "2147483648")]
    [InlineData("LanguageFeatures", "Records,")]
    [InlineData("NativeUnions", "1")]
    [InlineData("AccessModifier", "invalid")]
    [InlineData("AccessModifier", "1")]
    [InlineData("AccessModifier", "99")]
    [InlineData("RecordDeclaration", "invalid")]
    [InlineData("ReferenceResolution", "Strict,Deferred")]
    [InlineData("DuplicateResolution", "unknown")]
    public void Invalid_options_report_the_property_and_generate_fallback_models(string option, string value)
    {
        var property = "AvroSourceGenerator" + option;
        var defaults = GeneratorInput.Create([s_sample], [], new ProjectConfig { AvroLibrary = "None" });
        var invalid = GeneratorInput.Create([s_sample], [], new ProjectConfig
        {
            AvroLibrary = "None",
            GlobalOptions = { [property] = value },
        });
        var token = TestContext.Current.CancellationToken;

        var expected = defaults.GeneratorDriver.RunGenerators(defaults.Compilation, token).GetRunResult();
        var actual = invalid.GeneratorDriver.RunGenerators(invalid.Compilation, token).GetRunResult();

        Assert.Empty(expected.Diagnostics);
        var diagnostic = Assert.Single(actual.Diagnostics);
        Assert.Equal("AVROSG7003", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(Location.None, diagnostic.Location);
        Assert.StartsWith($"MSBuild property '{property}' has invalid value '{value}'. Use ", diagnostic.GetMessage());
        Assert.Equal(Assert.Single(expected.GeneratedTrees).ToString(), Assert.Single(actual.GeneratedTrees).ToString());
    }

    [Fact]
    public void Each_invalid_property_is_reported_in_declaration_order()
    {
        string[] propertyNames =
        [
            "AvroSourceGeneratorAvroLibrary", "AvroSourceGeneratorLanguageFeatures", "AvroSourceGeneratorNativeUnions",
            "AvroSourceGeneratorAccessModifier", "AvroSourceGeneratorRecordDeclaration",
            "AvroSourceGeneratorReferenceResolution", "AvroSourceGeneratorDuplicateResolution",
        ];
        var config = new ProjectConfig();
        foreach (var property in propertyNames.Reverse())
            config.GlobalOptions.Add(property, "invalid");

        var first = Read(config);
        var second = Read(config);

        Assert.Equal(propertyNames, first.Diagnostics.Select(diagnostic => (string)diagnostic.Arguments[0]!));
        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    [Theory]
    [InlineData(IncrementalGeneratorOutputKind.None)]
    [InlineData(IncrementalGeneratorOutputKind.Implementation)]
    public void Models_and_diagnostics_are_available_in_both_driver_modes(IncrementalGeneratorOutputKind disabledOutputs)
    {
        var input = GeneratorInput.Create(
            [s_sample, ProjectFile.Schema("\"string\"", "invalid.avsc"), ProjectFile.CSharp("public sealed class Consumer { public Sample Model { get; set; } }")],
            [],
            new ProjectConfig { AvroLibrary = "None", AccessModifier = "99" },
            disabledOutputs);
        var token = TestContext.Current.CancellationToken;

        var driver = input.GeneratorDriver.RunGeneratorsAndUpdateCompilation(input.Compilation, out var output, out var diagnostics, token);

        Assert.Equal(2, diagnostics.Length);
        Assert.Contains(diagnostics, diagnostic => diagnostic.Id == "AVROSG7003");
        Assert.Contains(diagnostics, diagnostic => diagnostic.Id == "AVROSG3002" && diagnostic.Location.GetLineSpan().Path == "invalid.avsc");
        Assert.Single(driver.GetRunResult().GeneratedTrees);
        Assert.Empty(output.GetDiagnostics(token).Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));

        driver = driver.RunGenerators(input.Compilation, token);
        var steps = StepTracking.GetTrackedSteps(driver.GetRunResult());
        foreach (var stage in new[] { "ProjectProperties", "AvroCompilation", "RenderedFile" })
            Assert.All(steps[stage].SelectMany(step => step.Outputs), value => Assert.Equal(IncrementalStepRunReason.Cached, value.Reason));
    }

    [Fact]
    public void Correcting_an_invalid_option_clears_the_diagnostic_and_reuses_source()
    {
        var initial = GeneratorInput.Create([s_sample], [], new ProjectConfig { AvroLibrary = "None", AccessModifier = "99" });
        var repeated = GeneratorInput.Create([s_sample], [], new ProjectConfig { AvroLibrary = "None", AccessModifier = "99" });
        var corrected = GeneratorInput.Create([s_sample], [], new ProjectConfig { AvroLibrary = "None", AccessModifier = "Public" });
        var token = TestContext.Current.CancellationToken;

        var driver = initial.GeneratorDriver.RunGenerators(initial.Compilation, token);
        var initialResult = driver.GetRunResult();
        Assert.Equal("AVROSG7003", Assert.Single(initialResult.Diagnostics).Id);

        driver = driver.WithUpdatedAnalyzerConfigOptions(repeated.OptionsProvider).RunGenerators(initial.Compilation, token);
        var repeatedResult = driver.GetRunResult();
        Assert.Equal(Assert.Single(initialResult.Diagnostics).GetMessage(), Assert.Single(repeatedResult.Diagnostics).GetMessage());
        Assert.All(StepTracking.GetTrackedSteps(repeatedResult)["ProjectProperties"].SelectMany(step => step.Outputs),
            value => Assert.Equal(IncrementalStepRunReason.Unchanged, value.Reason));

        driver = driver.WithUpdatedAnalyzerConfigOptions(corrected.OptionsProvider).RunGenerators(initial.Compilation, token);
        var correctedResult = driver.GetRunResult();
        Assert.Empty(correctedResult.Diagnostics);
        Assert.Equal(Assert.Single(initialResult.GeneratedTrees).ToString(), Assert.Single(correctedResult.GeneratedTrees).ToString());
        Assert.All(StepTracking.GetTrackedSteps(correctedResult)["RenderedFile"].SelectMany(step => step.Outputs),
            value => Assert.Equal(IncrementalStepRunReason.Cached, value.Reason));
    }

    [Theory]
    [InlineData(LanguageVersion.CSharp7_3, LanguageFeatures.CSharp7_3)]
    [InlineData(LanguageVersion.CSharp8, LanguageFeatures.CSharp8)]
    [InlineData(LanguageVersion.CSharp9, LanguageFeatures.CSharp9)]
    [InlineData(LanguageVersion.CSharp10, LanguageFeatures.CSharp10)]
    [InlineData(LanguageVersion.CSharp11, LanguageFeatures.CSharp11)]
    [InlineData(LanguageVersion.CSharp12, LanguageFeatures.CSharp12)]
    [InlineData(LanguageVersion.CSharp13, LanguageFeatures.CSharp13)]
    [InlineData(LanguageVersion.CSharp14, LanguageFeatures.CSharp14)]
    [InlineData((LanguageVersion)1500, LanguageFeatures.CSharp15)]
    [InlineData(LanguageVersion.Preview, LanguageFeatures.CSharp15)]
    public void All_features_resolve_against_the_project_language_version(
        LanguageVersion version, LanguageFeatures features)
    {
        var properties = Read(new ProjectConfig() { AvroLibrary = "Apache", NativeUnions = "true" });
        var configuration = GeneratorConfiguration.Resolve((properties, new CompilationEnvironment([], version)), TestContext.Current.CancellationToken);

        Assert.Equal(LanguageFeatures.All, properties.LanguageFeatures);
        Assert.Equal(features, configuration.LanguageFeatures);
    }

    [Theory]
    [InlineData("None", "class")]
    [InlineData("CSharp8", "class")]
    [InlineData("CSharp15", "record")]
    public void Record_default_is_resolved_against_the_requested_language_features(string features, string declaration)
    {
        var properties = Read(new ProjectConfig() { LanguageFeatures = features });
        var configuration = GeneratorConfiguration.Resolve((properties, new CompilationEnvironment([], LanguageVersion.Preview)), TestContext.Current.CancellationToken);

        Assert.Equal("record", properties.RecordDeclaration);
        Assert.Equal(declaration == "record", configuration.LanguageFeatures.HasRecords);
    }

    [Fact]
    public void Explicit_defaults_and_omitted_options_have_equal_properties_and_hashes()
    {
        var omitted = Read(new ProjectConfig());
        var explicitDefaults = Read(new ProjectConfig()
        {
            AvroLibrary = "Auto",
            LanguageFeatures = "All",
            AccessModifier = "Public",
            RecordDeclaration = "record",
            ReferenceResolution = "Strict",
            DuplicateResolution = "Error",
            NativeUnions = "false",
        });

        Assert.Equal(omitted, explicitDefaults);
        Assert.Equal(omitted.GetHashCode(), explicitDefaults.GetHashCode());
    }

    [Fact]
    public void Changing_language_version_refreshes_configuration_without_reparsing_properties()
    {
        ProjectFile[] files =
        [
            ProjectFile.Schema(VariantGenerationAssertions.Schema("record", "record")),
            ProjectFile.CSharp("namespace Consumer { class Marker {} }"),
        ];
        var initial = GeneratorInput.Create([.. files], [], new ProjectConfig(LanguageVersion.CSharp8) { AvroLibrary = "None" });
        var changed = GeneratorInput.Create([.. files], [], new ProjectConfig() { AvroLibrary = "None" });
        var driver = initial.GeneratorDriver.RunGenerators(initial.Compilation, TestContext.Current.CancellationToken);
        Assert.Contains("partial class Envelope", string.Join("\n", driver.GetRunResult().GeneratedTrees));

        driver = driver.WithUpdatedParseOptions(new CSharpParseOptions(LanguageVersion.Preview))
            .RunGeneratorsAndUpdateCompilation(changed.Compilation, out var compilation, out var diagnostics, TestContext.Current.CancellationToken);

        Assert.Empty(diagnostics);
        Assert.Empty(compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Contains("partial record Envelope", string.Join("\n", driver.GetRunResult().GeneratedTrees));
        Assert.All(StepTracking.GetTrackedSteps(driver.GetRunResult())["ProjectProperties"].SelectMany(step => step.Outputs),
            output => Assert.Equal(IncrementalStepRunReason.Cached, output.Reason));
        Assert.All(StepTracking.GetTrackedSteps(driver.GetRunResult())["GeneratorConfiguration"].SelectMany(step => step.Outputs),
            output => Assert.Equal(IncrementalStepRunReason.Modified, output.Reason));

        driver = driver.RunGenerators(changed.Compilation, TestContext.Current.CancellationToken);
        Assert.All(StepTracking.GetTrackedSteps(driver.GetRunResult())["RenderedFile"].SelectMany(step => step.Outputs),
            output => Assert.Equal(IncrementalStepRunReason.Cached, output.Reason));
    }

    [Theory]
    [InlineData(LanguageVersion.CSharp8, "CSharp15", "record", LanguageFeatures.CSharp8)]
    [InlineData(LanguageVersion.CSharp14, "All", "class", LanguageFeatures.CSharp14 & ~LanguageFeatures.Records)]
    [InlineData(LanguageVersion.Preview, "CSharp8", "class", LanguageFeatures.CSharp8)]
    [InlineData(LanguageVersion.Preview, "None", "record", LanguageFeatures.None)]
    [InlineData(LanguageVersion.CSharp8, "All", "record", LanguageFeatures.CSharp8)]
    public void Record_overrides_and_requested_features_respect_the_compiler_version(
        LanguageVersion version, string features, string declaration, LanguageFeatures expected)
    {
        var properties = Read(new ProjectConfig()
        {
            AvroLibrary = "Apache",
            LanguageFeatures = features,
            RecordDeclaration = declaration,
        });
        var configuration = GeneratorConfiguration.Resolve((properties, new CompilationEnvironment([], version)), TestContext.Current.CancellationToken);

        Assert.Equal(expected, configuration.LanguageFeatures);
    }

    private static ProjectProperties Read(ProjectConfig config) =>
        ProjectProperties.FromAnalyzerOptions(GeneratorInput.Create([], [], config).OptionsProvider, TestContext.Current.CancellationToken);
}
