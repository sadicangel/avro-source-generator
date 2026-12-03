using System.Collections.Immutable;
using AvroSourceGenerator.Compiler.Configuration;
using AvroSourceGenerator.Diagnostics;
using AvroSourceGenerator.Templating;
using AvroSourceGenerator.Text;
using Microsoft.CodeAnalysis.Diagnostics;

namespace AvroSourceGenerator.Configuration;

internal sealed record ProjectProperties(
    AvroLibrary AvroLibrary,
    LanguageFeatures LanguageFeatures,
    AccessModifier AccessModifier,
    string RecordDeclaration,
    ReferenceResolution ReferenceResolution,
    DuplicateResolution DuplicateResolution,
    bool NativeUnions,
    ImmutableArray<AvroDiagnostic> Diagnostics)
{
    public bool Equals(ProjectProperties? other) =>
        other is not null &&
        AvroLibrary == other.AvroLibrary &&
        LanguageFeatures == other.LanguageFeatures &&
        AccessModifier == other.AccessModifier &&
        RecordDeclaration == other.RecordDeclaration &&
        ReferenceResolution == other.ReferenceResolution &&
        DuplicateResolution == other.DuplicateResolution &&
        NativeUnions == other.NativeUnions &&
        Diagnostics.SequenceEqual(other.Diagnostics);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(AvroLibrary);
        hash.Add(LanguageFeatures);
        hash.Add(AccessModifier);
        hash.Add(RecordDeclaration);
        hash.Add(ReferenceResolution);
        hash.Add(DuplicateResolution);
        hash.Add(NativeUnions);
        foreach (var diagnostic in Diagnostics)
            hash.Add(diagnostic);

        return hash.ToHashCode();
    }

    public static ProjectProperties FromAnalyzerOptions(AnalyzerConfigOptionsProvider provider, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var globalOptions = provider.GlobalOptions;
        var diagnostics = ImmutableArray.CreateBuilder<AvroDiagnostic>();

        var avroLibrary = ReadEnum(BuildPropertyNames.AvroLibrary, AvroLibrary.Auto,
            invalidValue: AvroLibrary.None, allowedValues: "Auto, None, Apache");
        var languageFeatures = ReadEnum(BuildPropertyNames.LanguageFeatures, LanguageFeatures.All);

        var nativeUnions = false;
        if (GetValue(BuildPropertyNames.NativeUnions) is { } nativeUnionsText && !bool.TryParse(nativeUnionsText, out nativeUnions))
            ReportInvalidValue(BuildPropertyNames.NativeUnions, nativeUnionsText, "true, false");

        var accessModifier = ReadEnum(BuildPropertyNames.AccessModifier, AccessModifier.Public);

        var recordDeclaration = "record";
        if (GetValue(BuildPropertyNames.RecordDeclaration) is { } recordDeclarationText)
        {
            if (recordDeclarationText is "record" or "class")
                recordDeclaration = recordDeclarationText;
            else
                ReportInvalidValue(BuildPropertyNames.RecordDeclaration, recordDeclarationText, "record, class");
        }

        var referenceResolution = ReadEnum(BuildPropertyNames.ReferenceResolution, ReferenceResolution.Strict);
        var duplicateResolution = ReadEnum(BuildPropertyNames.DuplicateResolution, DuplicateResolution.Error);

        return new ProjectProperties(avroLibrary, languageFeatures, accessModifier, recordDeclaration,
            referenceResolution, duplicateResolution, nativeUnions, diagnostics.ToImmutable());

        TEnum ReadEnum<TEnum>(string property, TEnum defaultValue, TEnum? invalidValue = null, string? allowedValues = null)
            where TEnum : struct, Enum
        {
            if (GetValue(property) is not { } text)
                return defaultValue;

            if (NamedEnumValues<TEnum>.TryParse(text, out var value))
                return value;

            ReportInvalidValue(property, text, allowedValues ?? NamedEnumValues<TEnum>.AllowedValues);
            return invalidValue ?? defaultValue;
        }

        string? GetValue(string property) =>
            globalOptions.TryGetValue($"build_property.{property}", out var value) && !string.IsNullOrWhiteSpace(value)
                ? value
                : null;

        void ReportInvalidValue(string property, string value, string allowedValues) =>
            diagnostics.Add(new AvroDiagnostic(AvroDiagnosticCode.InvalidBuildOption, SourceSpan.None, property, value, allowedValues));
    }
}
