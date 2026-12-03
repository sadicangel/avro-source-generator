namespace AvroSourceGenerator.Configuration;

internal static class BuildPropertyNames
{
    private const string Prefix = "AvroSourceGenerator";

    public const string AvroLibrary = Prefix + "AvroLibrary";
    public const string LanguageFeatures = Prefix + "LanguageFeatures";
    public const string NativeUnions = Prefix + "NativeUnions";
    public const string AccessModifier = Prefix + "AccessModifier";
    public const string RecordDeclaration = Prefix + "RecordDeclaration";
    public const string ReferenceResolution = Prefix + "ReferenceResolution";
    public const string DuplicateResolution = Prefix + "DuplicateResolution";
}
