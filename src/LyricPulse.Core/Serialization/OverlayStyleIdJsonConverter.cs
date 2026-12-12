using System.Text.Json;
using System.Text.Json.Serialization;
using LyricPulse.Core.Models;

namespace LyricPulse.Core.Serialization;

/// <summary>
/// Reads and writes <see cref="OverlayStyleId"/> by name, and keeps settings files saved by older builds loading.
/// Styles that were retired map to their closest successor, and any other unknown name reads as an undefined
/// value that <see cref="AppSettings.ValidateAndNormalize"/> drops, instead of failing the whole settings file.
/// </summary>
public sealed class OverlayStyleIdJsonConverter : JsonConverter<OverlayStyleId>
{
    /// <summary>The value an unknown style name reads as. It is never a defined style.</summary>
    internal const OverlayStyleId Unknown = (OverlayStyleId)(-1);

    public override OverlayStyleId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number)
        {
            if (!reader.TryGetInt32(out var number))
            {
                return Unknown;
            }

            // 14 was Lyric Flow Visual, folded into Lyric Flow.
            return number == 14 ? OverlayStyleId.LyricFlow : Enum.IsDefined((OverlayStyleId)number) ? (OverlayStyleId)number : Unknown;
        }

        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException($"Expected a style name, got {reader.TokenType}.");
        }

        return Parse(reader.GetString());
    }

    public override void Write(Utf8JsonWriter writer, OverlayStyleId value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (Enum.IsDefined(value))
        {
            writer.WriteStringValue(value.ToString());
        }
        else
        {
            writer.WriteNumberValue((int)value);
        }
    }

    /// <summary>Resolves a saved style name, mapping retired styles to their successor.</summary>
    internal static OverlayStyleId Parse(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return Unknown;
        }

        if (Enum.TryParse<OverlayStyleId>(name, ignoreCase: true, out var parsed) &&
            !int.TryParse(name, out _) &&
            Enum.IsDefined(parsed))
        {
            return parsed;
        }

        return name.Trim().ToUpperInvariant() switch
        {
            "CODESTYLE" or "CODESTYLEVISUAL" or "CODEGLOWVISUAL" => OverlayStyleId.CodeGlow,
            "LYRICFLOWVISUAL" => OverlayStyleId.LyricFlow,
            _ => Unknown,
        };
    }
}
