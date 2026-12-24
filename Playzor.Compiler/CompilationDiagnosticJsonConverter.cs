using System.Text.Json;
using System.Text.Json.Serialization;

namespace Playzor.Core;

/// <summary>
/// Reads and writes a <see cref="CompilationDiagnostic"/> with System.Text.Json without looking at its properties.
/// <see cref="CompilationDiagnostic.Severity"/> is of a type of roslyn, and a serializer that finds it by reflection
/// loads roslyn: a browser whose server compiled could not read the answer without it.
/// <para>
/// Written are the properties under the names the options give them, enums as numbers, and the level twice, as
/// <c>Level</c> and as <c>Severity</c>: a reader from before there was a level finds what it knows. Read is either
/// of the two, as a number or as a name; names are compared without case and what is not known is skipped.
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
            else if (Is(name, nameof(diagnostic.Level)) || Is(name, Severity)) diagnostic.Level = Enum<CompilationDiagnosticLevel>(ref reader);
            else if (Is(name, nameof(diagnostic.Description))) diagnostic.Description = reader.GetString();
            else if (Is(name, nameof(diagnostic.Line))) diagnostic.Line = reader.TokenType == JsonTokenType.Null ? null : reader.GetInt32();
            else if (Is(name, nameof(diagnostic.File))) diagnostic.File = reader.GetString();
            else if (Is(name, nameof(diagnostic.Kind))) diagnostic.Kind = Enum<CompilationDiagnosticKind>(ref reader);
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
        writer.WriteNumber(Name(Severity), (int)value.Level);
        writer.WriteNumber(Name(nameof(value.Level)), (int)value.Level);
        writer.WriteString(Name(nameof(value.Description)), value.Description);
        if (value.Line is { } line)
            writer.WriteNumber(Name(nameof(value.Line)), line);
        else
            writer.WriteNull(Name(nameof(value.Line)));
        writer.WriteString(Name(nameof(value.File)), value.File);
        writer.WriteNumber(Name(nameof(value.Kind)), (int)value.Kind);
        writer.WriteEndObject();
    }

    private static bool Is(string? name, string property) => string.Equals(name, property, StringComparison.OrdinalIgnoreCase);

    private static T Enum<T>(ref Utf8JsonReader reader) where T : struct, Enum
        => reader.TokenType == JsonTokenType.Number ? (T)System.Enum.ToObject(typeof(T), reader.GetInt32())
            : System.Enum.TryParse<T>(reader.GetString(), ignoreCase: true, out var value) ? value
            : throw new JsonException($"'{reader.GetString()}' is no {typeof(T).Name}.");
}
