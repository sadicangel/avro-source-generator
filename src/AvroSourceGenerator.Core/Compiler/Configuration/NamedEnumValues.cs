using AvroSourceGenerator.Text;

namespace AvroSourceGenerator.Compiler.Configuration;

public static class NamedEnumValues<TEnum> where TEnum : struct, Enum
{
    private static readonly string[] s_names = Enum.GetNames(typeof(TEnum));
    private static readonly bool s_isFlags = typeof(TEnum).IsDefined(typeof(FlagsAttribute), inherit: false);

    public static string AllowedValues { get; } = string.Join(", ", s_names);

    public static bool TryParse(string text, out TEnum value)
    {
        value = default;
        var parts = new SplitEnumerable.Enumerator(text, ',');
        if (!parts.MoveNext() || !IsNamedValue(parts.Current))
            return false;

        while (parts.MoveNext())
        {
            if (!s_isFlags || !IsNamedValue(parts.Current))
                return false;
        }

        return Enum.TryParse(text, ignoreCase: true, out value);
    }

    private static bool IsNamedValue(ReadOnlySpan<char> part)
    {
        var trimmed = part.Trim();
        foreach (var name in s_names)
        {
            if (trimmed.Equals(name.AsSpan(), StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}
