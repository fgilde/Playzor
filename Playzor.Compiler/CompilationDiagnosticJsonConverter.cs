using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Playzor.Core;

/// <summary>
/// Reads and writes a <see cref="CompilationDiagnostic"/> with System.Text.Json without looking at its properties.
/// <see cref="CompilationDiagnostic.Severity"/> is of a type of roslyn, and a serializer that finds it by reflection
/// loads roslyn: a browser whose server compiled could not read the answer without it.
/// <para>
/// Written is what was written before there was a level, in the same order and with the names and the enums as
/// the options want them (an enum as its number where the options know nothing of its type, as with a generated
/// context that does not name it), and after <c>Severity</c> the same value once more as <c>Level</c>: a reader from before
/// finds what it knows. Read is either of the two, as a number or as a name whatever the options say, since the
/// two ends may be of different versions; names of properties are compared without case and what is not known
/// is skipped.
/// </para>
/// </summary>
public sealed class CompilationDiagnosticJsonConverter : JsonConverter<CompilationDiagnostic>
{
    private const string Severity = nameof(CompilationDiagnostic.Severity); // the name only, the property is not touched

    /// <inheritdoc />
    public override CompilationDiagnostic Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException($"A {nameof(CompilationDiagnostic)} is an object.");

        var diagnostic = new CompilationDiagnostic();
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var name = reader.GetString();
            reader.Read();
            if (Is(name, nameof(diagnostic.Code))) diagnostic.Code = reader.GetString();
            else if (Is(name, nameof(diagnostic.Level)) || Is(name, Severity)) diagnostic.Level = Enum<CompilationDiagnosticLevel>(ref reader, options);
            else if (Is(name, nameof(diagnostic.Description))) diagnostic.Description = reader.GetString();
            else if (Is(name, nameof(diagnostic.Line))) diagnostic.Line = reader.TokenType == JsonTokenType.Null ? null : reader.GetInt32();
            else if (Is(name, nameof(diagnostic.File))) diagnostic.File = reader.GetString();
            else if (Is(name, nameof(diagnostic.Kind))) diagnostic.Kind = Enum<CompilationDiagnosticKind>(ref reader, options);
            else reader.Skip();
        }

        return diagnostic;
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, CompilationDiagnostic value, JsonSerializerOptions options)
    {
        string Name(string property) => options.PropertyNamingPolicy?.ConvertName(property) ?? property;

        writer.WriteStartObject();
        writer.WriteString(Name(nameof(value.Code)), value.Code);
        writer.WritePropertyName(Name(Severity));
        Enum(writer, value.Level, options); // same names and numbers as the severity
        writer.WritePropertyName(Name(nameof(value.Level)));
        Enum(writer, value.Level, options);
        writer.WriteString(Name(nameof(value.Description)), value.Description);
        if (value.Line is { } line)
            writer.WriteNumber(Name(nameof(value.Line)), line);
        else
            writer.WriteNull(Name(nameof(value.Line)));
        writer.WriteString(Name(nameof(value.File)), value.File);
        writer.WritePropertyName(Name(nameof(value.Kind)));
        Enum(writer, value.Kind, options);
        writer.WriteEndObject();
    }

    private static bool Is(string? name, string property) => string.Equals(name, property, StringComparison.OrdinalIgnoreCase);

    /// <summary>A number, a name, or whatever else the options read an enum from (a name in their own spelling).</summary>
    private static T Enum<T>(ref Utf8JsonReader reader, JsonSerializerOptions options) where T : struct, Enum
        => reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var number) ? (T)System.Enum.ToObject(typeof(T), number)
            : reader.TokenType == JsonTokenType.String && System.Enum.TryParse<T>(reader.GetString(), ignoreCase: true, out var value) ? value
            : options.TryGetTypeInfo(typeof(T), out var known) ? JsonSerializer.Deserialize(ref reader, (JsonTypeInfo<T>)known)
            : throw new JsonException($"This is no {typeof(T).Name}.");

    /// <summary>
    /// As the options write this enum. Options with a generated context know only the types the context names,
    /// and the generator does not look into a type with a converter: without the enum there it is its number.
    /// </summary>
    private static void Enum<T>(Utf8JsonWriter writer, T value, JsonSerializerOptions options) where T : struct, Enum
    {
        if (options.TryGetTypeInfo(typeof(T), out var known))
            JsonSerializer.Serialize(writer, value, (JsonTypeInfo<T>)known);
        else
            writer.WriteNumberValue(Convert.ToInt32(value));
    }
}
